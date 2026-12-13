using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Text;
using LibreHardwareMonitor.Hardware;

namespace TrayTemps
{
    internal static class HardwareReportFormatHelper
    {
        internal static IComparer<string> NaturalTextComparer { get; } =
            Comparer<string>.Create(CompareNaturalText);

        internal static string Section(string title)
        {
            title = Safe(title).ToUpperInvariant();

            return
                $"{title}\r\n" +
                $"{new string('═', 64)}\r\n";
        }

        internal static string Group(string title)
        {
            title = Safe(title);

            return
                $"\r\n[{title}]\r\n" +
                $"{new string('─', Math.Min(64, title.Length + 2))}\r\n";
        }

        internal static string Label(string key, object value)
        {
            string k = SanitizeSingleLineText(key);
            if (string.IsNullOrWhiteSpace(k))
                k = "Info";

            string v = Safe(value);

            return $"  {k,-20} : {v}";
        }

        internal static string Safe(object value)
        {
            if (value == null)
                return "N/A";

            string text = SanitizeSingleLineText(value.ToString());

            if (string.IsNullOrWhiteSpace(text))
                return "N/A";

            return text;
        }

        internal static bool IsUsbStorageHardware(IHardware hardware)
        {
            return Safe(hardware?.Identifier)
                .StartsWith("/usb/", StringComparison.OrdinalIgnoreCase);
        }

        internal static string SanitizeSingleLineText(string text)
        {
            if (string.IsNullOrEmpty(text))
                return string.Empty;

            var cleaned = new StringBuilder(text.Length);
            bool previousWasSpace = false;

            foreach (char character in text)
            {
                if (character == '\0')
                    break;

                if (char.IsControl(character))
                {
                    if (char.IsWhiteSpace(character) && !previousWasSpace)
                    {
                        cleaned.Append(' ');
                        previousWasSpace = true;
                    }

                    continue;
                }

                cleaned.Append(character);
                previousWasSpace = char.IsWhiteSpace(character);
            }

            return cleaned.ToString().Trim();
        }

        internal static string NormalizeUnknownValue(object value)
        {
            if (value == null)
                return "Unknown";

            string text = SanitizeSingleLineText(value.ToString());

            if (string.IsNullOrWhiteSpace(text) ||
                text.Equals("N/A", StringComparison.OrdinalIgnoreCase) ||
                text.Equals("NONE", StringComparison.OrdinalIgnoreCase) ||
                text.Equals("Undefined", StringComparison.OrdinalIgnoreCase) ||
                text.Equals("Not Specified", StringComparison.OrdinalIgnoreCase) ||
                text.Equals("To Be Filled By O.E.M.", StringComparison.OrdinalIgnoreCase) ||
                text.Equals("Default string", StringComparison.OrdinalIgnoreCase))
            {
                return "Unknown";
            }

            return text;
        }

        internal static string Unit(object value, string unit)
        {
            string text = Safe(value);

            if (text == "N/A")
                return text;

            return $"{text} {unit}";
        }

        internal static string SizeHuman(object bytesObj, bool useBinaryUnitLabels = false)
        {
            try
            {
                if (bytesObj == null)
                    return "N/A";

                double bytes = Convert.ToDouble(bytesObj);

                if (bytes <= 0)
                    return "0 B";

                string[] suffixes = useBinaryUnitLabels
                    ? new[] { "B", "KiB", "MiB", "GiB", "TiB" }
                    : new[] { "B", "KB", "MB", "GB", "TB" };
                int index = 0;

                while (bytes >= 1024 && index < suffixes.Length - 1)
                {
                    bytes /= 1024;
                    index++;
                }

                return $"{bytes:0.0} {suffixes[index]}";
            }
            catch
            {
                return "N/A";
            }
        }

        internal static string FormatWmiDate(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value == "N/A")
                return "N/A";

            try
            {
                return ManagementDateTimeConverter.ToDateTime(value).ToString("yyyy-MM-dd");
            }
            catch
            {
                return Safe(value);
            }
        }

        internal static uint ToUInt(object value)
        {
            try
            {
                if (value == null)
                    return 0;

                return Convert.ToUInt32(value);
            }
            catch
            {
                return 0;
            }
        }

        internal static string RegistryValueToString(object value)
        {
            if (value == null)
                return string.Empty;

            if (value is string s)
                return SanitizeSingleLineText(s);

            if (value is string[] array)
                return string.Join(", ", array.Select(SanitizeSingleLineText));

            return SanitizeSingleLineText(value.ToString());
        }

        internal static string GetCpuArchitectureString(object value)
        {
            if (value == null || value == DBNull.Value)
                return "N/A";

            uint code = ToUInt(value);

            switch (code)
            {
                case 0:
                    return "x86";

                case 5:
                    return "ARM";

                case 9:
                    return "x64";

                case 12:
                    return "ARM64";

                default:
                    return code == 0 ? "N/A" : code.ToString();
            }
        }

        internal static string GetMemoryTypeString(uint type)
        {
            switch (type)
            {
                case 20:
                    return "DDR";

                case 21:
                    return "DDR2";

                case 24:
                    return "DDR3";

                case 26:
                    return "DDR4";

                case 27:
                    return "LPDDR";

                case 28:
                    return "LPDDR2";

                case 29:
                    return "LPDDR3";

                case 30:
                    return "LPDDR4";

                case 34:
                    return "DDR5";

                case 35:
                    return "LPDDR5";

                default:
                    return type == 0 ? "Unknown" : $"Unknown ({type})";
            }
        }

        internal static string FormatRamConfiguration(List<long> capacities)
        {
            if (capacities == null || capacities.Count == 0) return "";

            var stickGroups = capacities.GroupBy(capacity => capacity).OrderByDescending(group => group.Key);
            string config = string.Join(" + ", stickGroups.Select(group => $"{group.Count()}×{FormatRamCapacity(group.Key)}"));
            return $"({config})";
        }

        internal static string FormatRamCapacity(long bytes) =>
            bytes >= 1024L * 1024 * 1024 ? $"{bytes / (1024d * 1024 * 1024):0.##} GiB" :
            $"{bytes / (1024d * 1024):0.##} MiB";

        internal static string FormatSmartLifeInfo(float remainingPercent, float? usedPercent)
        {
            if (usedPercent.HasValue)
                return $"{remainingPercent:0.0} % ({usedPercent.Value:0.0} % used)";

            return $"{remainingPercent:0.0} %";
        }

        internal static string GetDiskDisplayTitle(object modelValue, object serialValue)
        {
            string diskModel = Safe(modelValue);
            string diskSerial = Safe(serialValue);

            return !diskModel.Equals("N/A", StringComparison.OrdinalIgnoreCase)
                ? diskModel
                : (!diskSerial.Equals("N/A", StringComparison.OrdinalIgnoreCase) ? diskSerial : "Unknown Disk");
        }

        internal static bool IsStorageHealthSensor(ISensor sensor)
        {
            if (sensor == null)
                return false;

            string name = Safe(sensor.Name);

            if (sensor.SensorType == SensorType.Temperature)
                return true;

            string[] healthTerms =
            {
                "life",
                "health",
                "wear",
                "spare",
                "percentage used",
                "media errors",
                "unsafe shutdown",
                "power on hours",
                "power cycles",
                "data integrity",
                "available reserved"
            };

            return healthTerms.Any(term => name.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        internal static bool IsCanonicalStorageLifeSensor(ISensor sensor)
        {
            if (sensor == null)
                return false;

            string name = Safe(sensor.Name);

            return name.Equals("Life", StringComparison.OrdinalIgnoreCase) ||
                   name.IndexOf("percentage used", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   (name.IndexOf("life", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    (name.IndexOf("remaining", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     name.IndexOf("left", StringComparison.OrdinalIgnoreCase) >= 0));
        }

        // LHM 0.9.7-pre722 exposes the NVMe E4 SMART attribute through a sensor
        // named "Percentage Used", but its value is DiskInfoToolkit's normalized
        // health value (100 - the raw NVMe percentage-used byte).  Keep that
        // library-specific detail out of the generic percentage-used fallback.
        internal static bool IsLhmNvmePercentageUsedSensor(ISensor sensor)
        {
            return IsLhmNvmeHealthSensor(sensor, "Percentage Used", 27);
        }

        internal static bool IsLhmNvmeLifeSensor(ISensor sensor)
        {
            return IsLhmNvmeHealthSensor(sensor, "Life", 20);
        }

        internal static bool HasUnavailableLhmNvmeHealthSensors(IEnumerable<ISensor> sensors)
        {
            if (sensors == null)
                return false;

            ISensor availableSpare = null;
            ISensor spareThreshold = null;
            ISensor percentageUsed = null;

            foreach (ISensor sensor in sensors)
            {
                if (IsLhmNvmeHealthSensor(sensor, "Available Spare", 25))
                    availableSpare = sensor;
                else if (IsLhmNvmeHealthSensor(sensor, "Available Spare Threshold", 26))
                    spareThreshold = sensor;
                else if (IsLhmNvmePercentageUsedSensor(sensor))
                    percentageUsed = sensor;
            }

            return IsZeroLevelValue(availableSpare) &&
                   IsZeroLevelValue(spareThreshold) &&
                   IsZeroLevelValue(percentageUsed);
        }

        internal static bool IsUnavailableLhmNvmeHealthSensor(ISensor sensor)
        {
            if (sensor == null)
                return false;

            return IsLhmNvmeHealthSensor(sensor, "Available Spare", 25) ||
                   IsLhmNvmeHealthSensor(sensor, "Available Spare Threshold", 26) ||
                   IsLhmNvmePercentageUsedSensor(sensor) ||
                   (IsLhmNvmeLifeSensor(sensor) && IsZeroLevelValue(sensor));
        }

        internal static string FormatStorageSensorValue(ISensor sensor, IEnumerable<ISensor> driveSensors)
            => sensor == null ? "N/A" : FormatSensorValue(sensor.SensorType, GetStorageSensorDisplayReading(sensor, driveSensors));

        internal static float? GetStorageSensorDisplayReading(ISensor sensor, IEnumerable<ISensor> driveSensors)
        {
            if (IsLhmNvmePercentageUsedSensor(sensor) &&
                !HasUnavailableLhmNvmeHealthSensors(driveSensors) &&
                sensor.Value.HasValue)
            {
                // See the note above: this is the inverse of LHM's normalized
                // value, not the generic percentage-used conversion.
                float used = 100 - sensor.Value.Value;

                if (!float.IsNaN(used) && !float.IsInfinity(used) && used >= 0 && used <= 100)
                    return used;
            }

            return sensor.Value;
        }

        internal static IEnumerable<ISensor> DistinctSensors(IEnumerable<ISensor> sensors)
        {
            if (sensors == null)
                yield break;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (ISensor sensor in sensors)
            {
                if (sensor == null)
                    continue;

                string identifier = sensor.Identifier.ToString();
                string key = string.IsNullOrWhiteSpace(identifier)
                    ? $"{sensor.SensorType}|{sensor.Index}|{Safe(sensor.Name)}"
                    : identifier;

                if (seen.Add(key))
                    yield return sensor;
            }
        }

        internal static int GetStorageHealthSortOrder(ISensor sensor)
        {
            string name = Safe(sensor?.Name);

            if (name.IndexOf("remaining", StringComparison.OrdinalIgnoreCase) >= 0)
                return 0;

            if (name.IndexOf("percentage used", StringComparison.OrdinalIgnoreCase) >= 0)
                return 1;

            if (name.IndexOf("temperature", StringComparison.OrdinalIgnoreCase) >= 0)
                return 2;

            if (name.IndexOf("spare", StringComparison.OrdinalIgnoreCase) >= 0)
                return 3;

            if (name.IndexOf("wear", StringComparison.OrdinalIgnoreCase) >= 0)
                return 4;

            return 10;
        }

        internal static string FormatSensorValue(ISensor sensor) =>
            sensor == null ? "N/A" : FormatSensorValue(sensor.SensorType, sensor.Value);

        internal static string FormatSensorValue(SensorType type, float? reading)
        {
            if (!reading.HasValue)
                return "N/A";

            float value = reading.Value;
            if (float.IsNaN(value) || float.IsInfinity(value))
                return "N/A";

            switch (type)
            {
                case SensorType.Temperature:
                    return $"{value:0.0} °C";

                case SensorType.Load:
                case SensorType.Level:
                    return $"{value:0.0} %";

                case SensorType.Clock:
                    return $"{value:0} MHz";

                case SensorType.Power:
                    return $"{value:0.0} W";

                case SensorType.Voltage:
                    return $"{value:0.000} V";

                case SensorType.Fan:
                    return $"{value:0} RPM";

                case SensorType.Data:
                    return $"{value:0.0} GB";

                case SensorType.SmallData:
                    return $"{value:0.0} MB";

                case SensorType.Throughput:
                    return FormatBytesPerSecond(value);

                case SensorType.TimeSpan:
                    return $"{value:0.0} h";

                case SensorType.Energy:
                    return $"{value:0.0} Wh";

                default:
                    return value.ToString("0.##", CultureInfo.InvariantCulture);
            }
        }

        // LibreHardwareMonitor throughput sensors are reported in bytes per second.
        internal static string FormatBytesPerSecond(double bytesPerSecond)
        {
            double value = bytesPerSecond;
            string[] suffixes = { "B/s", "KB/s", "MB/s", "GB/s", "TB/s" };
            int index = 0;

            while (value >= 1024 && index < suffixes.Length - 1)
            {
                value /= 1024;
                index++;
            }

            return $"{value:0.0} {suffixes[index]}";
        }

        internal static string NormalizeHardwareText(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            text = text.ToUpperInvariant();
            var sb = new StringBuilder(text.Length);

            foreach (char c in text)
            {
                if (char.IsLetterOrDigit(c))
                    sb.Append(c);
            }

            return sb.ToString();
        }

        internal static string GetRemainingLifeText(IEnumerable<ISensor> sensors)
        {
            foreach (var sensor in sensors)
            {
                string name = Safe(sensor.Name);

                if (name.IndexOf("remaining", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    name.IndexOf("life", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return FormatSensorValue(sensor);
                }

                if (name.IndexOf("life", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    name.IndexOf("left", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return FormatSensorValue(sensor);
                }
            }

            foreach (var sensor in sensors)
            {
                string name = Safe(sensor.Name);

                if (name.Equals("Life", StringComparison.OrdinalIgnoreCase))
                    return FormatSensorValue(sensor);
            }

            foreach (var sensor in sensors)
            {
                string name = Safe(sensor.Name);

                if (name.IndexOf("percentage used", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    sensor.Value.HasValue &&
                    !IsLhmNvmePercentageUsedSensor(sensor))
                {
                    float used = sensor.Value.Value;

                    if (float.IsNaN(used) || float.IsInfinity(used) || used < 0)
                        continue;

                    float remaining = Math.Max(0, 100 - used);
                    return $"{remaining:0.0} % ({used:0.0} % used)";
                }
            }

            // LHM 0.9.7-pre722 reports the NVMe E4 value as normalized remaining
            // life even though the sensor is named "Percentage Used". Reuse that
            // validated interpretation for the canonical Life Remaining field.
            foreach (var sensor in sensors)
            {
                if (!IsLhmNvmePercentageUsedSensor(sensor) ||
                    HasUnavailableLhmNvmeHealthSensors(sensors) ||
                    !sensor.Value.HasValue)
                {
                    continue;
                }

                float remaining = sensor.Value.Value;
                if (!float.IsNaN(remaining) && !float.IsInfinity(remaining) &&
                    remaining >= 0 && remaining <= 100)
                {
                    return $"{remaining:0.0} %";
                }
            }

            return null;
        }

        private static bool IsLhmNvmeHealthSensor(ISensor sensor, string name, int index)
        {
            if (sensor == null || sensor.SensorType != SensorType.Level ||
                !Safe(sensor.Name).Equals(name, StringComparison.OrdinalIgnoreCase) ||
                sensor.Index != index)
            {
                return false;
            }

            string identifier = sensor.Identifier.ToString();
            return identifier.StartsWith("/nvme/", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsZeroLevelValue(ISensor sensor)
        {
            return sensor != null && sensor.Value.HasValue &&
                   !float.IsNaN(sensor.Value.Value) && !float.IsInfinity(sensor.Value.Value) &&
                   Math.Abs(sensor.Value.Value) < 0.001f;
        }

        private static int CompareNaturalText(string left, string right)
        {
            left = left ?? string.Empty;
            right = right ?? string.Empty;

            int leftIndex = 0;
            int rightIndex = 0;

            while (leftIndex < left.Length && rightIndex < right.Length)
            {
                bool leftIsDigit = char.IsDigit(left[leftIndex]);
                bool rightIsDigit = char.IsDigit(right[rightIndex]);

                if (leftIsDigit && rightIsDigit)
                {
                    int leftRunStart = leftIndex;
                    int rightRunStart = rightIndex;

                    while (leftIndex < left.Length && char.IsDigit(left[leftIndex]))
                        leftIndex++;
                    while (rightIndex < right.Length && char.IsDigit(right[rightIndex]))
                        rightIndex++;

                    int leftSignificantStart = leftRunStart;
                    int rightSignificantStart = rightRunStart;

                    while (leftSignificantStart < leftIndex - 1 && left[leftSignificantStart] == '0')
                        leftSignificantStart++;
                    while (rightSignificantStart < rightIndex - 1 && right[rightSignificantStart] == '0')
                        rightSignificantStart++;

                    int leftDigitCount = leftIndex - leftSignificantStart;
                    int rightDigitCount = rightIndex - rightSignificantStart;

                    if (leftDigitCount != rightDigitCount)
                        return leftDigitCount.CompareTo(rightDigitCount);

                    for (int i = 0; i < leftDigitCount; i++)
                    {
                        int comparison = left[leftSignificantStart + i].CompareTo(right[rightSignificantStart + i]);
                        if (comparison != 0)
                            return comparison;
                    }

                    int leftRunLength = leftIndex - leftRunStart;
                    int rightRunLength = rightIndex - rightRunStart;
                    if (leftRunLength != rightRunLength)
                        return leftRunLength.CompareTo(rightRunLength);

                    continue;
                }

                char leftCharacter = char.ToUpperInvariant(left[leftIndex]);
                char rightCharacter = char.ToUpperInvariant(right[rightIndex]);

                if (leftCharacter != rightCharacter)
                    return leftCharacter.CompareTo(rightCharacter);

                leftIndex++;
                rightIndex++;
            }

            if (leftIndex != left.Length || rightIndex != right.Length)
                return (left.Length - leftIndex).CompareTo(right.Length - rightIndex);

            return string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
        }
    }
}
