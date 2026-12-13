using LibreHardwareMonitor.Hardware;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Text;

namespace TrayTemps
{
    internal static class StorageReportHelper
    {
        private static string GetStorageInterfaceText(ManagementObject disk, ManagementObject physicalDisk)
        {
            uint busType = physicalDisk == null
                ? 0
                : HardwareReportFormatHelper.ToUInt(physicalDisk["BusType"]);

            // MSFT_PhysicalDisk exposes the actual bus even when Win32_DiskDrive
            // reports the storage-port compatibility value "SCSI".
            if (busType == 17)
                return "NVMe";

            if (busType == 11)
                return "SATA";

            string interfaceType = HardwareReportFormatHelper.Safe(disk["InterfaceType"]);
            string pnpDeviceId = HardwareReportFormatHelper.Safe(disk["PNPDeviceID"]);

            if ((physicalDisk == null || busType <= 1) &&
                interfaceType.Equals("SCSI", StringComparison.OrdinalIgnoreCase) &&
                IsNvmePnpId(pnpDeviceId))
            {
                return "NVMe";
            }

            return interfaceType;
        }

        private static ManagementObject FindPhysicalDisk(ManagementObject disk, List<ManagementObject> disks,
            List<ManagementObject> physicalDisks)
        {
            if (disk == null || physicalDisks == null || physicalDisks.Count == 0)
                return null;

            string serial = (disk["SerialNumber"] as string)?.Trim();
            if (!IsPlausibleSerial(NormalizeMatchValue(serial)) ||
                HardwareReportFormatHelper.NormalizeUnknownValue(serial) == "Unknown" ||
                disks.Count(other => SerialMatches(other)) != 1)
                return null;

            return FindUniqueMatch(physicalDisks, SerialMatches);

            bool SerialMatches(ManagementObject row) =>
                string.Equals(serial, (row["SerialNumber"] as string)?.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        private static ManagementObject FindUniqueMatch(IEnumerable<ManagementObject> objects, Func<ManagementObject, bool> predicate)
        {
            ManagementObject match = null;

            foreach (ManagementObject obj in objects)
            {
                if (!predicate(obj))
                    continue;

                if (match != null)
                    return null;

                match = obj;
            }

            return match;
        }

        private static string NormalizeMatchValue(object value)
        {
            if (value == null || string.IsNullOrWhiteSpace(value.ToString()))
                return string.Empty;

            return HardwareReportFormatHelper.NormalizeHardwareText(value.ToString());
        }

        internal static void AppendUnmatchedSmartLifeInfosSection(StringBuilder sb, List<SmartLifeInfo> unmatchedSmartLifeInfos)
        {
            if (unmatchedSmartLifeInfos == null || unmatchedSmartLifeInfos.Count == 0)
                return;

            sb.Append(HardwareReportFormatHelper.Group("Unmatched SMART Life / Health"));

            foreach (SmartLifeInfo info in unmatchedSmartLifeInfos)
            {
                sb.AppendLine(HardwareReportFormatHelper.Label("Instance", HardwareReportFormatHelper.Safe(info.InstanceName)));
                sb.AppendLine(HardwareReportFormatHelper.Label("Life Remaining", HardwareReportFormatHelper.FormatSmartLifeInfo(info.RemainingPercent, info.UsedPercent)));
                sb.AppendLine(HardwareReportFormatHelper.Label("Life Source", info.Source));
                sb.AppendLine();
            }
        }

        private static IHardware FindStorageHardwareForDisk(
            ManagementObject disk, List<IHardware> storageHardwares, List<ManagementObject> allDisks)
        {
            if (disk == null || storageHardwares == null || storageHardwares.Count == 0)
                return null;

            string diskPnpId = (disk["PNPDeviceID"] as string)?.Trim();
            string diskSerial = (disk["SerialNumber"] as string)?.Trim();

            // LHM's /ahci/N and /usb/N identifiers are provider-local paths, not
            // Windows PNP IDs or disk indexes. Exact values are the only valid
            // identity match; substring matches can attach one disk's SMART data to
            // another disk, especially through UASP bridges.
            if (!string.IsNullOrEmpty(diskPnpId) && allDisks.Count(other =>
                string.Equals(diskPnpId, (other["PNPDeviceID"] as string)?.Trim(), StringComparison.OrdinalIgnoreCase)) == 1)
            {
                IHardware pnpMatch = FindUniqueStorageHardware(storageHardwares, drive =>
                    string.Equals(diskPnpId, drive.Identifier?.ToString(), StringComparison.OrdinalIgnoreCase));
                if (pnpMatch != null)
                    return pnpMatch;
            }

            if (IsPlausibleSerial(NormalizeMatchValue(diskSerial)) &&
                HardwareReportFormatHelper.NormalizeUnknownValue(diskSerial) != "Unknown" &&
                allDisks.Count(other =>
                    string.Equals(diskSerial, (other["SerialNumber"] as string)?.Trim(), StringComparison.OrdinalIgnoreCase)) == 1)
            {
                IHardware serialMatch = FindUniqueStorageHardware(storageHardwares, drive =>
                    IsTransportCompatible(disk, drive) &&
                    (string.Equals(diskSerial, drive.Identifier?.ToString(), StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(diskSerial, drive.Name?.Trim(), StringComparison.OrdinalIgnoreCase)));

                if (serialMatch != null)
                    return serialMatch;
            }

            string model = HardwareReportFormatHelper.SanitizeSingleLineText(disk["Model"] as string);
            if (model.Length == 0 || allDisks.Count(other => ModelEquals(model, other["Model"] as string)) != 1)
                return null;

            // LHM often exposes only a model and a provider-local identifier.
            // Require one matching model on each side before grouping its readings.
            IHardware modelMatch = FindUniqueStorageHardware(storageHardwares, drive => ModelEquals(model, drive.Name));
            return modelMatch != null && IsTransportCompatible(disk, modelMatch) ? modelMatch : null;
        }

        internal static bool ModelEquals(string first, string second) =>
            string.Equals(HardwareReportFormatHelper.SanitizeSingleLineText(first),
                HardwareReportFormatHelper.SanitizeSingleLineText(second), StringComparison.OrdinalIgnoreCase);

        internal static bool IsNvmePnpId(string pnpId) =>
            HardwareReportFormatHelper.Safe(pnpId).StartsWith(@"SCSI\DISK&VEN_NVME&", StringComparison.OrdinalIgnoreCase);

        private static IHardware FindUniqueStorageHardware(
            IEnumerable<IHardware> drives,
            Func<IHardware, bool> predicate)
        {
            IHardware match = null;

            foreach (IHardware drive in drives)
            {
                if (drive == null || !predicate(drive))
                    continue;

                if (match != null)
                    return null;

                match = drive;
            }

            return match;
        }

        private static bool IsTransportCompatible(ManagementObject disk, IHardware drive)
        {
            string identifier = HardwareReportFormatHelper.Safe(drive?.Identifier);
            string interfaceType = HardwareReportFormatHelper.Safe(disk["InterfaceType"]);

            if (identifier.StartsWith("/ahci/", StringComparison.OrdinalIgnoreCase))
                return interfaceType.Equals("SATA", StringComparison.OrdinalIgnoreCase) ||
                       interfaceType.Equals("IDE", StringComparison.OrdinalIgnoreCase);

            if (identifier.StartsWith("/usb/", StringComparison.OrdinalIgnoreCase))
                return IsUsbBridgeDisk(disk);

            if (identifier.StartsWith("/nvme/", StringComparison.OrdinalIgnoreCase))
                return IsNvmePnpId(disk["PNPDeviceID"] as string);

            // Unknown LHM path types have no independently verifiable transport.
            return false;
        }

        private static bool IsUsbBridgeDisk(ManagementObject disk)
        {
            if (disk == null)
                return false;

            string interfaceType = HardwareReportFormatHelper.Safe(disk["InterfaceType"]);
            string mediaType = HardwareReportFormatHelper.Safe(disk["MediaType"]);

            return interfaceType.Equals("SCSI", StringComparison.OrdinalIgnoreCase) &&
                   mediaType.IndexOf("external", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string GetDisplaySerial(object value)
        {
            string serial = HardwareReportFormatHelper.Safe(value);
            return IsPlausibleSerial(NormalizeMatchValue(serial))
                ? serial
                : "Unavailable from Windows bridge";
        }

        private static bool IsPlausibleSerial(string normalizedSerial)
        {
            return !string.IsNullOrWhiteSpace(normalizedSerial) && normalizedSerial.Length >= 6;
        }

        internal static void AppendSmartLifeInfo(StringBuilder sb, SmartLifeInfo smartLifeInfo)
        {
            if (smartLifeInfo == null)
                return;

            sb.AppendLine(HardwareReportFormatHelper.Label("Life Remaining", HardwareReportFormatHelper.FormatSmartLifeInfo(smartLifeInfo.RemainingPercent, smartLifeInfo.UsedPercent)));
            sb.AppendLine(HardwareReportFormatHelper.Label("Life Source", smartLifeInfo.Source));
        }

        internal static StorageNativeData QueryNativeStorageData(
            Func<string, List<ManagementObject>> wmiQuery,
            Func<string, string, List<ManagementObject>> scopedWmiQuery)
        {
            List<ManagementObject> disks = null;
            List<ManagementObject> physicalDisks = null;

            try
            {
                disks = wmiQuery("SELECT Model, InterfaceType, MediaType, Size, SerialNumber, " +
                                 "FirmwareRevision, Partitions, PNPDeviceID, Index FROM Win32_DiskDrive");
                physicalDisks = scopedWmiQuery(
                    @"root\Microsoft\Windows\Storage",
                    "SELECT SerialNumber, BusType, HealthStatus, MediaType FROM MSFT_PhysicalDisk");
                List<SmartLifeInfo> smartLifeInfos = StorageSmartInfoHelper.GetSmartLifeInfos(scopedWmiQuery);

                return new StorageNativeData(disks, physicalDisks, smartLifeInfos);
            }
            catch
            {
                WmiQueryHelper.DisposeAll(disks);
                WmiQueryHelper.DisposeAll(physicalDisks);
                throw;
            }
        }

        internal static HardwareDiscoveryResult GetStorageInfo(
            IEnumerable<IHardware> storageHardwares,
            Action<IHardware> updateHardwareRecursive,
            StorageNativeData nativeData)
        {
            var displayNames = new List<string>();

            List<ManagementObject> disks = nativeData?.Disks ?? new List<ManagementObject>();
            List<ManagementObject> physicalDisks = nativeData?.PhysicalDisks ?? new List<ManagementObject>();
            List<SmartLifeInfo> smartLifeInfos = nativeData?.SmartLifeInfos ?? new List<SmartLifeInfo>();
            var unmatchedSmartLifeInfos = new List<SmartLifeInfo>(smartLifeInfos);
            var availableStorageHardwares = storageHardwares == null
                ? new List<IHardware>()
                : storageHardwares.Where(d => d != null).ToList();
            var unmatchedStorageHardwares = new List<IHardware>(availableStorageHardwares);
            var diskRecords = new List<StorageDiskRecord>();
            var unmatchedHardwareRecords = new List<StorageHardwareRecord>();

            if (disks.Count == 0)
            {
                foreach (IHardware drive in unmatchedStorageHardwares)
                    unmatchedHardwareRecords.Add(CaptureStorageHardware(drive, updateHardwareRecursive, null));
                return CreateStorageResult("Unknown Storage", displayNames, 0, diskRecords,
                    unmatchedHardwareRecords, unmatchedSmartLifeInfos);
            }

            var diskPnpIds = disks.Select(disk => disk["PNPDeviceID"] as string).ToArray();
            var matchedDrives = disks.Select(disk => FindStorageHardwareForDisk(disk, availableStorageHardwares, disks)).ToArray();
            for (int index = 0; index < disks.Count; index++)
            {
                var disk = disks[index];
                string diskDisplayName = HardwareReportFormatHelper.GetDiskDisplayTitle(disk["Model"], disk["SerialNumber"]);
                if (!string.IsNullOrWhiteSpace(diskDisplayName))
                    displayNames.Add(diskDisplayName);

                IHardware matchedDrive = matchedDrives[index];
                if (matchedDrive != null && matchedDrives.Count(drive => ReferenceEquals(drive, matchedDrive)) != 1)
                    matchedDrive = null;
                SmartLifeInfo smartLifeInfo = StorageSmartInfoHelper.FindSmartLifeInfoForDisk(diskPnpIds[index], diskPnpIds, smartLifeInfos);
                StorageHardwareRecord health = null;
                if (matchedDrive != null)
                {
                    health = CaptureStorageHardware(matchedDrive, updateHardwareRecursive, smartLifeInfo);
                    unmatchedStorageHardwares.Remove(matchedDrive);
                }
                if (smartLifeInfo != null)
                    unmatchedSmartLifeInfos.Remove(smartLifeInfo);

                diskRecords.Add(CaptureStorageDisk(disk, FindPhysicalDisk(disk, disks, physicalDisks),
                    diskDisplayName, health, smartLifeInfo));
            }

            foreach (IHardware drive in unmatchedStorageHardwares)
                unmatchedHardwareRecords.Add(CaptureStorageHardware(drive, updateHardwareRecursive, null));

            string summary = displayNames.Count == 1
                ? displayNames[0]
                : displayNames.Count > 1 ? "Storage" : "Unknown Storage";
            return CreateStorageResult(summary, displayNames, disks.Count, diskRecords,
                unmatchedHardwareRecords, unmatchedSmartLifeInfos);
        }

        private static HardwareDiscoveryResult CreateStorageResult(
            string summary,
            List<string> displayNames,
            int count,
            List<StorageDiskRecord> disks,
            List<StorageHardwareRecord> unmatchedHardware,
            List<SmartLifeInfo> unmatchedSmartLife)
        {
            var report = new StorageReportSnapshot(disks, unmatchedHardware, unmatchedSmartLife);
            return new HardwareDiscoveryResult(summary, report.Format, displayNames, count);
        }

        private static StorageDiskRecord CaptureStorageDisk(
            ManagementObject disk,
            ManagementObject physicalDisk,
            string displayName,
            StorageHardwareRecord health,
            SmartLifeInfo smartLife)
        {
            return new StorageDiskRecord(
                displayName,
                HardwareReportFormatHelper.Safe(disk["Model"]),
                GetStorageInterfaceText(disk, physicalDisk),
                GetStorageMediaType(disk, physicalDisk),
                TryGetCapacity(disk["Size"]),
                GetDisplaySerial(disk["SerialNumber"]),
                HardwareReportFormatHelper.Safe(disk["FirmwareRevision"]),
                HardwareReportFormatHelper.Safe(disk["Partitions"]),
                HardwareReportFormatHelper.Safe(disk["PNPDeviceID"]),
                health,
                smartLife,
                WmiQueryHelper.ReadUInt32(physicalDisk?["HealthStatus"]));
        }

        private static string GetStorageMediaType(ManagementObject disk, ManagementObject physicalDisk)
        {
            switch (WmiQueryHelper.ReadUInt32(physicalDisk?["MediaType"]))
            {
                case 3: return "HDD";
                case 4: return "SSD";
                case 5: return "Storage-class memory";
                default: return HardwareReportFormatHelper.Safe(disk["MediaType"]);
            }
        }

        private static long? TryGetCapacity(object value)
        {
            try
            {
                long bytes = Convert.ToInt64(value);
                return bytes > 0 ? (long?)bytes : null;
            }
            catch { return null; }
        }

        private static StorageHardwareRecord CaptureStorageHardware(
            IHardware hardware,
            Action<IHardware> updateHardwareRecursive,
            SmartLifeInfo smartLife)
        {
            try
            {
                updateHardwareRecursive(hardware);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("UpdateHardwareRecursive(drive) failed: " + ex);
            }

            var sensors = HardwareReportFormatHelper.DistinctSensors(hardware.Sensors)
                .Where(sensor => sensor.Value.HasValue)
                .ToList();
            bool unavailableNvmeHealth = HardwareReportFormatHelper.HasUnavailableLhmNvmeHealthSensors(sensors);
            if (unavailableNvmeHealth)
                sensors = sensors.Where(sensor => !HardwareReportFormatHelper.IsUnavailableLhmNvmeHealthSensor(sensor)).ToList();

            string remainingLife = HardwareReportFormatHelper.GetRemainingLifeText(sensors);
            string lifeSource = null;
            if (string.IsNullOrWhiteSpace(remainingLife) && smartLife != null)
            {
                remainingLife = HardwareReportFormatHelper.FormatSmartLifeInfo(
                    smartLife.RemainingPercent, smartLife.UsedPercent);
                lifeSource = smartLife.Source;
            }

            bool hasRemainingLife = !string.IsNullOrWhiteSpace(remainingLife);
            List<ISensor> healthSensors = sensors.Where(HardwareReportFormatHelper.IsStorageHealthSensor)
                .OrderBy(HardwareReportFormatHelper.GetStorageHealthSortOrder)
                .ThenBy(sensor => sensor.Name, HardwareReportFormatHelper.NaturalTextComparer)
                .ToList();
            if (hasRemainingLife)
                healthSensors = healthSensors
                    .Where(sensor => !HardwareReportFormatHelper.IsCanonicalStorageLifeSensor(sensor))
                    .ToList();

            var sensorRecords = healthSensors.Select(sensor => new StorageSensorRecord(
                sensor.SensorType,
                HardwareReportFormatHelper.Safe(sensor.Name),
                HardwareReportFormatHelper.GetStorageSensorDisplayReading(sensor, sensors))).ToList();
            return new StorageHardwareRecord(
                HardwareReportFormatHelper.Safe(hardware.Name),
                HardwareReportFormatHelper.Safe(hardware.Identifier),
                unavailableNvmeHealth,
                remainingLife,
                lifeSource,
                sensorRecords);
        }

        private sealed class StorageReportSnapshot
        {
            private readonly List<StorageDiskRecord> _disks;
            private readonly List<StorageHardwareRecord> _unmatchedHardware;
            private readonly List<SmartLifeInfo> _unmatchedSmartLife;

            internal StorageReportSnapshot(
                IEnumerable<StorageDiskRecord> disks,
                IEnumerable<StorageHardwareRecord> unmatchedHardware,
                IEnumerable<SmartLifeInfo> unmatchedSmartLife)
            {
                _disks = disks.ToList();
                _unmatchedHardware = unmatchedHardware.ToList();
                _unmatchedSmartLife = unmatchedSmartLife.ToList();
            }

            internal string Format()
            {
                var sb = new StringBuilder();
                sb.Append(HardwareReportFormatHelper.Section("STORAGE"));

                if (_disks.Count == 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("  No storage information found.");
                }

                foreach (StorageDiskRecord disk in _disks)
                {
                    sb.Append(HardwareReportFormatHelper.Group(disk.DisplayName));
                    AppendDiskFields(sb, disk);
                    if (disk.Health != null || disk.SmartLife != null)
                        AppendDiskHealth(sb, disk.Health, disk.SmartLife);
                }

                AppendUnmatchedHardware(sb, _unmatchedHardware);
                AppendUnmatchedSmartLifeInfosSection(sb, _unmatchedSmartLife);
                return sb.ToString();
            }
        }

        private sealed class StorageDiskRecord
        {
            internal StorageDiskRecord(
                string displayName, string model, string interfaceType, string mediaType, long? capacityBytes,
                string serial, string firmware, string partitions, string pnpId,
                StorageHardwareRecord health, SmartLifeInfo smartLife, uint? windowsHealth)
            {
                DisplayName = displayName;
                Model = model;
                InterfaceType = interfaceType;
                MediaType = mediaType;
                CapacityBytes = capacityBytes;
                Serial = serial;
                Firmware = firmware;
                Partitions = partitions;
                PnpId = pnpId;
                Health = health;
                SmartLife = smartLife;
                WindowsHealth = windowsHealth;
            }

            internal string DisplayName { get; }
            internal string Model { get; }
            internal string InterfaceType { get; }
            internal string MediaType { get; }
            internal long? CapacityBytes { get; }
            internal string Serial { get; }
            internal string Firmware { get; }
            internal string Partitions { get; }
            internal string PnpId { get; }
            internal StorageHardwareRecord Health { get; }
            internal SmartLifeInfo SmartLife { get; }
            internal uint? WindowsHealth { get; }
        }

        private sealed class StorageHardwareRecord
        {
            internal StorageHardwareRecord(
                string name, string identifier, bool unavailableNvmeHealth,
                string remainingLife, string lifeSource, List<StorageSensorRecord> sensors)
            {
                Name = name;
                Identifier = identifier;
                UnavailableNvmeHealth = unavailableNvmeHealth;
                RemainingLife = remainingLife;
                LifeSource = lifeSource;
                Sensors = sensors;
            }

            internal string Name { get; }
            internal string Identifier { get; }
            internal bool UnavailableNvmeHealth { get; }
            internal string RemainingLife { get; }
            internal string LifeSource { get; }
            internal List<StorageSensorRecord> Sensors { get; }
        }

        private sealed class StorageSensorRecord
        {
            internal StorageSensorRecord(SensorType type, string name, float? value)
            {
                Type = type;
                Name = name;
                Value = value;
            }

            internal SensorType Type { get; }
            internal string Name { get; }
            internal float? Value { get; }
        }

        private static void AppendDiskFields(StringBuilder sb, StorageDiskRecord disk)
        {
            sb.AppendLine(HardwareReportFormatHelper.Label("Model", disk.Model));
            sb.AppendLine(HardwareReportFormatHelper.Label("Interface", disk.InterfaceType));
            sb.AppendLine(HardwareReportFormatHelper.Label("Media Type", disk.MediaType));
            sb.AppendLine(HardwareReportFormatHelper.Label("Size",
                disk.CapacityBytes.HasValue
                    ? HardwareReportFormatHelper.SizeHuman(disk.CapacityBytes.Value, useBinaryUnitLabels: true)
                    : "N/A"));
            sb.AppendLine(HardwareReportFormatHelper.Label("Serial", disk.Serial));
            sb.AppendLine(HardwareReportFormatHelper.Label("Firmware", disk.Firmware));
            sb.AppendLine(HardwareReportFormatHelper.Label("Partitions", disk.Partitions));
            sb.AppendLine(HardwareReportFormatHelper.Label("PNP ID", disk.PnpId));
            switch (disk.WindowsHealth)
            {
                case 0:
                    sb.AppendLine(HardwareReportFormatHelper.Label("Windows Health", "Healthy"));
                    break;
                case 1:
                    sb.AppendLine(HardwareReportFormatHelper.Label("Windows Health", "Warning"));
                    break;
                case 2:
                    sb.AppendLine(HardwareReportFormatHelper.Label("Windows Health", "Unhealthy"));
                    break;
            }
        }

        private static void AppendDiskHealth(StringBuilder sb, StorageHardwareRecord hardware, SmartLifeInfo smartLife)
        {
            sb.AppendLine();
            sb.AppendLine("  Health / SMART");
            if (hardware == null)
            {
                AppendSmartLifeInfo(sb, smartLife);
                return;
            }

            sb.AppendLine(HardwareReportFormatHelper.Label("Identifier", hardware.Identifier));
            AppendStorageHealthSnapshot(sb, hardware);
        }

        private static void AppendStorageHealthSnapshot(StringBuilder sb, StorageHardwareRecord health)
        {
            if (!string.IsNullOrWhiteSpace(health.RemainingLife))
                sb.AppendLine(HardwareReportFormatHelper.Label("Life Remaining", health.RemainingLife));
            else if (health.UnavailableNvmeHealth)
                sb.AppendLine(HardwareReportFormatHelper.Label("Life Remaining", "N/A"));
            if (!string.IsNullOrWhiteSpace(health.LifeSource))
                sb.AppendLine(HardwareReportFormatHelper.Label("Life Source", health.LifeSource));

            if (health.Sensors.Count == 0)
            {
                sb.AppendLine(HardwareReportFormatHelper.Label("Health Sensors", "N/A"));
                return;
            }
            sb.AppendLine(HardwareReportFormatHelper.Label("Health Sensors", $"{health.Sensors.Count} available"));
            foreach (StorageSensorRecord sensor in health.Sensors)
                sb.AppendLine(HardwareReportFormatHelper.Label(
                    $"  {(sensor.Name == "Available Spare Threshold" ? "Spare Threshold" : sensor.Name)}",
                    HardwareReportFormatHelper.FormatSensorValue(sensor.Type, sensor.Value)));
        }

        private static void AppendUnmatchedHardware(StringBuilder sb, List<StorageHardwareRecord> hardware)
        {
            if (hardware.Count == 0)
                return;
            sb.Append(HardwareReportFormatHelper.Group("Unmatched LibreHardwareMonitor Drives / Health"));
            foreach (StorageHardwareRecord drive in hardware)
            {
                sb.AppendLine(HardwareReportFormatHelper.Label("Drive", drive.Name == "N/A" ? drive.Identifier : drive.Name));
                sb.AppendLine(HardwareReportFormatHelper.Label("Identifier", drive.Identifier));
                AppendStorageHealthSnapshot(sb, drive);
                sb.AppendLine();
            }
        }


    }

    internal sealed class StorageNativeData : IDisposable
    {
        internal StorageNativeData(
            List<ManagementObject> disks,
            List<ManagementObject> physicalDisks,
            List<SmartLifeInfo> smartLifeInfos)
        {
            Disks = disks ?? new List<ManagementObject>();
            PhysicalDisks = physicalDisks ?? new List<ManagementObject>();
            SmartLifeInfos = smartLifeInfos ?? new List<SmartLifeInfo>();
        }

        internal List<ManagementObject> Disks { get; }
        internal List<ManagementObject> PhysicalDisks { get; }
        internal List<SmartLifeInfo> SmartLifeInfos { get; }

        public void Dispose()
        {
            WmiQueryHelper.DisposeAll(Disks);
            WmiQueryHelper.DisposeAll(PhysicalDisks);
        }
    }
}
