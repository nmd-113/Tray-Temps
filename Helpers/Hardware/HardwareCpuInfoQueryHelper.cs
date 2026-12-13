using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Text;

namespace TrayTemps
{
    internal static class HardwareCpuInfoQueryHelper
    {
        internal static HardwareDiscoveryResult GetCpuInfo(Func<string, List<ManagementObject>> wmiQuery)
        {
            CpuSnapshot[] cpus = WmiQueryHelper.Collect(wmiQuery,
                "SELECT Name, Manufacturer, NumberOfCores, NumberOfLogicalProcessors, " +
                "MaxClockSpeed, SocketDesignation, ProcessorId, L2CacheSize, L3CacheSize, Architecture " +
                "FROM Win32_Processor", cpu => new CpuSnapshot(cpu));
            var displayNames = cpus.Select(cpu => HardwareReportFormatHelper.NormalizeUnknownValue(cpu.Name))
                .Where(name => name != "Unknown").ToList();
            string summary = displayNames.Count == 1
                ? displayNames[0]
                : displayNames.Count > 1 ? "Processors" : "Unknown CPU";
            return new HardwareDiscoveryResult(summary, () => FormatReport(cpus), displayNames, cpus.Length);
        }

        internal static string FormatCpuDetails(string details, bool hasSelectedCpu, string selectedCpuName, string selectedCpuIdentifier)
        {
            if (!hasSelectedCpu)
                return details;

            string section = HardwareReportFormatHelper.Section("CPU");
            string selection =
                HardwareReportFormatHelper.Label("Selected CPU", selectedCpuName) + Environment.NewLine +
                HardwareReportFormatHelper.Label("Identifier", selectedCpuIdentifier) + Environment.NewLine;

            return details != null && details.StartsWith(section, StringComparison.Ordinal)
                ? section + selection + details.Substring(section.Length)
                : section + selection + (details ?? string.Empty);
        }

        private static string FormatReport(CpuSnapshot[] cpus)
        {
            var sb = new StringBuilder(HardwareReportFormatHelper.Section("CPU"));
            if (cpus.Length == 0)
                sb.AppendLine().AppendLine("  No CPU information found.");
            for (int index = 0; index < cpus.Length; index++)
            {
                var cpu = cpus[index];
                sb.Append(HardwareReportFormatHelper.Group($"CPU #{index + 1}"));
                sb.AppendLine(HardwareReportFormatHelper.Label("Name", cpu.Name));
                sb.AppendLine(HardwareReportFormatHelper.Label("Manufacturer", cpu.Manufacturer));
                sb.AppendLine(HardwareReportFormatHelper.Label("Cores", cpu.Cores));
                sb.AppendLine(HardwareReportFormatHelper.Label("Threads", cpu.Threads));
                sb.AppendLine(HardwareReportFormatHelper.Label("Firmware Max Clock", HardwareReportFormatHelper.Unit(cpu.MaxClockMHz, "MHz")));
                sb.AppendLine(HardwareReportFormatHelper.Label("Socket", cpu.Socket));
                sb.AppendLine(HardwareReportFormatHelper.Label("Processor ID", cpu.ProcessorId));
                sb.AppendLine(HardwareReportFormatHelper.Label("L2 Cache", HardwareReportFormatHelper.Unit(cpu.L2CacheKb, "KB")));
                sb.AppendLine(HardwareReportFormatHelper.Label("L3 Cache", HardwareReportFormatHelper.Unit(cpu.L3CacheKb, "KB")));
                sb.AppendLine(HardwareReportFormatHelper.Label("Architecture", HardwareReportFormatHelper.GetCpuArchitectureString(cpu.Architecture)));
            }
            return sb.ToString();
        }

        private sealed class CpuSnapshot
        {
            internal readonly string Name, Manufacturer, Socket, ProcessorId;
            internal readonly uint? Cores, Threads, MaxClockMHz, L2CacheKb, L3CacheKb, Architecture;

            internal CpuSnapshot(ManagementObject row)
            {
                Name = row["Name"] as string;
                Manufacturer = row["Manufacturer"] as string;
                Socket = row["SocketDesignation"] as string;
                ProcessorId = row["ProcessorId"] as string;
                Cores = WmiQueryHelper.ReadUInt32(row["NumberOfCores"]);
                Threads = WmiQueryHelper.ReadUInt32(row["NumberOfLogicalProcessors"]);
                MaxClockMHz = WmiQueryHelper.ReadUInt32(row["MaxClockSpeed"]);
                L2CacheKb = WmiQueryHelper.ReadUInt32(row["L2CacheSize"]);
                L3CacheKb = WmiQueryHelper.ReadUInt32(row["L3CacheSize"]);
                Architecture = WmiQueryHelper.ReadUInt32(row["Architecture"]);
            }
        }
    }
}
