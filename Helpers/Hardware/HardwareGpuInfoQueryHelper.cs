using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Text;
using System.Windows.Forms;

namespace TrayTemps
{
    internal static class HardwareGpuInfoQueryHelper
    {
        internal static HardwareDiscoveryResult GetGpuInfo(Func<string, List<ManagementObject>> wmiQuery)
        {
            var displayNames = new List<string>();

            var gpus = wmiQuery(
                "SELECT Name, DriverVersion, DriverDate, VideoProcessor, AdapterRAM, PNPDeviceID " +
                "FROM Win32_VideoController");
            try
            {
                if (gpus.Count == 0)
                    return new HardwareDiscoveryResult("Unknown GPU", () => FormatGpuInventory(Array.Empty<GpuInfoRecord>()), displayNames, 0);

                var records = new List<GpuInfoRecord>(gpus.Count);
                var dxgiAdapters = DxgiAdapterInventory.Read();
                string[] windowsPnpIds = gpus.Select(gpu => gpu["PNPDeviceID"] as string).ToArray();
                string amdSoftwareVersion = null;
                bool checkedAmdSoftware = false;
                int gpuIndex = 0;
                foreach (var gpu in gpus)
                {
                    gpuIndex++;
                    string rawName = GetRawValue(gpu["Name"]);
                    string normalizedName = HardwareReportFormatHelper.NormalizeUnknownValue(rawName);
                    if (normalizedName != "Unknown")
                        displayNames.Add(normalizedName);

                    string rawPnpId = GetRawValue(gpu["PNPDeviceID"]);
                    string rawDriverVersion = GetRawValue(gpu["DriverVersion"]);
                    string nvidiaDriverVersion = IsNvidiaGpu(rawName ?? string.Empty, rawPnpId ?? string.Empty) &&
                        TryConvertNvidiaDriverVersion(HardwareReportFormatHelper.NormalizeUnknownValue(rawDriverVersion), out string convertedVersion)
                            ? convertedVersion : null;
                    var adapter = DxgiAdapterInventory.Match(rawPnpId, windowsPnpIds, dxgiAdapters);
                    VramReading vram = GetGpuVram(gpu, adapter, gpus.Count == 1);
                    records.Add(new GpuInfoRecord(
                        gpuIndex,
                        rawName,
                        rawPnpId,
                        rawDriverVersion,
                        nvidiaDriverVersion,
                        GetRawValue(gpu["DriverDate"]),
                        GetRawValue(gpu["VideoProcessor"]),
                        vram.Bytes,
                        vram.Source,
                        adapter?.SharedBytes));

                    if (!checkedAmdSoftware && IsAmdGpu(rawName ?? string.Empty, rawPnpId ?? string.Empty))
                    {
                        checkedAmdSoftware = true;
                        TryGetAmdSoftwareVersion(out amdSoftwareVersion);
                    }
                }

                string summary = displayNames.Count == 1
                    ? displayNames[0]
                    : displayNames.Count > 1 ? "Graphics Adapters" : "Unknown GPU";
                return new HardwareDiscoveryResult(
                    summary,
                    () => FormatGpuInventory(records, amdSoftwareVersion),
                    displayNames,
                    gpus.Count);
            }
            finally
            {
                WmiQueryHelper.DisposeAll(gpus);
            }
        }

        internal static string FormatGpuDetails(string details, string selectedGpuName, string selectedGpuIdentifier)
        {
            string section = HardwareReportFormatHelper.Section("GPU");
            string selection = selectedGpuName == null && selectedGpuIdentifier == null ? "" :
                HardwareReportFormatHelper.Label("Selected GPU", selectedGpuName) + Environment.NewLine +
                HardwareReportFormatHelper.Label("Identifier", selectedGpuIdentifier) + Environment.NewLine;

            string inventory = details != null && details.StartsWith(section, StringComparison.Ordinal)
                ? section + selection + details.Substring(section.Length)
                : section + selection + (details ?? string.Empty);
            return inventory + FormatDisplays();
        }

        private static string FormatGpuInventory(
            IReadOnlyList<GpuInfoRecord> records,
            string amdSoftwareVersion = null)
        {
            var sb = new StringBuilder();
            sb.Append(HardwareReportFormatHelper.Section("GPU"));
            if (records == null || records.Count == 0)
            {
                sb.AppendLine();
                sb.AppendLine("  No GPU information found.");
                return sb.ToString();
            }

            foreach (GpuInfoRecord gpu in records)
            {
                sb.Append(HardwareReportFormatHelper.Group($"GPU #{gpu.Index}"));
                sb.AppendLine(HardwareReportFormatHelper.Label("Name", gpu.Name));
                sb.AppendLine(HardwareReportFormatHelper.Label("Windows Driver Version",
                    HardwareReportFormatHelper.NormalizeUnknownValue(gpu.WindowsDriverVersion)));
                if (!string.IsNullOrEmpty(gpu.NvidiaDriverVersion))
                    sb.AppendLine(HardwareReportFormatHelper.Label("NVIDIA Driver Version", gpu.NvidiaDriverVersion));
                sb.AppendLine(HardwareReportFormatHelper.Label("Driver Date", HardwareReportFormatHelper.FormatWmiDate(gpu.DriverDate)));
                sb.AppendLine(HardwareReportFormatHelper.Label("Video Processor", gpu.VideoProcessor));
                sb.AppendLine(HardwareReportFormatHelper.Label("Dedicated VRAM", gpu.VramBytes.HasValue
                    ? FormatVram(gpu.VramBytes.Value) : "N/A"));
                if (gpu.VramBytes.HasValue)
                    sb.AppendLine(HardwareReportFormatHelper.Label("Memory Source", gpu.VramSource));
                if (gpu.SharedBytes.HasValue)
                    sb.AppendLine(HardwareReportFormatHelper.Label("Shared System Memory", FormatVram(gpu.SharedBytes.Value)));
                sb.AppendLine(HardwareReportFormatHelper.Label("PNP Device ID", gpu.PnpDeviceId));
            }

            if (!string.IsNullOrWhiteSpace(amdSoftwareVersion))
            {
                sb.Append(HardwareReportFormatHelper.Group("Installed Graphics Software"));
                sb.AppendLine(HardwareReportFormatHelper.Label("AMD Software Version", amdSoftwareVersion));
            }
            return sb.ToString();
        }

        private static string FormatVram(ulong bytes) =>
            HardwareReportFormatHelper.SizeHuman(bytes, useBinaryUnitLabels: true);

        private static bool IsNvidiaGpu(string name, string pnpId)
        {
            return name.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   pnpId.IndexOf("VEN_10DE", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsAmdGpu(string name, string pnpId)
        {
            return name.IndexOf("AMD", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("Radeon", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   pnpId.IndexOf("VEN_1002", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool TryConvertNvidiaDriverVersion(string rawVersion, out string vendorVersion)
        {
            vendorVersion = null;
            string[] parts = rawVersion.Split('.');

            if (parts.Length != 4 ||
                !int.TryParse(parts[2], out int thirdPart) ||
                !int.TryParse(parts[3], out int fourthPart) ||
                thirdPart < 10 || thirdPart > 19 ||
                fourthPart < 0 || fourthPart > 9999)
            {
                return false;
            }

            string vendorDigits = (thirdPart % 10).ToString() + fourthPart.ToString("D4");

            if (vendorDigits.Length != 5)
                return false;

            vendorVersion = vendorDigits.Substring(0, 3) + "." + vendorDigits.Substring(3, 2);
            return true;
        }

        private static bool TryGetAmdSoftwareVersion(out string version)
        {
            version = null;

            foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    {
                        string candidate;

                        using (RegistryKey installedDriverKey = baseKey.OpenSubKey(
                            @"SOFTWARE\AMD\AMDInstallManager\CheckForUpdates\GraphicsDriverConsumer"))
                        {
                            candidate = installedDriverKey?.GetValue("VersionCurrentlyInstalled")?.ToString().Trim();
                        }

                        if (IsFamiliarAmdVersion(candidate))
                        {
                            version = candidate;
                            return true;
                        }

                        using (RegistryKey amdKey = baseKey.OpenSubKey(@"SOFTWARE\AMD\CN"))
                        {
                            candidate = amdKey?.GetValue("RadeonSoftwareVersion")?.ToString().Trim();
                        }

                        if (IsFamiliarAmdVersion(candidate))
                        {
                            version = candidate;
                            return true;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("Reading AMD software version failed: " + ex);
                }
            }

            return false;
        }

        private static bool IsFamiliarAmdVersion(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > 24)
                return false;

            string[] parts = value.Split('.');

            if (parts.Length < 2 || parts.Length > 3)
                return false;

            return parts.All(part => part.Length > 0 && part.Length <= 4 && part.All(char.IsDigit));
        }

        private static VramReading GetGpuVram(ManagementObject gpu, DxgiAdapterInventory.Adapter adapter, bool singleController)
        {
            if (adapter != null)
                return new VramReading(adapter.DedicatedBytes, "DXGI");

            // Legacy registry entries may share a model name. On a multi-adapter
            // system only use Windows data owned by the individual controller.
            if (singleController && TryGetGpuVramFromRegistry(gpu, out ulong bytes) && bytes > 0)
                return new VramReading(bytes, "Windows display registry");

            if (TryGetGpuVramFromWmi(gpu, out bytes) && bytes > 0)
                return new VramReading(bytes, "WMI (32-bit capacity)");

            return new VramReading(null, null);
        }

        private sealed class GpuInfoRecord
        {
            internal GpuInfoRecord(
                int index,
                string name,
                string pnpDeviceId,
                string windowsDriverVersion,
                string nvidiaDriverVersion,
                string driverDate,
                string videoProcessor,
                ulong? vramBytes,
                string vramSource,
                ulong? sharedBytes)
            {
                Index = index;
                Name = name;
                PnpDeviceId = pnpDeviceId;
                WindowsDriverVersion = windowsDriverVersion;
                NvidiaDriverVersion = nvidiaDriverVersion;
                DriverDate = driverDate;
                VideoProcessor = videoProcessor;
                VramBytes = vramBytes;
                VramSource = vramSource;
                SharedBytes = sharedBytes;
            }

            internal int Index { get; }
            internal string Name { get; }
            internal string PnpDeviceId { get; }
            internal string WindowsDriverVersion { get; }
            internal string NvidiaDriverVersion { get; }
            internal string DriverDate { get; }
            internal string VideoProcessor { get; }
            internal ulong? VramBytes { get; }
            internal string VramSource { get; }
            internal ulong? SharedBytes { get; }
        }

        private struct VramReading
        {
            internal VramReading(ulong? bytes, string source)
            {
                Bytes = bytes;
                Source = source;
            }

            internal ulong? Bytes { get; }
            internal string Source { get; }
        }

        private static bool TryGetGpuVramFromWmi(ManagementObject gpu, out ulong bytes)
        {
            bytes = 0;

            try
            {
                object adapterRam = gpu["AdapterRAM"];

                if (adapterRam == null)
                    return false;

                if (adapterRam is uint v)
                {
                    bytes = v;
                    return bytes > 0;
                }

                if (adapterRam is int value)
                {
                    if (value <= 0)
                        return false;

                    bytes = (ulong)value;
                    return bytes > 0;
                }

                bytes = Convert.ToUInt64(adapterRam);
                return bytes > 0;
            }
            catch
            {
                return false;
            }
        }

        private static bool TryGetGpuVramFromRegistry(ManagementObject gpu, out ulong bytes)
        {
            bytes = 0;

            try
            {
                string gpuName = HardwareReportFormatHelper.Safe(gpu["Name"]);
                string pnpId = HardwareReportFormatHelper.Safe(gpu["PNPDeviceID"]);
                return TryGetGpuMemorySizeFromRegistry(gpuName, pnpId, out bytes);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("IsGpuMemoryAvailable failed: " + ex);
            }

            return false;
        }

        private static bool TryGetGpuMemorySizeFromRegistry(string gpuName, string pnpId, out ulong bytes)
        {
            bytes = 0;

            RegistryView[] views =
            {
                RegistryView.Registry64,
                RegistryView.Registry32
            };

            foreach (RegistryView view in views)
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                using (RegistryKey videoKey = baseKey.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Video"))
                {
                    if (videoKey == null)
                        continue;

                    foreach (string guidName in videoKey.GetSubKeyNames())
                    {
                        using (RegistryKey guidKey = videoKey.OpenSubKey(guidName))
                        {
                            if (guidKey == null)
                                continue;

                            foreach (string adapterSubKeyName in guidKey.GetSubKeyNames())
                            {
                                using (RegistryKey adapterKey = guidKey.OpenSubKey(adapterSubKeyName))
                                {
                                    if (adapterKey == null)
                                        continue;

                                    if (!IsGpuRegistryMatch(adapterKey, gpuName, pnpId))
                                        continue;

                                    if (TryReadGpuMemoryValue(adapterKey, "HardwareInformation.qwMemorySize", out bytes))
                                        return true;

                                    if (TryReadGpuMemoryValue(adapterKey, "HardwareInformation.MemorySize", out bytes))
                                        return true;
                                }
                            }
                        }
                    }
                }
            }

            return false;
        }

        private static string FormatDisplays()
        {
            var report = new StringBuilder(HardwareReportFormatHelper.Group("Displays"));
            try
            {
                var screens = Screen.AllScreens;
                if (screens.Length == 0)
                    return report.AppendLine("  No active displays reported.").ToString();
                for (int index = 0; index < screens.Length; index++)
                {
                    Screen screen = screens[index];
                    var bounds = screen.Bounds;
                    string label = screen.Primary ? $"Display {index + 1} (primary)" : $"Display {index + 1}";
                    report.AppendLine(HardwareReportFormatHelper.Label(label, $"{bounds.Width} × {bounds.Height}"));
                }
            }
            catch
            {
                report.AppendLine("  Active display information is unavailable.");
            }
            return report.ToString();
        }

        private static string GetRawValue(object value) => value?.ToString();

        private static bool IsGpuRegistryMatch(RegistryKey adapterKey, string gpuName, string pnpId)
        {
            string adapterString = HardwareReportFormatHelper.RegistryValueToString(adapterKey.GetValue("HardwareInformation.AdapterString"));
            string chipType = HardwareReportFormatHelper.RegistryValueToString(adapterKey.GetValue("HardwareInformation.ChipType"));
            string matchingDeviceId = HardwareReportFormatHelper.RegistryValueToString(adapterKey.GetValue("MatchingDeviceId"));
            string deviceDescription = HardwareReportFormatHelper.RegistryValueToString(adapterKey.GetValue("Device Description"));
            string providerName = HardwareReportFormatHelper.RegistryValueToString(adapterKey.GetValue("ProviderName"));

            string registryText = $"{adapterString} {chipType} {matchingDeviceId} {deviceDescription} {providerName}";
            string regNorm = HardwareReportFormatHelper.NormalizeHardwareText(registryText);
            string nameNorm = HardwareReportFormatHelper.NormalizeHardwareText(gpuName);
            string pnpNorm = HardwareReportFormatHelper.NormalizeHardwareText(pnpId);

            if (!string.IsNullOrWhiteSpace(nameNorm) && regNorm.Contains(nameNorm))
                return true;

            if (!string.IsNullOrWhiteSpace(pnpNorm))
            {
                string shortPnp = pnpNorm;

                int revIndex = shortPnp.IndexOf("REV", StringComparison.OrdinalIgnoreCase);
                if (revIndex > 0)
                    shortPnp = shortPnp.Substring(0, revIndex);

                if (!string.IsNullOrWhiteSpace(shortPnp) && regNorm.Contains(shortPnp))
                    return true;
            }

            return false;
        }

        private static bool TryReadGpuMemoryValue(RegistryKey key, string valueName, out ulong bytes)
        {
            bytes = 0;

            try
            {
                object value = key.GetValue(valueName);

                if (value == null)
                    return false;

                if (value is long)
                {
                    long v = (long)value;

                    if (v <= 0)
                        return false;

                    bytes = (ulong)v;
                    return true;
                }

                if (value is int)
                {
                    int v = (int)value;

                    if (v <= 0)
                        return false;

                    bytes = (uint)v;
                    return true;
                }

                if (value is byte[] data)
                {
                    if (data.Length >= 8)
                    {
                        bytes = BitConverter.ToUInt64(data, 0);
                        return bytes > 0;
                    }

                    if (data.Length >= 4)
                    {
                        bytes = BitConverter.ToUInt32(data, 0);
                        return bytes > 0;
                    }
                }

                bytes = Convert.ToUInt64(value);
                return bytes > 0;
            }
            catch
            {
                return false;
            }
        }
    }
}
