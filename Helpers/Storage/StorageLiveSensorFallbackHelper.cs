using LibreHardwareMonitor.Hardware;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;

namespace TrayTemps
{
    internal static class StorageLiveSensorFallbackHelper
    {
        private static readonly object CacheLock = new object();
        private static readonly TimeSpan MetadataCacheDuration = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan ActivityCacheDuration = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan ActivityFailureGraceDuration = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan VolumeCacheDuration = TimeSpan.FromSeconds(15);
        private static List<StorageLiveFallbackDeviceMetadata> _metadataCache =
            new List<StorageLiveFallbackDeviceMetadata>();
        private static DateTime _metadataCacheTimeUtc = DateTime.MinValue;
        private static List<PhysicalDiskObservation> _activityCache = new List<PhysicalDiskObservation>();
        private static DateTime _activityCacheTimeUtc = DateTime.MinValue;
        private static List<PhysicalDiskObservation> _volumeCache = new List<PhysicalDiskObservation>();
        private static DateTime _volumeCacheTimeUtc = DateTime.MinValue;
        private static string _metadataInventorySignature;
        private static string _activityInventorySignature;
        private static string _volumeInventorySignature;
        private static DateTime _activityLastSuccessfulSampleTimeUtc = DateTime.MinValue;

        internal static bool IsActivitySampleExpired(DateTime sampleTimeUtc, DateTime nowUtc) =>
            sampleTimeUtc == DateTime.MinValue || nowUtc < sampleTimeUtc ||
            nowUtc - sampleTimeUtc >= ActivityFailureGraceDuration;

        internal static List<StorageLiveFallbackDevice> GetSnapshot(bool forceRefresh = false)
        {
            lock (CacheLock)
            {
                DateTime now = DateTime.UtcNow;
                if (forceRefresh || now - _metadataCacheTimeUtc >= MetadataCacheDuration)
                    RefreshMetadata();
                if (forceRefresh || now - _activityCacheTimeUtc >= ActivityCacheDuration)
                    RefreshActivity();
                if (string.IsNullOrWhiteSpace(_activityInventorySignature))
                {
                    _volumeCache.Clear();
                    _volumeInventorySignature = null;
                    _volumeCacheTimeUtc = now;
                }
                else if (forceRefresh || now - _volumeCacheTimeUtc >= VolumeCacheDuration ||
                    !string.Equals(_volumeInventorySignature, _activityInventorySignature, StringComparison.Ordinal))
                    RefreshVolume();

                // Counters are associated by the current PNP identity, never by a
                // reusable disk number or a model string. Unknown identities stay
                // separate from the metadata and are omitted from this fallback.
                List<StorageLiveFallbackDeviceMetadata> metadata = _metadataCache;
                var devices = metadata
                    .GroupBy(item => item.Index)
                    .Where(group => group.Count() == 1)
                    .ToDictionary(
                        group => group.Key,
                        group => new StorageLiveFallbackDevice(
                            group.Key,
                            group.First().Name,
                            group.First().InterfaceType,
                            group.First().IsExternal));
                foreach (StorageLiveFallbackDeviceMetadata item in metadata)
                {
                    if (!devices.TryGetValue(item.Index, out StorageLiveFallbackDevice device))
                        continue;
                    if (!string.IsNullOrWhiteSpace(item.LifeRemaining))
                        device.Sensors.Add(new StorageLiveFallbackSensor(SensorType.Level, "Life Remaining", item.LifeRemaining));
                }
                foreach (PhysicalDiskObservation observation in _activityCache.Concat(_volumeCache))
                {
                    List<StorageLiveFallbackDeviceMetadata> matches = metadata
                        .Where(item => !string.IsNullOrWhiteSpace(item.PnpId) &&
                            string.Equals(item.PnpId, observation.PnpId, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (matches.Count != 1 || !devices.TryGetValue(matches[0].Index, out StorageLiveFallbackDevice device))
                        continue;
                    device.Sensors.AddRange(observation.Sensors);
                }

                return devices.Values
                    .OrderBy(device => device.Index)
                    .ToList();
            }
        }

        private static void RefreshMetadata()
        {
            bool diskQuerySucceeded = WmiQueryHelper.TryWmiQuery(
                "SELECT Index, Model, PNPDeviceID, InterfaceType, MediaType FROM Win32_DiskDrive",
                out List<ManagementObject> disks);
            List<SmartLifeInfo> smartLifeInfos = diskQuerySucceeded
                ? StorageSmartInfoHelper.GetSmartLifeInfos(WmiQueryHelper.WmiQuery)
                : new List<SmartLifeInfo>();
            var metadata = new List<StorageLiveFallbackDeviceMetadata>();
            string signature = string.Empty;
            try
            {
                string[] diskPnpIds = disks.Select(disk => disk["PNPDeviceID"] as string).ToArray();
                signature = BuildDiskInventorySignature(disks);
                foreach (ManagementObject disk in disks)
                {
                    if (!TryGetInt32(disk["Index"], out int index))
                        continue;
                    string pnpId = disk["PNPDeviceID"] as string;
                    string name = HardwareReportFormatHelper.Safe(disk["Model"]);
                    if (name == "N/A")
                        name = "Disk " + index.ToString(CultureInfo.InvariantCulture);
                    SmartLifeInfo lifeInfo = StorageSmartInfoHelper.FindSmartLifeInfoForDisk(pnpId, diskPnpIds, smartLifeInfos);
                    string lifeRemaining = lifeInfo == null ? null : HardwareReportFormatHelper.FormatSmartLifeInfo(lifeInfo.RemainingPercent, lifeInfo.UsedPercent);
                    string interfaceType = StorageReportHelper.IsNvmePnpId(pnpId) ? "NVMe" : HardwareReportFormatHelper.Safe(disk["InterfaceType"]);
                    string mediaType = HardwareReportFormatHelper.Safe(disk["MediaType"]);
                    bool isExternal = mediaType.IndexOf("external", StringComparison.OrdinalIgnoreCase) >= 0;
                    metadata.Add(new StorageLiveFallbackDeviceMetadata(index, name, pnpId, lifeRemaining, interfaceType, isExternal));
                }
            }
            finally
            {
                WmiQueryHelper.DisposeAll(disks);
            }
            if (diskQuerySucceeded)
            {
                _metadataCache = metadata;
                if (!string.Equals(_metadataInventorySignature, signature, StringComparison.Ordinal))
                    InvalidateActivityAndVolume();
                _metadataInventorySignature = signature;
            }
            _metadataCacheTimeUtc = DateTime.UtcNow;
        }

        private static void RefreshActivity()
        {
            DiskIdentitySnapshot before = ReadDiskIdentitySnapshot();
            bool activityQuerySucceeded = WmiQueryHelper.TryWmiQuery(
                "SELECT Name, DiskReadBytesPersec, DiskWriteBytesPersec, PercentDiskReadTime, " +
                "PercentDiskWriteTime, PercentDiskTime FROM Win32_PerfFormattedData_PerfDisk_PhysicalDisk",
                out List<ManagementObject> rows);
            DiskIdentitySnapshot after = ReadDiskIdentitySnapshot();
            var observations = new List<PhysicalDiskObservation>();
            try
            {
                if (!before.QuerySucceeded || !after.QuerySucceeded || !activityQuerySucceeded ||
                    !string.Equals(before.Signature, after.Signature, StringComparison.Ordinal))
                {
                    if (before.QuerySucceeded && after.QuerySucceeded &&
                        !string.Equals(before.Signature, after.Signature, StringComparison.Ordinal))
                    {
                        InvalidateActivityAndVolume();
                        RefreshMetadataAfterInventoryChange(after.Signature);
                    }
                    else
                    {
                        // Keep a recent complete sample briefly while WMI recovers,
                        // but do not display old activity and space readings indefinitely.
                        DateTime failedAt = DateTime.UtcNow;
                        if (IsActivitySampleExpired(_activityLastSuccessfulSampleTimeUtc, failedAt))
                            InvalidateActivityAndVolume();
                        _activityCacheTimeUtc = failedAt;
                        _volumeCacheTimeUtc = failedAt;
                    }
                    return;
                }

                if (!string.Equals(_metadataInventorySignature, before.Signature, StringComparison.Ordinal))
                    RefreshMetadataAfterInventoryChange(before.Signature);

                foreach (ManagementObject row in rows)
                {
                    string instanceName = HardwareReportFormatHelper.Safe(row["Name"]);
                    if (!TryParsePhysicalDiskIndex(instanceName, out int index) || !before.UniqueIdentities.TryGetValue(index, out string pnpId))
                        continue;
                    var sensors = new List<StorageLiveFallbackSensor>();
                    AddPercentSensor(sensors, row, "PercentDiskReadTime", "Read Activity");
                    AddPercentSensor(sensors, row, "PercentDiskWriteTime", "Write Activity");
                    AddPercentSensor(sensors, row, "PercentDiskTime", "Total Activity");
                    AddThroughputSensor(sensors, row, "DiskReadBytesPersec", "Read Rate");
                    AddThroughputSensor(sensors, row, "DiskWriteBytesPersec", "Write Rate");
                    observations.Add(new PhysicalDiskObservation(index, pnpId, instanceName, sensors));
                }
            }
            finally
            {
                WmiQueryHelper.DisposeAll(rows);
            }
            _activityCache = observations;
            _activityInventorySignature = before.Signature;
            _activityLastSuccessfulSampleTimeUtc = DateTime.UtcNow;
            _activityCacheTimeUtc = _activityLastSuccessfulSampleTimeUtc;
        }

        private static void RefreshVolume()
        {
            bool volumeQuerySucceeded = WmiQueryHelper.TryWmiQuery(
                "SELECT DeviceID, Size, FreeSpace FROM Win32_LogicalDisk WHERE DriveType = 3", out List<ManagementObject> logicalDisks);
            var result = new List<PhysicalDiskObservation>();
            try
            {
                if (!volumeQuerySucceeded || string.IsNullOrWhiteSpace(_activityInventorySignature))
                {
                    if (volumeQuerySucceeded)
                        _volumeCache.Clear();
                    _volumeInventorySignature = _activityInventorySignature;
                    _volumeCacheTimeUtc = DateTime.UtcNow;
                    return;
                }
                Dictionary<string, LogicalDiskSpace> logicalSpace = BuildLogicalDiskSpace(logicalDisks);
                foreach (PhysicalDiskObservation activity in _activityCache)
                {
                    var sensors = new List<StorageLiveFallbackSensor>();
                    AddSpaceSensors(sensors, activity.InstanceName, logicalSpace);
                    if (sensors.Count > 0)
                        result.Add(new PhysicalDiskObservation(activity.Index, activity.PnpId, activity.InstanceName, sensors));
                }
            }
            finally
            {
                WmiQueryHelper.DisposeAll(logicalDisks);
            }
            _volumeCache = result;
            _volumeInventorySignature = _activityInventorySignature;
            _volumeCacheTimeUtc = DateTime.UtcNow;
        }

        private static DiskIdentitySnapshot ReadDiskIdentitySnapshot()
        {
            bool succeeded = WmiQueryHelper.TryWmiQuery(
                "SELECT Index, PNPDeviceID FROM Win32_DiskDrive", out List<ManagementObject> disks);
            var identities = new Dictionary<int, string>();
            string signature = string.Empty;
            try
            {
                signature = BuildDiskInventorySignature(disks);
                foreach (var group in disks
                    .Select(disk => new
                    {
                        Disk = disk,
                        HasIndex = TryGetInt32(disk["Index"], out int index),
                        Index = index,
                        PnpId = disk["PNPDeviceID"] as string
                    })
                    .Where(item => item.HasIndex)
                    .GroupBy(item => item.Index))
                {
                    if (group.Count() == 1 && !string.IsNullOrWhiteSpace(group.First().PnpId))
                        identities[group.Key] = group.First().PnpId;
                }
            }
            finally
            {
                WmiQueryHelper.DisposeAll(disks);
            }
            return new DiskIdentitySnapshot(succeeded, signature, identities);
        }

        private static string BuildDiskInventorySignature(IEnumerable<ManagementObject> disks)
        {
            return string.Join("\n", disks
                .Select(disk =>
                {
                    string index = HardwareReportFormatHelper.Safe(disk["Index"]);
                    string pnpId = HardwareReportFormatHelper.Safe(disk["PNPDeviceID"]);
                    return index + "=" + pnpId;
                })
                .OrderBy(item => item, StringComparer.OrdinalIgnoreCase));
        }

        private static void RefreshMetadataAfterInventoryChange(string currentSignature)
        {
            _metadataCacheTimeUtc = DateTime.MinValue;
            RefreshMetadata();
            _metadataInventorySignature = currentSignature;
        }

        private static void InvalidateActivityAndVolume()
        {
            _activityCache.Clear();
            _volumeCache.Clear();
            _activityInventorySignature = null;
            _volumeInventorySignature = null;
            _activityCacheTimeUtc = DateTime.MinValue;
            _volumeCacheTimeUtc = DateTime.MinValue;
            _activityLastSuccessfulSampleTimeUtc = DateTime.MinValue;
        }

        private static Dictionary<string, LogicalDiskSpace> BuildLogicalDiskSpace(
            IEnumerable<ManagementObject> logicalDisks)
        {
            var result = new Dictionary<string, LogicalDiskSpace>(StringComparer.OrdinalIgnoreCase);

            foreach (ManagementObject disk in logicalDisks)
            {
                string deviceId = HardwareReportFormatHelper.Safe(disk["DeviceID"]);

                if (deviceId == "N/A" ||
                    !TryGetUInt64(disk["Size"], out ulong size) ||
                    !TryGetUInt64(disk["FreeSpace"], out ulong freeSpace) ||
                    freeSpace > size)
                    continue;

                result[deviceId] = new LogicalDiskSpace(size, freeSpace);
            }

            return result;
        }

        private static void AddSpaceSensors(
            List<StorageLiveFallbackSensor> sensors,
            string performanceInstanceName,
            Dictionary<string, LogicalDiskSpace> logicalSpace)
        {
            ulong totalSize = 0;
            ulong totalFreeSpace = 0;

            foreach (string token in performanceInstanceName.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!token.EndsWith(":", StringComparison.Ordinal) ||
                    !logicalSpace.TryGetValue(token, out LogicalDiskSpace space))
                {
                    continue;
                }

                totalSize += space.Size;
                totalFreeSpace += space.FreeSpace;
            }

            if (totalSize == 0)
                return;

            double usedPercent = 100d - (100d * totalFreeSpace / totalSize);
            sensors.Add(new StorageLiveFallbackSensor(
                SensorType.Load,
                "Used Space",
                usedPercent.ToString("0.0", CultureInfo.InvariantCulture) + " %"));
            sensors.Add(new StorageLiveFallbackSensor(
                SensorType.Data,
                "Free Space",
                HardwareReportFormatHelper.SizeHuman(totalFreeSpace, useBinaryUnitLabels: true)));
            sensors.Add(new StorageLiveFallbackSensor(
                SensorType.Data,
                "Total Space",
                HardwareReportFormatHelper.SizeHuman(totalSize, useBinaryUnitLabels: true)));
        }

        private static void AddPercentSensor(
            List<StorageLiveFallbackSensor> sensors,
            ManagementObject row,
            string propertyName,
            string sensorName)
        {
            if (!TryGetDouble(row[propertyName], out double value))
                return;

            sensors.Add(new StorageLiveFallbackSensor(
                SensorType.Load,
                sensorName,
                value.ToString("0.0", CultureInfo.InvariantCulture) + " %"));
        }

        private static void AddThroughputSensor(
            List<StorageLiveFallbackSensor> sensors,
            ManagementObject row,
            string propertyName,
            string sensorName)
        {
            if (!TryGetDouble(row[propertyName], out double value))
                return;

            sensors.Add(new StorageLiveFallbackSensor(
                SensorType.Throughput,
                sensorName,
                HardwareReportFormatHelper.FormatBytesPerSecond(value)));
        }

        private static bool TryParsePhysicalDiskIndex(string instanceName, out int index)
        {
            index = -1;

            if (string.IsNullOrWhiteSpace(instanceName) ||
                instanceName.Equals("_Total", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            int separatorIndex = instanceName.IndexOf(' ');
            string indexText = separatorIndex < 0
                ? instanceName
                : instanceName.Substring(0, separatorIndex);

            return int.TryParse(
                indexText,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out index);
        }

        private static bool TryGetInt32(object value, out int result)
        {
            result = 0;
            if (value == null || value == DBNull.Value)
                return false;

            try
            {
                result = Convert.ToInt32(value, CultureInfo.InvariantCulture);
                return true;
            }
            catch
            {
                result = 0;
                return false;
            }
        }

        private static bool TryGetUInt64(object value, out ulong result)
        {
            result = 0;
            if (value == null || value == DBNull.Value)
                return false;

            try
            {
                result = Convert.ToUInt64(value, CultureInfo.InvariantCulture);
                return true;
            }
            catch
            {
                result = 0;
                return false;
            }
        }

        private static bool TryGetDouble(object value, out double result)
        {
            result = 0;
            if (value == null || value == DBNull.Value)
                return false;

            try
            {
                result = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                return !double.IsNaN(result) && !double.IsInfinity(result);
            }
            catch
            {
                result = 0;
                return false;
            }
        }

        private sealed class StorageLiveFallbackDeviceMetadata
        {
            internal StorageLiveFallbackDeviceMetadata(
                int index,
                string name,
                string pnpId,
                string lifeRemaining,
                string interfaceType,
                bool isExternal)
            {
                Index = index;
                Name = name;
                PnpId = pnpId;
                LifeRemaining = lifeRemaining;
                InterfaceType = interfaceType;
                IsExternal = isExternal;
            }

            internal int Index { get; }
            internal string Name { get; }
            internal string PnpId { get; }
            internal string LifeRemaining { get; }
            internal string InterfaceType { get; }
            internal bool IsExternal { get; }
        }

        private sealed class PhysicalDiskObservation
        {
            internal PhysicalDiskObservation(int index, string pnpId, string instanceName, List<StorageLiveFallbackSensor> sensors)
            {
                Index = index;
                PnpId = pnpId;
                InstanceName = instanceName;
                Sensors = sensors;
            }

            internal int Index { get; }
            internal string PnpId { get; }
            internal string InstanceName { get; }
            internal List<StorageLiveFallbackSensor> Sensors { get; }
        }

        private sealed class DiskIdentitySnapshot
        {
            internal DiskIdentitySnapshot(bool querySucceeded, string signature, Dictionary<int, string> uniqueIdentities)
            {
                QuerySucceeded = querySucceeded;
                Signature = signature ?? string.Empty;
                UniqueIdentities = uniqueIdentities ?? new Dictionary<int, string>();
            }

            internal bool QuerySucceeded { get; }
            internal string Signature { get; }
            internal Dictionary<int, string> UniqueIdentities { get; }
        }

        private struct LogicalDiskSpace
        {
            internal LogicalDiskSpace(ulong size, ulong freeSpace)
            {
                Size = size;
                FreeSpace = freeSpace;
            }

            internal ulong Size { get; }
            internal ulong FreeSpace { get; }
        }
    }

    internal sealed class StorageLiveFallbackDevice
    {
        internal StorageLiveFallbackDevice(int index, string name, string interfaceType, bool isExternal)
        {
            Index = index;
            Name = HardwareReportFormatHelper.Safe(name);
            InterfaceType = HardwareReportFormatHelper.Safe(interfaceType);
            IsExternal = isExternal;
            Sensors = new List<StorageLiveFallbackSensor>();
        }

        internal int Index { get; }
        internal string Name { get; }
        internal string InterfaceType { get; }
        internal bool IsExternal { get; }
        internal List<StorageLiveFallbackSensor> Sensors { get; }
    }

    internal sealed class StorageLiveFallbackSensor
    {
        internal StorageLiveFallbackSensor(SensorType sensorType, string name, string formattedValue)
        {
            SensorType = sensorType;
            Name = HardwareReportFormatHelper.Safe(name);
            FormattedValue = HardwareReportFormatHelper.Safe(formattedValue);
        }

        internal SensorType SensorType { get; }
        internal string Name { get; }
        internal string FormattedValue { get; }
    }
}
