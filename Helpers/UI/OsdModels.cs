using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace TrayTemps
{
    // An explicitly empty settings section has no legacy appearance to preserve.
    // Keep ordinary nonempty objects on the existing migration path.
    internal sealed class OsdSettingsJsonConverter : JsonConverter<OsdConfiguration>
    {
        public override OsdConfiguration Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.StartObject)
            {
                var lookahead = reader;
                if (lookahead.Read() && lookahead.TokenType == JsonTokenType.EndObject)
                {
                    reader = lookahead;
                    return OsdConfiguration.CreateAppDefault();
                }
            }
            return JsonSerializer.Deserialize<OsdConfiguration>(ref reader, options);
        }

        public override void Write(Utf8JsonWriter writer, OsdConfiguration value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value, options);
    }

    public enum OsdPosition
    {
        TopLeft,
        TopCenter,
        TopRight,
        CenterLeft,
        Center,
        CenterRight,
        BottomLeft,
        BottomCenter,
        BottomRight
    }

    public enum OsdLabelMode
    {
        Short,
        // Value 2 preserves compatibility with existing settings files.
        Custom = 2
    }

    public enum OsdMetricGroupingMode
    {
        Disabled,
        LoadAndTemps,
        LoadTempsAndUsedMemory
    }

    internal enum OsdItemKind
    {
        CpuTemperature,
        GpuTemperature,
        CpuUsage,
        GpuUsage,
        RamUsage,
        VramUsage,
        Fps,
        CurrentTime,
        FpsOnePercentLow,
        AverageFps,
        FrameTime,
        FrameTimeGraph
    }

    [Flags]
    internal enum OsdHotkeyModifiers
    {
        None = 0,
        Alt = 1,
        Control = 2,
        Shift = 4
    }

    public sealed class OsdConfiguration
    {
        internal const int DefaultFrameTimeGraphWidth = 80;
        internal const int MinFrameTimeGraphWidth = 20;
        internal const int MaxFrameTimeGraphWidth = 800;
        internal const int DefaultFrameTimeGraphHeight = 20;
        internal const int MinFrameTimeGraphHeight = 8;
        internal const int MaxFrameTimeGraphHeight = 400;

        internal static OsdConfiguration CreateAppDefault()
        {
            var config = new OsdConfiguration { Enabled = false, ShowCpu = true, ShowGpu = true, LabelValueSpacing = 10,
                RowsSpacing = 5, ColumnsSpacing = 20, ScreenMargin = 10, Columns = 1,
                ItemOrder = "CpuTemperature,GpuTemperature,CpuUsage,GpuUsage,RamUsage,VramUsage,Fps,FpsOnePercentLow,CurrentTime,AverageFps,FrameTime,FrameTimeGraph" };
            config.LabelOverrides = new Dictionary<string, string>(StringComparer.Ordinal);
            config.MetricGroups = new Dictionary<string, string>(StringComparer.Ordinal);
            config.MetricStyles = new Dictionary<string, OsdMetricStyle>(StringComparer.Ordinal);
            foreach (string key in OsdMetricDefinitions.Keys)
            {
                config.LabelOverrides[key] = OsdMetricDefinitions.DefaultLabel(config, key);
                config.MetricStyles[key] = new OsdMetricStyle { FontFamily = OsdFontHelper.EmbeddedJetBrainsMonoExtraBoldDisplayName,
                    FontSize = 10, LabelColor = Color.White.ToArgb(), ValueColor = Color.White.ToArgb() };
            }
            return config;
        }

        private int _labelValueSpacing = 10;
        private bool _hasExplicitLabelValueSpacing;

        public bool Enabled { get; set; }
        public bool ShowOnlyInGames { get; set; }
        private string _excludedProcesses = "";
        public string ExcludedProcesses
        {
            get => _excludedProcesses;
            set => _excludedProcesses = value ?? "";
        }
        public OsdPosition Position { get; set; } = OsdPosition.TopRight;
        public bool ShowCpu { get; set; } = true;
        public bool ShowGpu { get; set; } = true;
        public string FontFamily { get; set; } = OsdFontHelper.DefaultFamily;
        public float FontSize { get; set; } = 16f;
        public int CpuFontColor { get; set; } = Color.Aqua.ToArgb();
        public int GpuFontColor { get; set; } = Color.Gold.ToArgb();
        public int RamFontColor { get; set; } = Color.LightGreen.ToArgb();
        public int VramFontColor { get; set; } = Color.Violet.ToArgb();
        public int FpsFontColor { get; set; } = Color.WhiteSmoke.ToArgb();
        public int? BackgroundColor { get; set; } = Color.FromArgb(24, 24, 24).ToArgb();
        public int BackgroundOpacityPercent { get; set; } = 100;
        public int BackgroundCornerRoundness { get; set; }
        // Kept for compatibility with settings written before background opacity was adjustable.
        public bool TransparentBackground { get; set; }
        public int OpacityPercent { get; set; } = 90;
        public bool ShowCpuUsage { get; set; }
        public bool ShowGpuUsage { get; set; }
        public bool ShowRamUsage { get; set; }
        public bool ShowVramUsage { get; set; }
        public bool ShowFps { get; set; }
        public bool ShowFpsOnePercentLow { get; set; }
        public bool ShowCurrentTime { get; set; }
        public bool ShowAverageFps { get; set; }
        public bool ShowFrameTime { get; set; }
        public bool ShowFrameTimeGraph { get; set; }
        public int FrameTimeGraphWidth { get; set; } = DefaultFrameTimeGraphWidth;
        public int FrameTimeGraphHeight { get; set; } = DefaultFrameTimeGraphHeight;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public decimal? FpsRefreshIntervalSeconds { get; set; }
        public bool CombineTemperatureAndUsage { get; set; }
        public OsdMetricGroupingMode? MetricGroupingMode { get; set; }
        public OsdLabelMode LabelMode { get; set; } = OsdLabelMode.Short;
        public string CustomCpuLabel { get; set; } = "CPU Temp";
        public string CustomGpuLabel { get; set; } = "GPU Temp";
        public string CustomCpuUsageLabel { get; set; } = "CPU Load";
        public string CustomGpuUsageLabel { get; set; } = "GPU Load";
        public string CustomRamLabel { get; set; } = "RAM Use";
        public string CustomVramLabel { get; set; } = "VRAM Use";
        public string CustomFpsLabel { get; set; } = "FPS";
        public string CustomTimeLabel { get; set; } = "Time";
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, string> LabelOverrides { get; set; }
        public Dictionary<string, string> MetricGroups { get; set; }
        // Retained for old settings/preset JSON; captions now come from MetricGroups.
        public Dictionary<string, string> GroupLabels { get; set; }
        // Legacy grouped children hid captions while retaining standalone labels.
        public Dictionary<string, string> GroupedLabelOverrides { get; set; }
        public Dictionary<string, OsdMetricStyle> MetricStyles { get; set; }
        public Dictionary<string, int> MetricLabelValueGaps { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        // Retained for old JSON; rendering always uses built-in group spacing.
        public string GroupSeparator { get; set; }
        public int LabelValueSpacing
        {
            get => _labelValueSpacing;
            set
            {
                _labelValueSpacing = value;
                _hasExplicitLabelValueSpacing = true;
            }
        }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        // Legacy JSON only; migrated into the common per-metric gap settings.
        public int? FpsLabelValueSpacing { get; set; }

        public int RowsSpacing { get; set; } = 5;
        public int ColumnsSpacing { get; set; } = 20;
        public int GroupedValuesGapPercent { get; set; } = 100;

        // Nullable legacy properties allow existing settings to migrate to the universal value.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? CpuTemperatureSpacing { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? GpuTemperatureSpacing { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? CpuUsageSpacing { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? GpuUsageSpacing { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? RamUsageSpacing { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? VramUsageSpacing { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? FpsSpacing { get; set; }
        public int ScreenMargin { get; set; } = 10;
        public int ExternalSpacing { get; set; }
        public int Columns { get; set; } = 1;
        public string ItemOrder { get; set; } =
            "CpuTemperature,GpuTemperature,CpuUsage,GpuUsage,RamUsage,VramUsage,Fps,FpsOnePercentLow,CurrentTime";
        public bool HotkeyEnabled { get; set; }
        public int HotkeyModifiers { get; set; } =
            (int)(OsdHotkeyModifiers.Control | OsdHotkeyModifiers.Shift);
        public int HotkeyKey { get; set; } = (int)Keys.O;

        internal OsdConfiguration Clone()
        {
            var clone = (OsdConfiguration)MemberwiseClone();
            if (LabelOverrides != null) clone.LabelOverrides = new Dictionary<string, string>(LabelOverrides, StringComparer.Ordinal);
            if (MetricGroups != null) clone.MetricGroups = new Dictionary<string, string>(MetricGroups, StringComparer.Ordinal);
            if (GroupLabels != null)
            {
                clone.GroupLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var pair in GroupLabels) clone.GroupLabels[pair.Key] = pair.Value;
            }
            if (GroupedLabelOverrides != null) clone.GroupedLabelOverrides = new Dictionary<string, string>(GroupedLabelOverrides, StringComparer.Ordinal);
            if (MetricStyles != null) clone.MetricStyles = MetricStyles.ToDictionary(pair => pair.Key, pair => pair.Value?.Clone(), StringComparer.Ordinal);
            if (MetricLabelValueGaps != null)
            {
                clone.MetricLabelValueGaps = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var pair in MetricLabelValueGaps) clone.MetricLabelValueGaps[pair.Key] = pair.Value;
            }
            return clone;
        }

        [JsonIgnore]
        internal bool HasExplicitLabelValueSpacing => _hasExplicitLabelValueSpacing;
    }

    public sealed class OsdMetricStyle
    {
        public string FontFamily { get; set; }
        public float FontSize { get; set; }
        public int LabelColor { get; set; }
        public int ValueColor { get; set; }
        internal OsdMetricStyle Clone() => (OsdMetricStyle)MemberwiseClone();
    }

    internal static class OsdColorHelper
    {
        internal static Color GetDefaultBackground(bool lightMode)
        {
            return lightMode ? Color.FromArgb(242, 246, 252) : Color.FromArgb(24, 24, 24);
        }

        internal static Color GetOpaqueColor(int argb)
        {
            Color color = Color.FromArgb(argb);
            return Color.FromArgb(color.R, color.G, color.B);
        }
    }

    internal static class OsdFontHelper
    {
        internal const string EmbeddedJetBrainsMonoExtraBoldDisplayName = "JetBrains Mono ExtraBold";
        internal const string EmbeddedJetBrainsMonoRegularDisplayName = "JetBrains Mono";
        internal const string DefaultFamily = EmbeddedJetBrainsMonoExtraBoldDisplayName;
        private static readonly Lazy<string[]> AvailableFamilyNames = new Lazy<string[]>(LoadAvailableFamilyNames, true);

        // Keep saved settings from older releases working after replacing the embedded font.
        internal static string NormalizeFamilyName(string familyName)
        {
            if (IsEmbeddedRegularFamily(familyName))
                return EmbeddedJetBrainsMonoRegularDisplayName;

            if (IsEmbeddedExtraBoldFamily(familyName))
                return EmbeddedJetBrainsMonoExtraBoldDisplayName;

            return familyName;
        }

        internal static string[] GetAvailableFamilyNames()
        {
            return (string[])AvailableFamilyNames.Value.Clone();
        }

        private static string[] LoadAvailableFamilyNames()
        {
            FontFamily[] families = FontFamily.Families;
            try
            {
                return families
                    .Select(family => family.Name)
                    .Concat(new[] { EmbeddedJetBrainsMonoExtraBoldDisplayName, EmbeddedJetBrainsMonoRegularDisplayName, "Consolas" })
                    .Where(name =>
                        !string.Equals(name, EmbeddedFonts.Regular?.Name, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(name, EmbeddedFonts.ExtraBold?.Name, StringComparison.OrdinalIgnoreCase))
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            finally
            {
                foreach (FontFamily family in families)
                    family.Dispose();
            }
        }

        internal static Font CreateFont(string familyName, float size)
        {
            float safeSize = Math.Max(6f, Math.Min(48f, size));
            return CreateFont(familyName, safeSize, GraphicsUnit.Point);
        }

        internal static Font CreatePixelFont(string familyName, float size)
        {
            return CreateFont(familyName, size, GraphicsUnit.Pixel);
        }

        private static Font CreateFont(string familyName, float size, GraphicsUnit unit)
        {
            EmbeddedFonts.Initialize();
            familyName = NormalizeFamilyName(
                string.IsNullOrWhiteSpace(familyName) ? DefaultFamily : familyName);

            try
            {
                if (IsEmbeddedRegularFamily(familyName) && EmbeddedFonts.Regular != null)
                {
                    return new Font(EmbeddedFonts.Regular, size, FontStyle.Regular, unit);
                }

                if (IsEmbeddedExtraBoldFamily(familyName) && EmbeddedFonts.ExtraBold != null)
                {
                    return new Font(EmbeddedFonts.ExtraBold, size, FontStyle.Regular, unit);
                }

                return new Font(
                    familyName,
                    size,
                    FontStyle.Bold,
                    unit);
            }
            catch
            {
                return new Font(EmbeddedFonts.ExtraBold, size, FontStyle.Regular, unit);
            }
        }

        internal static bool IsEmbeddedExtraBoldFamily(string familyName)
        {
            return string.Equals(familyName, EmbeddedJetBrainsMonoExtraBoldDisplayName, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(familyName, EmbeddedFonts.ExtraBold?.Name, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(familyName, "Oxanium ExtraBold", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(familyName, "Bunken Tech Sans Pro Bold", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsEmbeddedRegularFamily(string familyName)
        {
            return string.Equals(familyName, EmbeddedJetBrainsMonoRegularDisplayName, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(familyName, "Oxanium", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(familyName, EmbeddedFonts.Regular?.Name, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(familyName, "Bunken Tech Sans Pro Book", StringComparison.OrdinalIgnoreCase);
        }
    }

    internal sealed class OsdMetric
    {
        internal OsdMetric(string label, string value, Color? textColor = null)
        {
            Label = label ?? string.Empty;
            Value = value ?? "N/A";
            TextColor = textColor;
        }

        internal string Label { get; }
        internal string Value { get; }
        internal string Key { get; set; }
        internal OsdMetricStyle Style { get; set; }
        internal List<OsdMetric> Members { get; set; }
        internal FrameGraphPoint[] Graph { get; set; }
        internal float GraphOffset { get; set; }
        internal string ValueWidthTemplate { get; set; }
        internal string AlternateValueWidthTemplate { get; set; }
        internal Color? TextColor { get; }
    }

    internal static class OsdClockHelper
    {
        internal static OsdMetric CreateMetric(DateTime localTime, CultureInfo culture, string label)
        {
            // CurrentCulture includes Windows regional overrides, including its short-time pattern.
            string pattern = GetTimePattern(culture.DateTimeFormat.ShortTimePattern);
            return new OsdMetric(label, localTime.ToString(pattern, culture))
            {
                ValueWidthTemplate = GetWidthTemplate(new DateTime(2000, 1, 1, 1, 11, 0), pattern, culture),
                AlternateValueWidthTemplate = GetWidthTemplate(new DateTime(2000, 1, 1, 13, 11, 0), pattern, culture)
            };
        }

        private static string GetWidthTemplate(DateTime time, string pattern, CultureInfo culture)
        {
            return Regex.Replace(time.ToString(pattern, culture), "[0-9]", "#");
        }

        private static string GetTimePattern(string shortTimePattern)
        {
            var result = new StringBuilder();
            int lastFieldEnd = 0;
            // Keep quoted/escaped literals and regional separators; pad hours/minutes and omit seconds.
            foreach (Match match in Regex.Matches(shortTimePattern,
                @"'(?:\\.|[^'\\])*'|""(?:\\.|[^""\\])*""|\\.|%[hHmstfF]|[hHmstfF]+|."))
            {
                string token = match.Value;
                char field = token[0] == '%' && token.Length > 1 ? token[1] : token[0];
                switch (field)
                {
                    case 'h':
                    case 'H':
                    case 'm':
                        result.Append(field, 2);
                        lastFieldEnd = result.Length;
                        break;
                    case 't':
                        result.Append(token);
                        lastFieldEnd = result.Length;
                        break;
                    case 's':
                    case 'f':
                    case 'F':
                        result.Length = lastFieldEnd;
                        break;
                    default:
                        result.Append(token);
                        break;
                }
            }
            return result.ToString().Trim();
        }
    }

    internal static class OsdHotkeyHelper
    {
        internal const OsdHotkeyModifiers DefaultModifiers =
            OsdHotkeyModifiers.Control | OsdHotkeyModifiers.Shift;
        internal const Keys DefaultKey = Keys.O;
        internal const OsdHotkeyModifiers AllowedModifiers =
            OsdHotkeyModifiers.Alt | OsdHotkeyModifiers.Control | OsdHotkeyModifiers.Shift;

        internal static bool TryParse(Keys keyData, out OsdHotkeyModifiers modifiers, out Keys key)
        {
            modifiers = OsdHotkeyModifiers.None;
            if ((keyData & Keys.Control) != 0) modifiers |= OsdHotkeyModifiers.Control;
            if ((keyData & Keys.Shift) != 0) modifiers |= OsdHotkeyModifiers.Shift;
            if ((keyData & Keys.Alt) != 0) modifiers |= OsdHotkeyModifiers.Alt;
            key = keyData & Keys.KeyCode;
            return IsValid(modifiers, key);
        }

        internal static Keys ToKeyData(OsdHotkeyModifiers modifiers, Keys key)
        {
            Keys keyData = key & Keys.KeyCode;
            if ((modifiers & OsdHotkeyModifiers.Control) != 0) keyData |= Keys.Control;
            if ((modifiers & OsdHotkeyModifiers.Shift) != 0) keyData |= Keys.Shift;
            if ((modifiers & OsdHotkeyModifiers.Alt) != 0) keyData |= Keys.Alt;
            return keyData;
        }

        internal static bool IsValid(OsdHotkeyModifiers modifiers, Keys key)
        {
            Keys keyCode = key & Keys.KeyCode;
            return (modifiers & AllowedModifiers) != OsdHotkeyModifiers.None &&
                   (modifiers & ~AllowedModifiers) == OsdHotkeyModifiers.None &&
                   keyCode != Keys.None &&
                   keyCode != Keys.KeyCode &&
                   keyCode != Keys.ControlKey &&
                   keyCode != Keys.ShiftKey &&
                   keyCode != Keys.Menu &&
                   keyCode != Keys.LWin &&
                   keyCode != Keys.RWin &&
                   keyCode != Keys.LButton &&
                   keyCode != Keys.RButton &&
                   keyCode != Keys.MButton &&
                   keyCode != Keys.XButton1 &&
                   keyCode != Keys.XButton2 &&
                   Enum.IsDefined(typeof(Keys), keyCode);
        }

        internal static string Format(OsdHotkeyModifiers modifiers, Keys key)
        {
            var parts = new List<string>();

            if ((modifiers & OsdHotkeyModifiers.Control) != 0)
                parts.Add("Ctrl");
            if ((modifiers & OsdHotkeyModifiers.Shift) != 0)
                parts.Add("Shift");
            if ((modifiers & OsdHotkeyModifiers.Alt) != 0)
                parts.Add("Alt");

            Keys keyCode = key & Keys.KeyCode;
            if (keyCode != Keys.None)
                parts.Add(GetKeyDisplayName(keyCode));

            return string.Join(" + ", parts);
        }

        private static string GetKeyDisplayName(Keys key)
        {
            if (key >= Keys.D0 && key <= Keys.D9)
                return ((int)(key - Keys.D0)).ToString();

            if (key >= Keys.NumPad0 && key <= Keys.NumPad9)
                return "Num " + ((int)(key - Keys.NumPad0));

            return key.ToString();
        }
    }

    internal static class OsdItemOrderHelper
    {
        private static readonly OsdItemKind[] DefaultOrder =
        {
            OsdItemKind.CpuTemperature,
            OsdItemKind.GpuTemperature,
            OsdItemKind.CpuUsage,
            OsdItemKind.GpuUsage,
            OsdItemKind.RamUsage,
            OsdItemKind.VramUsage,
            OsdItemKind.Fps,
            OsdItemKind.FpsOnePercentLow,
            OsdItemKind.CurrentTime,
            OsdItemKind.AverageFps,
            OsdItemKind.FrameTime,
            OsdItemKind.FrameTimeGraph
        };

        internal static List<OsdItemKind> Parse(string value)
        {
            var result = new List<OsdItemKind>();

            if (!string.IsNullOrWhiteSpace(value))
            {
                foreach (string part in value.Split(','))
                {
                    if (Enum.TryParse(part.Trim(), true, out OsdItemKind item) &&
                        Enum.IsDefined(typeof(OsdItemKind), item) && !result.Contains(item))
                        result.Add(item);
                }
            }

            foreach (OsdItemKind item in DefaultOrder)
            {
                if (!result.Contains(item))
                    result.Add(item);
            }

            return result;
        }

        internal static string Serialize(IEnumerable<OsdItemKind> items)
        {
            return string.Join(",", items ?? DefaultOrder);
        }

        internal static string GetDisplayName(OsdItemKind item)
        {
            switch (item)
            {
                case OsdItemKind.CpuTemperature: return "CPU temperature";
                case OsdItemKind.GpuTemperature: return "GPU temperature";
                case OsdItemKind.CpuUsage: return "CPU usage";
                case OsdItemKind.GpuUsage: return "GPU usage";
                case OsdItemKind.RamUsage: return "RAM usage";
                case OsdItemKind.VramUsage: return "VRAM usage";
                case OsdItemKind.Fps: return "FPS";
                case OsdItemKind.FpsOnePercentLow: return "1% Low";
                case OsdItemKind.AverageFps: return "Average FPS";
                case OsdItemKind.FrameTime: return "Frametime";
                case OsdItemKind.FrameTimeGraph: return "Frametime graph";
                case OsdItemKind.CurrentTime: return "Current time";
                default: return item.ToString();
            }
        }
    }
}
