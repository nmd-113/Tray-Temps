using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;

namespace TrayTemps
{
    internal static class HardwareInfoQueryHelper
    {
        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFirmwareType(out uint firmwareType);

        internal static HardwareDiscoveryResult GetRamInfo(Func<string, List<ManagementObject>> wmiQuery)
        {
            MemoryModule[] modules = WmiQueryHelper.Collect(wmiQuery,
                "SELECT Manufacturer, Capacity, SMBIOSMemoryType, Speed, ConfiguredClockSpeed, " +
                "PartNumber, SerialNumber, BankLabel, DeviceLocator FROM Win32_PhysicalMemory",
                row => new MemoryModule(row));
            var capacities = modules.Where(module => module.CapacityBytes.HasValue)
                .Select(module => module.CapacityBytes.Value).ToList();
            long totalBytes = capacities.Sum();
            int knownCapacities = capacities.Count;
            ulong? usableBytes = SystemMemoryUsageHelper.GetUsablePhysicalBytes();

            string summary = "Unknown RAM";
            if (modules.Length > 0)
            {
                string capacity = knownCapacities == modules.Length
                    ? HardwareReportFormatHelper.FormatRamCapacity(totalBytes) + " " + HardwareReportFormatHelper.FormatRamConfiguration(capacities)
                    : $"{modules.Length} modules · Capacity unavailable";
                summary = FormatRamSummary(capacity, new HashSet<uint>(modules.Select(module => module.Type ?? 0)),
                    new HashSet<uint>(modules.Select(module => module.ConfiguredSpeed ?? 0)));
            }

            return new HardwareDiscoveryResult(summary,
                () => FormatMemoryReport(modules, knownCapacities, totalBytes, usableBytes), null, modules.Length);
        }

        internal static string FormatRamSummary(string capacity, HashSet<uint> memoryTypes, HashSet<uint> configuredSpeeds)
        {
            string type = "Unknown type";
            if (memoryTypes.Count(value => value > 2) > 1)
                type = "Mixed memory types";
            else if (memoryTypes.Count == 1 && memoryTypes.Single() > 2)
                type = HardwareReportFormatHelper.GetMemoryTypeString(memoryTypes.Single());
            string summary = $"{capacity} · {type}";
            if (configuredSpeeds.Count(value => value > 0) > 1)
                return summary + " · Mixed configured rates";
            if (configuredSpeeds.Count == 1 && !configuredSpeeds.Contains(0) && IsDdrMemory(type))
                return summary + " · " + FormatRamSpeed(configuredSpeeds.Single(), true);
            return summary;
        }

        private static string FormatMemoryReport(MemoryModule[] modules, int knownCapacities, long totalBytes, ulong? usableBytes)
        {
            var sb = new StringBuilder(HardwareReportFormatHelper.Section("RAM"));
            if (usableBytes.HasValue && usableBytes.Value <= long.MaxValue)
                sb.AppendLine(HardwareReportFormatHelper.Label("OS-Usable Capacity",
                    HardwareReportFormatHelper.FormatRamCapacity((long)usableBytes.Value)));
            if (modules.Length == 0)
                return sb.AppendLine().AppendLine("  No RAM information found.").ToString();

            sb.AppendLine(HardwareReportFormatHelper.Label(
                knownCapacities == modules.Length ? "Installed Capacity" : "Known Module Capacity",
                knownCapacities > 0 ? HardwareReportFormatHelper.FormatRamCapacity(totalBytes) : "Unknown"));

            for (int index = 0; index < modules.Length; index++)
            {
                MemoryModule module = modules[index];
                string type = HardwareReportFormatHelper.GetMemoryTypeString(module.Type ?? 0);
                bool isDdr = IsDdrMemory(type);
                string slot = HardwareReportFormatHelper.NormalizeUnknownValue(module.Slot);
                sb.Append(HardwareReportFormatHelper.Group(slot == "Unknown" ? $"Module #{index + 1}" : $"Module {slot}"));
                AppendKnownText(sb, "Manufacturer", module.Manufacturer);
                sb.AppendLine(HardwareReportFormatHelper.Label("Capacity", module.CapacityBytes.HasValue
                    ? HardwareReportFormatHelper.FormatRamCapacity(module.CapacityBytes.Value) : "Unknown"));
                sb.AppendLine(HardwareReportFormatHelper.Label("Type", type));
                sb.AppendLine(HardwareReportFormatHelper.Label("Rated Speed", FormatRamSpeed(module.RatedSpeed ?? 0, isDdr)));
                sb.AppendLine(HardwareReportFormatHelper.Label("Configured Speed", FormatRamSpeed(module.ConfiguredSpeed ?? 0, isDdr)));
                AppendKnownText(sb, "Part Number", module.PartNumber);
                sb.AppendLine(HardwareReportFormatHelper.Label("Serial", NormalizeRamSerialNumber(module.Serial)));
                AppendKnownText(sb, "Bank", module.Bank);
                AppendKnownText(sb, "Slot", module.Slot);
            }
            return sb.ToString();
        }

        private static bool IsDdrMemory(string type) =>
            type.StartsWith("DDR", StringComparison.Ordinal) || type.StartsWith("LPDDR", StringComparison.Ordinal);

        private static string FormatRamSpeed(uint value, bool isDdr) =>
            value == 0 ? "Unknown" : value + (isDdr ? " MT/s" : " (raw WMI value)");

        private static string NormalizeRamSerialNumber(string value)
        {
            string serial = HardwareReportFormatHelper.NormalizeUnknownValue(value);
            bool isAllZeroes = serial.Length > 0 && serial.All(character => character == '0');
            bool isAllFs = serial.Length > 0 && serial.All(character => character == 'F' || character == 'f');
            return isAllZeroes || isAllFs ? "Unknown" : serial;
        }

        internal static HardwareDiscoveryResult GetMotherboardInfo(Func<string, List<ManagementObject>> wmiQuery)
        {
            BoardSnapshot[] boards = WmiQueryHelper.Collect(wmiQuery,
                "SELECT Manufacturer, Product, Version, SerialNumber FROM Win32_BaseBoard",
                row => new BoardSnapshot(row));
            BiosSnapshot[] firmware = WmiQueryHelper.Collect(wmiQuery,
                "SELECT Manufacturer, SMBIOSBIOSVersion, ReleaseDate, SerialNumber FROM Win32_BIOS",
                row => new BiosSnapshot(row));
            uint bootMode;
            try
            {
                if (!GetFirmwareType(out bootMode))
                    bootMode = 0;
            }
            catch
            {
                bootMode = 0;
            }

            var displayNames = boards.Select(board => string.Join(" ", new[] { board.Manufacturer, board.Product }
                    .Select(HardwareReportFormatHelper.NormalizeUnknownValue)
                    .Where(value => !value.Equals("Unknown", StringComparison.OrdinalIgnoreCase))))
                .Where(name => name.Length > 0).ToList();
            return new HardwareDiscoveryResult(displayNames.FirstOrDefault() ?? "Unknown Motherboard",
                () => FormatMotherboardReport(boards, firmware, bootMode), displayNames, boards.Length);
        }

        private static string FormatMotherboardReport(BoardSnapshot[] boards, BiosSnapshot[] firmware, uint bootMode)
        {
            var sb = new StringBuilder(HardwareReportFormatHelper.Section("MOTHERBOARD"));
            if (boards.Length == 0)
                sb.AppendLine().AppendLine("  No motherboard information found.");
            for (int index = 0; index < boards.Length; index++)
            {
                BoardSnapshot board = boards[index];
                sb.Append(HardwareReportFormatHelper.Group($"Motherboard #{index + 1}"));
                AppendKnownText(sb, "Manufacturer", board.Manufacturer);
                AppendKnownText(sb, "Product", board.Product);
                AppendKnownText(sb, "Version", board.Version);
                AppendKnownText(sb, "Serial", board.Serial);
            }

            sb.AppendLine().Append(HardwareReportFormatHelper.Section("BIOS"));
            if (bootMode == 1 || bootMode == 2)
                sb.AppendLine(HardwareReportFormatHelper.Label("Boot Mode", bootMode == 2 ? "UEFI" : "Legacy BIOS"));
            if (firmware.Length == 0)
                sb.AppendLine().AppendLine("  No BIOS information found.");
            for (int index = 0; index < firmware.Length; index++)
            {
                BiosSnapshot bios = firmware[index];
                sb.Append(HardwareReportFormatHelper.Group($"BIOS #{index + 1}"));
                AppendKnownText(sb, "Vendor", bios.Vendor);
                AppendKnownText(sb, "Version", bios.Version);
                sb.AppendLine(HardwareReportFormatHelper.Label("Release Date", HardwareReportFormatHelper.FormatWmiDate(
                    HardwareReportFormatHelper.NormalizeUnknownValue(bios.ReleaseDate))));
                AppendKnownText(sb, "Serial", bios.Serial);
            }
            return sb.ToString();
        }

        private static void AppendKnownText(StringBuilder sb, string label, string value) =>
            sb.AppendLine(HardwareReportFormatHelper.Label(label, HardwareReportFormatHelper.NormalizeUnknownValue(value)));

        private sealed class MemoryModule
        {
            internal readonly string Manufacturer, PartNumber, Serial, Bank, Slot;
            internal readonly long? CapacityBytes;
            internal readonly uint? Type, RatedSpeed, ConfiguredSpeed;

            internal MemoryModule(ManagementObject row)
            {
                Manufacturer = row["Manufacturer"] as string;
                PartNumber = row["PartNumber"] as string;
                Serial = row["SerialNumber"] as string;
                Bank = row["BankLabel"] as string;
                Slot = row["DeviceLocator"] as string;
                ulong? capacity = WmiQueryHelper.ReadUInt64(row["Capacity"]);
                if (capacity > 0 && capacity <= long.MaxValue)
                    CapacityBytes = (long)capacity.Value;
                Type = WmiQueryHelper.ReadUInt32(row["SMBIOSMemoryType"]);
                RatedSpeed = WmiQueryHelper.ReadUInt32(row["Speed"]);
                ConfiguredSpeed = WmiQueryHelper.ReadUInt32(row["ConfiguredClockSpeed"]);
            }
        }

        private sealed class BoardSnapshot
        {
            internal readonly string Manufacturer, Product, Version, Serial;

            internal BoardSnapshot(ManagementObject row)
            {
                Manufacturer = row["Manufacturer"] as string;
                Product = row["Product"] as string;
                Version = row["Version"] as string;
                Serial = row["SerialNumber"] as string;
            }
        }

        private sealed class BiosSnapshot
        {
            internal readonly string Vendor, Version, ReleaseDate, Serial;

            internal BiosSnapshot(ManagementObject row)
            {
                Vendor = row["Manufacturer"] as string;
                Version = row["SMBIOSBIOSVersion"] as string;
                ReleaseDate = row["ReleaseDate"] as string;
                Serial = row["SerialNumber"] as string;
            }
        }
    }
}
