using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using TrayTemps;

internal static class PerformanceHistoryTests
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    private static int _checks;
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); Console.WriteLine("PASS " + (++_checks) + ": " + message); }
    private static FieldInfo Find(object value, string name)
    {
        for (Type type = value.GetType(); type != null; type = type.BaseType) { var field = type.GetField(name, Flags); if (field != null) return field; }
        throw new MissingFieldException(name);
    }
    private static object Get(object value, string name) => Find(value, name).GetValue(value);
    private static void Set(object value, string name, object field) => Find(value, name).SetValue(value, field);
    private static object Call(object value, string name, params object[] args)
    {
        for (Type type = value.GetType(); type != null; type = type.BaseType) { var method = type.GetMethod(name, Flags); if (method != null) return method.Invoke(value, args); }
        throw new MissingMethodException(name);
    }
    private static T Control<T>(Form form, string name) where T : Control => (T)form.Controls.Find(name, true).Single();
    private sealed class Host : MainForm { protected override void OnLoad(EventArgs e) { } }

    internal static async Task Run()
    {
        _checks = 0; Statistics(); OptionalTiming(); EtwStartupDiagnostics(); Store(); Models(); GraphDpi();
        using (var host = new Host()) { host.Show(); GraphSizeSettings(host); FrameValueFormatting(host); await Ui(host); RefreshCadence(host); TelemetryPause(host); EtwAccessDeniedRetry(host); host.Close(); }
        Console.WriteLine("ALL PERFORMANCE HISTORY CHECKS PASSED: " + _checks);
    }

    private static void EtwStartupDiagnostics()
    {
        using (var monitor = new ForegroundFpsMonitor())
        {
            Call(monitor, "FailStart", "StartTraceW", (uint)5);
            Check(monitor.StartupAccessDenied && monitor.StartupErrorCode == 5 &&
                monitor.StartupFailure.Contains("StartTraceW") && monitor.StartupFailure.Contains("(5)") &&
                (IntPtr)Get(monitor, "_propertiesBuffer") == IntPtr.Zero,
                "ETW startup preserves the Windows denial and leaves no session properties allocated");
            Call(monitor, "FailStart", "OpenTraceW", (uint)87);
            Check(!monitor.StartupAccessDenied && monitor.StartupErrorCode == 87 &&
                monitor.StartupFailure.Contains("OpenTraceW"),
                "ETW diagnostics distinguish other Windows failures from permission denial");
        }
    }

    private static void EtwAccessDeniedRetry(Host host)
    {
        Set(host, "_fpsTraceAccessDenied", true);
        Call(host, "UpdateFpsMonitoring", false, 250, false, false);
        Call(host, "UpdateFpsMonitoring", true, 250, false, false);
        Check(!(bool)((System.Windows.Forms.Timer)Get(host, "_fpsTimer")).Enabled &&
            Get(host, "_fpsMonitor") == null && (bool)Get(host, "_fpsTraceAccessDenied"),
            "toggling capture cannot restart ETW polling after Windows denies access");
    }

    private static void TelemetryPause(Host host)
    {
        Set(host, "_settingsLoaded", true);
        Set(host, "_systemSuspended", true);
        try
        {
            ((System.Windows.Forms.Timer)Get(host, "_fpsTimer")).Start();
            ((System.Windows.Forms.Timer)Get(host, "_tempTimer")).Start();
            ((System.Windows.Forms.Timer)Get(host, "_osdGameTimer")).Start();
            Set(host, "_osdGameDetected", true);
            Call(host, "RefreshTelemetryAvailability");
            Check(!((System.Windows.Forms.Timer)Get(host, "_fpsTimer")).Enabled &&
                !((System.Windows.Forms.Timer)Get(host, "_tempTimer")).Enabled &&
                !((System.Windows.Forms.Timer)Get(host, "_osdGameTimer")).Enabled &&
                !(bool)Get(host, "_osdGameDetected"),
                "suspend stops the polling timers and invalidates the game-only OSD result");
            Set(host, "_systemSuspended", false);
            Set(host, "_sessionLocked", true);
            Call(host, "RefreshTelemetryAvailability");
            Check(!((System.Windows.Forms.Timer)Get(host, "_fpsTimer")).Enabled,
                "a resume while the session is locked keeps FPS capture paused");
        }
        finally
        {
            Set(host, "_sessionLocked", false);
            Set(host, "_systemSuspended", false);
            Set(host, "_settingsLoaded", false);
        }
    }

    internal static async Task Live(string executable)
    {
        _checks = 0;
        using (var host = new Host())
        using (var game = new Process { StartInfo = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true } })
        {
            bool started = false;
            host.Show();
            var config = host.NormalizeOsdConfiguration(new OsdConfiguration { ShowCpu = false, ShowGpu = false, ShowFps = true,
                ShowFpsOnePercentLow = true, ShowAverageFps = true, ShowFrameTime = true, ShowFrameTimeGraph = true, FpsRefreshIntervalSeconds = .25m });
            Set(host, "_osdConfiguration", config);
            try
            {
                started = game.Start();
                host.SetHistoryRecording(true);
                await Task.Delay(700); await Suite.SelectForeground(game);
                var monitor = (ForegroundFpsMonitor)Get(host, "_fpsMonitor");
                var stats = default(FrameStatistics);
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    monitor?.UpdateForegroundProcess();
                    await Task.Delay(2500);
                    stats = (FrameStatistics)Get(host, "_latestFrameStatistics");
                    if (monitor != null && (int)Get(monitor, "_targetProcessId") == game.Id && stats.AverageFps > 0 && stats.FrameTimeMs > 0) break;
                    await Suite.SelectForeground(game);
                }
                var store = (PerformanceHistory)Get(host, "_history");
                Console.WriteLine("LIVE monitor=" + (monitor != null) + " target=" + (monitor == null ? "none" : Get(monitor, "_targetProcessId")) +
                    " expected=" + game.Id + " fps=" + monitor?.GetLatestFps() + " average=" + stats.AverageFps + " frametime=" + stats.FrameTimeMs);
                Check(monitor != null && monitor.GetLatestFps().HasValue && stats.AverageFps > 0 && stats.FrameTimeMs > 0,
                    "live ETW capture populates average FPS and frametime with OSD and limiter disabled");
                Check(stats.Graph == null && Get(host, "_fpsLimiterService") == null,
                    "background-only recording creates neither graph snapshots nor a limiter");
                Check(store.Snapshot("FpsOnePercentLow", store.LastTime, 1).Any(point => !double.IsNaN(point.Value)),
                    "shared capture records real 1% Low alongside the new metrics");
                Call(host, "HistoryButton_Click", null, EventArgs.Empty);
                await Task.Delay(700);
                Check((int)Get(monitor, "_targetProcessId") == game.Id, "opening the history window preserves the live external target");
                ((PerformanceHistoryDialog)Get(host, "_historyDialog")).Close();
                int before = store.Snapshot("AverageFps", store.LastTime, 1).Length;
                await Task.Delay(1100);
                Check(store.Snapshot("AverageFps", store.LastTime, 1).Length > before,
                    "live average FPS recording continues after the history window closes");
                Control<CheckBox>(host, "osdEnable").Checked = true;
                Call(host, "UpdateOsd", null, null);
                await Task.Delay(700);
                var rows = (System.Collections.Generic.List<OsdMetric>)Get(host, "_lastOsdMetrics");
                Check(rows.Any(metric => metric.Key == "FrameTimeGraph" && metric.Graph?.Length == 100),
                    "live OSD sparkline uses one hundred current buckets from the existing session");
                Check(ReferenceEquals(monitor, Get(host, "_fpsMonitor")), "OSD and background history retain a single capture monitor");
                config.FpsRefreshIntervalSeconds = 2m;
                Set(host, "_osdConfiguration", config.Clone()); Call(host, "UpdateOsd", null, null);
                long numericRefresh = (long)Get(host, "_lastFpsOsdRefresh");
                int graphFrames = 0;
                float phase = rows.Single(metric => metric.Key == "FrameTimeGraph").GraphOffset;
                for (int i = 0; i < 12; i++)
                {
                    await Task.Delay(35);
                    var current = ((List<OsdMetric>)Get(host, "_lastOsdMetrics")).Single(metric => metric.Key == "FrameTimeGraph");
                    if (current.GraphOffset != phase) graphFrames++;
                    phase = current.GraphOffset;
                }
                Console.WriteLine("LIVE_GRAPH frames=" + graphFrames + " fixture_exited=" + game.HasExited +
                    " target=" + Get(monitor, "_targetProcessId") + " fps=" + monitor.GetLatestFps());
                if (game.HasExited) throw new InvalidOperationException("The controlled fixture exited before graph verification completed. Use a longer-lived D3D11 fixture.");
                Check(graphFrames >= 6 && (long)Get(host, "_lastFpsOsdRefresh") == numericRefresh,
                    "live graph scrolls smoothly between numeric refreshes: observed " + graphFrames + " frames");
                Control<CheckBox>(host, "osdEnable").Checked = false;
                Check(ReferenceEquals(monitor, Get(host, "_fpsMonitor")), "OSD OFF keeps the live history session running");
                host.SetHistoryRecording(false);
                Check(Get(host, "_fpsMonitor") == null, "stopping the final live consumer releases the capture session");
                Console.WriteLine("ALL LIVE PERFORMANCE HISTORY CHECKS PASSED: " + _checks);
            }
            finally
            {
                host.SetHistoryRecording(false);
                Control<CheckBox>(host, "osdEnable").Checked = false;
                host.Close();
                if (started && !game.HasExited) { game.Kill(); game.WaitForExit(); }
            }
        }
    }

    internal static async Task AuditUi()
    {
        _checks = 0;
        using (var host = new Host())
        {
            host.Show();
            var config = host.NormalizeOsdConfiguration(new OsdConfiguration());
            foreach (string key in OsdMetricDefinitions.Keys) OsdMetricDefinitions.SetVisible(config, key, true);
            Set(host, "_osdConfiguration", config);
            var store = (PerformanceHistory)Get(host, "_history");
            double now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
            foreach (string key in OsdMetricDefinitions.Keys)
                for (int i = 0; i < 240; i++) store.Add(key, now - 60 + i / 4d, key == "FrameTime" ? 16 : 60 + i % 20);
            foreach (bool light in new[] { false, true })
            {
                Control<CheckBox>(host, "lightModeSwitch").Checked = light;
                Call(host, "ApplyTheme");
                var theme = ThemePalette.Create(light);
                var heading = Control<Button>(host, "historyButton").Parent;
                using (var image = new Bitmap(heading.Width, heading.Height))
                { heading.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size)); image.Save(Path.Combine(Path.GetTempPath(), "TrayTemps-audit-heading-" + light + ".png")); }
                using (var history = new PerformanceHistoryDialog(host))
                {
                    history.Show(host);
                    Rectangle workingArea = Screen.FromControl(host).WorkingArea;
                    Check(Math.Abs(history.Left + history.Width / 2 - (workingArea.Left + workingArea.Width / 2)) <= 1 &&
                        Math.Abs(history.Top + history.Height / 2 - (workingArea.Top + workingArea.Height / 2)) <= 1,
                        "history window launches centered in the host screen working area (bounds=" + history.Bounds + ", area=" + workingArea + ")");
                    var titleBar = Control<Panel>(history, "titleBar");
                    var title = Control<Label>(history, "title");
                    var exit = Control<Button>(history, "exitBtn");
                    var footer = Control<Panel>(history, "footer");
                    var grip = Control<WindowResizeGripPanel>(history, "resizeGrip");
                    Check(history.FormBorderStyle == FormBorderStyle.None && history.IsHandleCreated &&
                        titleBar.Height >= 30 && titleBar.Height == exit.Height && title.Text == "Performance history" &&
                        exit.AccessibleName == "Close performance history",
                        "history standard title bar values: border=" + history.FormBorderStyle + ", handle=" + history.IsHandleCreated +
                        ", height=" + titleBar.Height + ", title=" + title.Text + ", close=" + exit.AccessibleName);
                    Check(grip.Parent == footer && grip.Cursor == Cursors.SizeNWSE &&
                        grip.Right == footer.ClientSize.Width && grip.Bottom == footer.ClientSize.Height,
                        "history resize grip geometry: parent=" + (grip.Parent == footer) + ", grip=" + grip.Bounds +
                        ", footer=" + footer.ClientSize);
                    foreach (Size size in new[] { new Size(600, 400), new Size(900, 700), new Size(1400, 900) })
                    {
                        history.Size = size; await Task.Delay(30);
                        var content = Control<Panel>(history, "content");
                        var range = Control<ComboBox>(history, "range");
                        var clear = Control<Button>(history, "clear");
                        Check(!content.HorizontalScroll.Visible,
                            "history scrolls vertically without horizontal overflow at " + size + ", light=" + light);
                        Check(range.Bounds.IntersectsWith(clear.Bounds) == false && Math.Abs(range.Top + range.Height / 2 - clear.Top - clear.Height / 2) <= 1,
                            "history header controls share a vertical center without overlap at " + size +
                            ": range=" + range.Bounds + ", clear=" + clear.Bounds + ", header=" + range.Parent.ClientSize);
                        Check(Control<Label>(history, "rangeLabel").PreferredSize.Width <= Control<Label>(history, "rangeLabel").Width,
                            "history range label fits on one line at " + size);
                        foreach (string name in new[] { "temperatureGraph", "usageGraph", "fpsGraph", "memoryGraph", "frameGraph" })
                            Check(Control<HistoryGraphControl>(history, name).Width == Control<HistoryGraphControl>(history, "temperatureGraph").Width,
                                name + " shares graph width at " + size);
                        using (var image = new Bitmap(history.Width, history.Height))
                        { history.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size)); image.Save(Path.Combine(Path.GetTempPath(), "TrayTemps-audit-history-" + size.Width + "-" + light + ".png")); }
                    }
                    var fpsGraph = Control<HistoryGraphControl>(history, "fpsGraph");
                    var before = ((HistoryTrace[])Get(fpsGraph, "_traces")).ToDictionary(trace => trace.Name, trace => trace.Color);
                    config.ShowFps = false; config.ShowRamUsage = false; Call(history, "RefreshGraphs");
                    Check(((HistoryTrace[])Get(fpsGraph, "_traces")).All(trace => before[trace.Name] == trace.Color), "history metric colors stay stable when another metric is disabled");
                    var vram = ((HistoryTrace[])Get(Control<HistoryGraphControl>(history, "memoryGraph"), "_traces")).Single();
                    Check(vram.Color == before["Average FPS"], "VRAM keeps its color when RAM is disabled");
                    Check(((HistoryTrace[])Get(fpsGraph, "_traces")).All(trace => Contrast(trace.Color, theme.SurfaceBack) >= 4.5),
                        "small graph legends have readable contrast against the current theme");
                    config.ShowFps = true; config.ShowRamUsage = true;
                    Check(Control<Button>(history, "clear").FlatAppearance.MouseOverBackColor == theme.ButtonHover,
                        "history Clear hover uses the application theme");
                    history.Size = new Size(1800, 1400);
                    Call(history, "FitToWorkingArea", new Rectangle(50, 50, 1000, 650));
                    Check(new Rectangle(50, 50, 1000, 650).Contains(history.Bounds), "saved history bounds fit a smaller working area");
                    history.Size = new Size(820, 560); Call(history, "OnResizeEnd", EventArgs.Empty);
                    Check(host.HistoryPreferences.WindowWidth == 820 && host.HistoryPreferences.WindowHeight == 560,
                        "normal history resize saves its size while the window stays open");
                    exit.PerformClick();
                    Check(!history.Visible, "history title-bar exit control closes the window");
                }
                using (var osd = new OsdSettingsDialog(host, config))
                {
                    osd.Show(host);
                    foreach (string page in new[] { "Metrics", "Appearance", "Layout", "Presets" })
                    {
                        Call(osd, "ShowPage", Enum.Parse(typeof(OsdSettingsDialog).GetNestedType("OsdSettingsPage", BindingFlags.NonPublic), page));
                        foreach (Size size in new[] { osd.MinimumSize, new Size(1000, 760) })
                        {
                            osd.Size = size; await Task.Delay(30);
                            using (var image = new Bitmap(osd.Width, osd.Height))
                            { osd.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size)); image.Save(Path.Combine(Path.GetTempPath(), "TrayTemps-audit-osd-" + page + "-" + size.Width + "-" + light + ".png")); }
                            if (page == "Presets")
                            {
                                var presetList = Control<ComboBox>(osd, "presetList");
                                var loadFile = Control<Button>(osd, "loadPresetFile");
                                var loadSelected = Control<Button>(osd, "loadEmbeddedPreset");
                                var saveFile = Control<Button>(osd, "savePresetFile");
                                Check(Control<TableLayoutPanel>(osd, "presetsLayout").BackColor == theme.SurfaceBack &&
                                    presetList.Left == loadFile.Left && presetList.Right == loadFile.Right &&
                                    loadSelected.Left == saveFile.Left && loadSelected.Right == saveFile.Right &&
                                    Control<Label>(osd, "presetsTitle").Left == loadFile.Left,
                                    "Presets uses the shared card surface and aligned label/control edges at " + size);
                                var hotkey = Control<TextBox>(osd, "hotkeyValue");
                                var exclusions = Control<TextBox>(osd, "excludedProcesses");
                                Check(hotkey.Parent == Control<TableLayoutPanel>(osd, "hotkeyCard") &&
                                    hotkey.Parent.PointToScreen(new Point(hotkey.Right, 0)).X == exclusions.Parent.PointToScreen(new Point(exclusions.Right, 0)).X,
                                    "hotkey and exclusions share the General tab right inset at " + size);
                            }
                            if (page == "Layout")
                            {
                                var layoutPage = Control<TabPage>(osd, "layoutPage");
                                layoutPage.AutoScrollPosition = new Point(0, int.MaxValue);
                                await Task.Delay(20);
                                var lastField = Control<ComboBox>(osd, "frameTimeGraphHeightValue");
                                Check(layoutPage.RectangleToScreen(layoutPage.ClientRectangle).Contains(lastField.RectangleToScreen(lastField.ClientRectangle)),
                                    "last Layout field is reachable by scrolling at " + size);
                                var graphLabel = Control<Label>(osd, "frameTimeGraphSizeLabel");
                                var graphSize = Control<TableLayoutPanel>(osd, "frameTimeGraphSizeLayout");
                                Check(lastField.BackColor == theme.InputBack && lastField.ForeColor == theme.Text &&
                                    graphLabel.ForeColor == theme.Text && graphSize.Right - lastField.Margin.Right == Control<ComboBox>(osd, "fpsRefreshIntervalValue").Right &&
                                    lastField.Parent.ClientRectangle.Contains(lastField.Bounds),
                                    "graph size follows the theme and spacing-table alignment at " + size);
                                layoutPage.AutoScrollPosition = Point.Empty;
                            }
                        }
                    }
                    var draft = (OsdConfiguration)Get(osd, "_metricDraft");
                    Call(osd, "ShowPage", Enum.Parse(typeof(OsdSettingsDialog).GetNestedType("OsdSettingsPage", BindingFlags.NonPublic), "Layout"));
                    osd.Size = osd.MinimumSize;
                    foreach (var pair in new[] { new[] { "positionLabel", "positionValue" }, new[] { "columnsLabel", "columnsValue" },
                        new[] { "fpsRefreshIntervalLabel", "fpsRefreshIntervalValue" },
                        new[] { "groupedValuesGapLabel", "groupedValuesGapPercent" },
                        new[] { "screenMarginLabel", "screenMarginValue" } })
                    {
                        var label = Control<Label>(osd, pair[0]); var input = Control<ComboBox>(osd, pair[1]);
                        Check(label.PreferredSize.Width <= label.Width, pair[0] + " fits the minimum-width layout");
                        Check(Math.Abs(label.Top + label.Height / 2 - input.Top - input.Height / 2) <= 1,
                            pair[1] + " aligns vertically with its label: " + label.Bounds + " / " + input.Bounds);
                    }
                    var gapLabel = Control<Label>(osd, "fpsLabelValueSpacingLabel");
                    var groupedGap = Control<ComboBox>(osd, "groupedValuesGapPercent");
                    var spacingTable = Control<TableLayoutPanel>(osd, "spacingLayout");
                    Check(spacingTable.GetRow(groupedGap) == 3 && spacingTable.GetColumn(groupedGap) == 1 &&
                        groupedGap.Left == Control<ComboBox>(osd, "externalSpacingValue").Left &&
                        groupedGap.Right == Control<ComboBox>(osd, "externalSpacingValue").Right &&
                        groupedGap.BackColor == theme.InputBack && groupedGap.ForeColor == theme.Text,
                        "group gap percentage occupies the last left spacing row with matching theme and alignment");
                    var gapEditor = Control<ComboBox>(osd, "fpsLabelValueSpacing");
                    var orderDown = Control<Button>(osd, "orderDown");
                    var orderList = Control<TreeView>(osd, "itemOrder");
                    var hint = Control<Label>(osd, "displayOrderLabel");
                    var hintPanel = Control<Panel>(osd, "displayOrderHintPanel");
                    Check(hint.Parent == hintPanel && hintPanel.Parent == orderDown.Parent &&
                        hintPanel.Left == orderDown.Left && hintPanel.Right == orderDown.Right &&
                        hintPanel.Top >= orderDown.Bottom && hintPanel.Bottom <= gapLabel.Top &&
                        hint.PreferredWidth <= hint.Width && hint.PreferredHeight <= hint.Height,
                        "priority hint stays aligned below the order buttons and fits its panel");
                    Check(gapLabel.Parent == Control<Control>(osd, "layoutCard") && gapEditor.Parent == gapLabel.Parent &&
                        gapEditor.Left == orderDown.Left && gapEditor.Right == orderDown.Right &&
                        Math.Abs(gapEditor.Bottom - orderList.Bottom) <= 1 && gapLabel.Bottom <= gapEditor.Top &&
                        gapLabel.Top >= hintPanel.Bottom,
                        "gap selector aligns with order buttons and the list bottom, below its priority hint");
                    foreach (string key in OsdMetricDefinitions.Keys) OsdMetricDefinitions.SetVisible(draft, key, false);
                    var order = Control<TreeView>(osd, "itemOrder");
                    order.SelectedNode = order.Nodes.Cast<TreeNode>().SelectMany(node => new[] { node }.Concat(node.Nodes.Cast<TreeNode>()))
                        .Single(node => (string)node.Tag == "FrameTime");
                    draft.ShowFrameTime = true; Call(osd, "UpdateHardwareVisibility");
                    Check(Control<ComboBox>(osd, "fpsRefreshIntervalValue").Enabled && Control<ComboBox>(osd, "fpsLabelValueSpacing").Enabled,
                        "frametime refresh and selected-row gap controls are enabled");
                    order.SelectedNode = order.Nodes.Cast<TreeNode>().SelectMany(node => new[] { node }.Concat(node.Nodes.Cast<TreeNode>()))
                        .Single(node => (string)node.Tag == "AverageFps");
                    draft.ShowFrameTime = false; draft.ShowAverageFps = true; Call(osd, "UpdateHardwareVisibility");
                    Check(Control<ComboBox>(osd, "fpsLabelValueSpacing").Enabled, "selecting average FPS enables its editable row gap");
                    var nodeToEdit = order.Nodes.Cast<TreeNode>().SelectMany(node => new[] { node }.Concat(node.Nodes.Cast<TreeNode>()))
                        .Single(node => (string)node.Tag == "CurrentTime");
                    order.SelectedNode = null;
                    Call(osd, "ItemOrder_NodeMouseClick", order, new TreeNodeMouseClickEventArgs(nodeToEdit, MouseButtons.Left, 1,
                        order.ClientSize.Width - 4, nodeToEdit.Bounds.Top + 2));
                    Check(ReferenceEquals(order.SelectedNode, nodeToEdit) && Control<ComboBox>(osd, "fpsLabelValueSpacing").DroppedDown,
                        "clicking another display-order gap cell selects and opens that row's editable value list");
                    Control<ComboBox>(osd, "fpsLabelValueSpacing").DroppedDown = false;
                    osd.Close();
                }
            }
            host.Close();
        }
        Console.WriteLine("ALL UI AUDIT CHECKS PASSED: " + _checks);
    }

    private static double Contrast(Color first, Color second)
    {
        Func<Color, double> luminance = color =>
        {
            Func<byte, double> linear = component => { double value = component / 255d; return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4); };
            return .2126 * linear(color.R) + .7152 * linear(color.G) + .0722 * linear(color.B);
        };
        double a = luminance(first), b = luminance(second);
        return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
    }

    private static void Statistics()
    {
        var window = new FrameTimeWindow(1000000);
        long time = 1; window.Reset(1, time);
        for (int i = 0; i < 120; i++) window.Add(time += 10000, 1);
        var stats = window.GetStatistics(time, 1, 500, true);
        Check(Math.Abs(stats.AverageFps.Value - 100) < .00001 && stats.FrameTimeMs == 10 && stats.PeakFrameTimeMs == 10,
            "100 ten-millisecond frames per second yield 100 average FPS and 10 ms frametime");
        Check(stats.Graph.Length == 100 && stats.Graph.Any(point => point.Mean == 10), "frametime graph uses a bounded 100-bucket ten-second view");
        window.Add(time += 60000, 1);
        stats = window.GetStatistics(time, 1, 500, true);
        Check(stats.Graph.Any(point => point.Peak == 60 && point.Mean < 60) && stats.PeakFrameTimeMs == 60,
            "bucket averages preserve a sixty-millisecond spike as a separate peak");
        double total = 120 * .01 + .06;
        Check(Math.Abs(stats.AverageFps.Value - 121 / total) < .0001, "average FPS uses interval count divided by actual elapsed frame time");
        for (int i = 0; i < 1100; i++) window.Add(time += 10000, 1);
        stats = window.GetStatistics(time, 1, 500, false);
        Check(Math.Abs(stats.AverageFps.Value - 100) < .0001 && stats.Graph == null, "old spikes expire from the rolling average and graphs allocate only when requested");
        Check(window.GetStatistics(time + 4000000, 1, 500, true).FrameTimeMs == null, "stale capture shows missing statistics rather than held values");
        Check(window.GetStatistics(time + 1500000, 1, 250, false).FrameTimeMs == 10,
            "delayed ETW batches keep a valid frametime until the existing stale-data limit");
        window.Reset(2, time);
        window.Add(time += 20000, 2);
        Check(window.GetStatistics(time, 2, 500, false).AverageFps == null && window.GetStatistics(time, 2, 500, false).FrameTimeMs == 20,
            "average FPS warms up for one second while frametime can show its first accepted interval");
        Check(window.GetStatistics(time, 1, 500, false).FrameTimeMs == null, "an old generation cannot read a new process history");
        for (int i = 0; i < 100; i++) window.Add(time += 20000, 2);
        window.GetStatistics(time, 2, 500, false);
        int gen0 = GC.CollectionCount(0); long bytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) window.GetStatistics(time, 2, 500, false);
        Check(GC.GetAllocatedBytesForCurrentThread() == bytes && GC.CollectionCount(0) == gen0, "numeric statistics reads reuse existing storage without heap allocations");
        using (var monitor = new ForegroundFpsMonitor())
        {
            monitor.SetFrameStatisticsEnabled(false, true);
            object history = Get(monitor, "_frameTimes");
            monitor.SetFrameStatisticsEnabled(true, true);
            Check(ReferenceEquals(history, Get(monitor, "_frameTimes")), "timing metrics and 1% Low share the same capture buffers");
            monitor.SetFrameStatisticsEnabled(false, false);
            Check(Get(monitor, "_frameTimes") == null, "disabling all timing consumers releases optional frame buffers");
            Set(monitor, "_running", true); monitor.UpdateTargetProcess(123456789);
            int generation = monitor.TargetGeneration;
            monitor.UpdateTargetProcess(Process.GetCurrentProcess().Id);
            Check(monitor.TargetGeneration == generation, "opening a TrayTemps window retains the last external target");
            monitor.UpdateTargetProcess(123456788);
            Check(monitor.TargetGeneration > generation, "switching to another external process resets statistics");
        }
    }

    private static void OptionalTiming()
    {
        var lowOnly = new FrameTimeWindow(1000000, false);
        long lowTime = 1; lowOnly.Reset(1, lowTime);
        for (int i = 0; i < 150; i++) lowOnly.Add(lowTime += 10000, 1);
        Check(Get(lowOnly, "_buckets") == null && lowOnly.GetValue(lowTime, 1) == 100 &&
            lowOnly.GetStatistics(lowTime, 1, 500, true).Graph == null && lowOnly.GetStatistics(lowTime, 1, 500, false).AverageFps == null,
            "1% Low alone skips timing buckets and statistics scans while preserving its result");
        lowOnly.SetTimingEnabled(true);
        Check(lowOnly.GetValue(lowTime, 1) == 100 && lowOnly.GetStatistics(lowTime, 1, 500, false).AverageFps == 100,
            "enabling timing retains existing low samples and reconstructs the rolling interval total");
        lowOnly.Add(lowTime += 20000, 1);
        Check(lowOnly.GetStatistics(lowTime, 1, 500, true).Graph.Any(point => point.Peak == 20),
            "new timing buckets start collecting when enabled");
        lowOnly.SetTimingEnabled(false);
        Check(Get(lowOnly, "_buckets") == null && lowOnly.GetValue(lowTime, 1).HasValue,
            "disabling timing releases its buckets without resetting 1% Low history");
    }

    private static void Store()
    {
        var history = new PerformanceHistory();
        for (int i = 1; i <= 10000; i++) history.Add("Fps", i * .25, i);
        var points = history.Snapshot("Fps", history.LastTime, 30);
        Check(points.Length == PerformanceHistory.Capacity && points.Last().Time - points.First().Time == 1800,
            "history remains bounded to thirty minutes at the fastest collection rate");
        Check(history.Snapshot("Fps", history.LastTime, 1).Length == 241, "display range selects existing samples without changing collection cadence");
        history.Add("Fps", 2501, null, 2);
        history.Add("Fps", 2502, 60, 3);
        points = history.Snapshot("Fps", history.LastTime, 1);
        Check(double.IsNaN(points[points.Length - 2].Value) && points.Last().Source == 3, "missing samples and application/source changes remain explicit gaps");
        history.Add("CurrentTime", 2600, 1);
        Check(history.Snapshot("CurrentTime", 2600, 30).Length == 0, "Current Time is an axis rather than a recorded numeric series");
        history.Pause("Fps", 2503); history.Pause("Fps", 2504);
        Check(history.Snapshot("Fps", 2504, 1).Count(point => point.Time > 2502) == 1 && double.IsNaN(history.Snapshot("Fps", 2504, 1).Last().Value),
            "disabling a recorded metric adds one gap without repeatedly appending missing samples");
        history.Add("FrameTime", 2505, 10, 1, double.PositiveInfinity);
        Check(history.Snapshot("FrameTime", 2505, 1).Single().Peak == 10, "invalid graph peaks fall back to the valid mean");
        history.Clear(); Check(history.LastTime == 0 && history.Snapshot("Fps", 2600, 30).Length == 0, "Clear releases history without changing recording preferences");
    }

    private static void Models()
    {
        var settings = JsonSerializer.Deserialize<AppSettings>("{\"LightMode\":true}");
        Check(!settings.History.RecordingEnabled && settings.History.Minutes == 5 && !settings.Osd.ShowAverageFps && !settings.Osd.ShowFrameTime && !settings.Osd.ShowFrameTimeGraph,
            "old settings default recording and all three new OSD metrics to off");
        Check((int)OsdItemKind.CurrentTime == 7 && (int)OsdItemKind.FpsOnePercentLow == 8 && (int)OsdItemKind.AverageFps == 9,
            "appended metrics retain existing serialized enum identifiers");
        var config = new OsdConfiguration { MetricGroups = new System.Collections.Generic.Dictionary<string, string> { ["FrameTimeGraph"] = "FPS" } };
        OsdMetricDefinitions.Migrate(config);
        Check(config.MetricStyles.Count == 12 && OsdMetricDefinitions.Group(config, "FrameTimeGraph") == "" && OsdItemOrderHelper.Parse(config.ItemOrder).Count == 12,
            "migration seeds twelve styles/order entries and keeps the graph standalone");
        var preferences = HistorySettings.Normalize(new HistorySettings { RecordingEnabled = true, Minutes = -1, WindowWidth = 1 });
        Check(preferences.RecordingEnabled && preferences.Minutes == 5 && preferences.WindowWidth == 600,
            "invalid saved ranges and bounds normalize without dropping recording preference");
        var copy = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(new AppSettings { History = new HistorySettings { RecordingEnabled = true, Minutes = 30 } }));
        Check(copy.History.RecordingEnabled && copy.History.Minutes == 30, "recording preference and display range survive settings serialization");
    }

    private static ForegroundFpsMonitor FakeMonitor() { var monitor = new ForegroundFpsMonitor(); Set(monitor, "_running", true); return monitor; }
    private static void GraphSizeSettings(Host host)
    {
        var config = JsonSerializer.Deserialize<OsdConfiguration>("{\"ShowCpu\":true}");
        Check(config.FrameTimeGraphWidth == 80 && config.FrameTimeGraphHeight == 20 &&
            OsdPresets.LoadEmbedded(0).FrameTimeGraphWidth == 80 && OsdPresets.LoadEmbedded(0).FrameTimeGraphHeight == 20 &&
            JsonSerializer.Deserialize<OsdConfiguration>("{\"FrameTimeGraphWidth\":320}").FrameTimeGraphHeight == 20,
            "missing graph dimensions use compact 80 x 20 defaults independently");
        var savedSize = host.NormalizeOsdConfiguration(JsonSerializer.Deserialize<OsdConfiguration>(
            "{\"FrameTimeGraphWidth\":160,\"FrameTimeGraphHeight\":42}"));
        Check(savedSize.FrameTimeGraphWidth == 160 && savedSize.FrameTimeGraphHeight == 42,
            "explicit saved dimensions retain the previous defaults unchanged");
        config.FrameTimeGraphWidth = 237; config.FrameTimeGraphHeight = 57;
        Check(config.Clone().FrameTimeGraphWidth == 237 &&
            OsdPresets.Parse(JsonSerializer.Serialize(config)).FrameTimeGraphWidth == 237 &&
            JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(new AppSettings { Osd = config })).Osd.FrameTimeGraphWidth == 237,
            "custom graph width survives cloning, presets and settings serialization");
        Check(config.Clone().FrameTimeGraphHeight == 57 && OsdPresets.Parse(JsonSerializer.Serialize(config)).FrameTimeGraphHeight == 57 &&
            JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(new AppSettings { Osd = config })).Osd.FrameTimeGraphHeight == 57,
            "exact custom graph height survives cloning, presets and settings serialization");
        foreach (int invalid in new[] { int.MinValue, int.MaxValue })
        {
            var invalidConfig = config.Clone(); invalidConfig.FrameTimeGraphWidth = invalid; invalidConfig.FrameTimeGraphHeight = invalid;
            var normalized = host.NormalizeOsdConfiguration(invalidConfig);
            Check(normalized.FrameTimeGraphWidth == (invalid < 20 ? 20 : 800) && normalized.FrameTimeGraphHeight == (invalid < 8 ? 8 : 400),
                "out-of-range graph dimensions are bounded during normalization");
        }
        using (var dialog = new OsdSettingsDialog(host, config))
        {
            var width = Control<ComboBox>(dialog, "frameTimeGraphWidthValue");
            var height = Control<ComboBox>(dialog, "frameTimeGraphHeightValue");
            var graphSize = Control<TableLayoutPanel>(dialog, "frameTimeGraphSizeLayout");
            var spacing = Control<TableLayoutPanel>(dialog, "spacingLayout");
            Check(width.Items[0].ToString() == "20" && width.Items[width.Items.Count - 1].ToString() == "800" &&
                height.Items[0].ToString() == "8" && height.Items[height.Items.Count - 1].ToString() == "400",
                "graph-size selectors expose consistent compact minima and unchanged maxima");
            Check(width.SelectedItem.ToString() == "237" && height.SelectedItem.ToString() == "57" &&
                spacing.GetColumn(graphSize) == 3 && spacing.GetRow(graphSize) == 3 && graphSize.GetColumn(width) == 0 && graphSize.GetColumn(height) == 2,
                "graph size loads exact imported dimensions side by side in the spacing-table cell");
            OsdConfiguration preview = null; int previewCount = 0;
            dialog.PreviewConfigurationChanged += value => { preview = value; previewCount++; };
            width.SelectedItem = width.Items.Cast<object>().Single(value => value.ToString() == "320");
            Check(preview?.FrameTimeGraphWidth == 320 && preview.FrameTimeGraphHeight == 57 && config.FrameTimeGraphWidth == 237,
                "graph width previews independently without changing the original configuration");
            height.SelectedItem = height.Items.Cast<object>().Single(value => value.ToString() == "100");
            Check(preview?.FrameTimeGraphHeight == 100 && preview.FrameTimeGraphWidth == 320 && config.FrameTimeGraphHeight == 57,
                "graph height previews independently without changing the original configuration");
            dialog.Show(host);
            Call(dialog, "ShowPage", Enum.Parse(typeof(OsdSettingsDialog).GetNestedType("OsdSettingsPage", BindingFlags.NonPublic), "Layout"));
            bool originalTheme = host.IsLightModeEnabled;
            try
            {
                foreach (bool light in new[] { false, true })
                foreach (Size size in new[] { dialog.MinimumSize, new Size(1000, 760) })
                {
                    Control<CheckBox>(host, "lightModeSwitch").Checked = light;
                    Call(dialog, "ApplyTheme"); dialog.Size = size; dialog.PerformLayout();
                    var theme = ThemePalette.Create(light);
                    var page = Control<TabPage>(dialog, "layoutPage");
                    page.ScrollControlIntoView(graphSize);
                    var label = Control<Label>(dialog, "frameTimeGraphSizeLabel");
                    Check(width.BackColor == theme.InputBack && width.ForeColor == theme.Text && height.BackColor == theme.InputBack &&
                        height.ForeColor == theme.Text && label.ForeColor == theme.Text &&
                        graphSize.Right - height.Margin.Right == Control<ComboBox>(dialog, "fpsRefreshIntervalValue").Right &&
                        width.Right < height.Left && width.Top == height.Top &&
                        label.PreferredSize.Width <= label.Width &&
                        page.RectangleToScreen(page.ClientRectangle).Contains(graphSize.RectangleToScreen(graphSize.ClientRectangle)),
                        "graph-size label and inputs fit and follow the theme at " + size + ", light=" + light +
                        ": width=" + width.Bounds + ", height=" + height.Bounds + ", size=" + graphSize.Bounds +
                        ", refresh=" + Control<ComboBox>(dialog, "fpsRefreshIntervalValue").Bounds +
                        ", page=" + page.RectangleToScreen(page.ClientRectangle) + ", graph=" + graphSize.RectangleToScreen(graphSize.ClientRectangle));
                    Check(new[] { width, height }.All(input => input.Width >= TextRenderer.MeasureText(input.Text, input.Font).Width + SystemInformation.VerticalScrollBarWidth + 4),
                        "both graph-size selectors show three-digit values and their dropdown arrows at " + size);
                    using (var image = new Bitmap(dialog.Width, dialog.Height))
                    {
                        dialog.DrawToBitmap(image, dialog.ClientRectangle);
                        image.Save(Path.Combine(Path.GetTempPath(), "TrayTemps-graph-size-" + size.Width + "-" + light + ".png"));
                    }
                }
            }
            finally { Control<CheckBox>(host, "lightModeSwitch").Checked = originalTheme; }
            int beforePreset = previewCount;
            Call(dialog, "ApplyPreset", OsdPresets.LoadEmbedded(0));
            Check(width.SelectedItem.ToString() == "80" && height.SelectedItem.ToString() == "20" &&
                preview?.FrameTimeGraphWidth == 80 && preview.FrameTimeGraphHeight == 20 && previewCount == beforePreset + 1,
                "loading a legacy built-in preset resets graph size and emits one complete preview");
            string presetPath = Path.Combine(Path.GetTempPath(), "TrayTemps-graph-width-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                OsdPresets.SaveFile(presetPath, config);
                Call(dialog, "ApplyPreset", OsdPresets.LoadFile(presetPath));
                Check(width.SelectedItem.ToString() == "237" && height.SelectedItem.ToString() == "57" &&
                    preview?.FrameTimeGraphWidth == 237 && preview.FrameTimeGraphHeight == 57,
                    "a saved custom preset restores its exact graph dimensions through the dialog");
            }
            finally { if (File.Exists(presetPath)) File.Delete(presetPath); }
            foreach (int invalid in new[] { int.MinValue, int.MaxValue })
            {
                var invalidPreset = config.Clone(); invalidPreset.FrameTimeGraphWidth = invalid; invalidPreset.FrameTimeGraphHeight = invalid;
                Call(dialog, "ApplyPreset", invalidPreset);
                Check(preview?.FrameTimeGraphWidth == (invalid < 20 ? 20 : 800) &&
                    width.SelectedItem.ToString() == preview.FrameTimeGraphWidth.ToString() &&
                    preview.FrameTimeGraphHeight == (invalid < 8 ? 8 : 400) && height.SelectedItem.ToString() == preview.FrameTimeGraphHeight.ToString(),
                    "imported out-of-range graph dimensions preview the same bounded values as the selectors");
            }
            dialog.Close();
            Check(dialog.SelectedConfiguration == null && config.FrameTimeGraphWidth == 237 && config.FrameTimeGraphHeight == 57,
                "closing without Save discards graph-size edits");
        }
        using (var dialog = new OsdSettingsDialog(host, config))
        {
            var width = Control<ComboBox>(dialog, "frameTimeGraphWidthValue");
            var height = Control<ComboBox>(dialog, "frameTimeGraphHeightValue");
            width.SelectedItem = width.Items.Cast<object>().Single(value => value.ToString() == "320");
            height.SelectedItem = height.Items.Cast<object>().Single(value => value.ToString() == "100");
            Call(dialog, "SaveBtn_Click", null, EventArgs.Empty);
            Check(dialog.SelectedConfiguration?.FrameTimeGraphWidth == 320 && dialog.SelectedConfiguration.FrameTimeGraphHeight == 100 &&
                config.FrameTimeGraphWidth == 237 && config.FrameTimeGraphHeight == 57,
                "Save commits graph size through the existing configuration path");
        }
        using (var dialog = new OsdSettingsDialog(host, config))
        {
            Control<ComboBox>(dialog, "frameTimeGraphWidthValue").SelectedIndex = 0;
            Control<ComboBox>(dialog, "frameTimeGraphHeightValue").SelectedIndex = 0;
            Call(dialog, "SaveBtn_Click", null, EventArgs.Empty);
            var saved = host.NormalizeOsdConfiguration(JsonSerializer.Deserialize<OsdConfiguration>(JsonSerializer.Serialize(dialog.SelectedConfiguration)));
            Check(saved.FrameTimeGraphWidth == 20 && saved.FrameTimeGraphHeight == 8,
                "minimum graph dimensions survive Save, serialization and normalization");
        }
    }

    private static void GraphDpi()
    {
        var helper = typeof(Control).Assembly.GetType("System.Windows.Forms.DpiHelper");
        helper.GetProperty("EnableDpiChangedMessageHandling", BindingFlags.Static | Flags).GetValue(null);
        var flag = helper.GetField("enableDpiChangedMessageHandling", BindingFlags.Static | Flags);
        object prior = flag.GetValue(null); flag.SetValue(null, true);
        IntPtr awareness = SetThreadDpiAwarenessContext(new IntPtr(-4));
        try
        {
            foreach (int dpi in new[] { 96, 120, 144, 192 })
            using (var overlay = new OsdOverlay())
            {
                IntPtr handle = overlay.Handle; Set(overlay, "deviceDpi", dpi);
                var config = OsdConfiguration.CreateAppDefault();
                var metric = new OsdMetric("", "") { Key = "FrameTimeGraph", Style = config.MetricStyles["FrameTimeGraph"], ValueWidthTemplate = "graph" };
                object previous = null;
                foreach (int width in new[] { 80, 320, 20, 800, int.MinValue, int.MaxValue })
                {
                    config.FrameTimeGraphWidth = width;
                    overlay.UpdateDisplay(config, new[] { metric }, new Rectangle(0, 0, 3840, 2160));
                    var layout = ((IList)Get(overlay, "_metricLayouts"))[0];
                    var parts = (IList)Get(layout, "Parts");
                    int expected = (int)Math.Round(Math.Max(20, Math.Min(800, width)) * dpi / 96f);
                    Check((int)Get(parts[parts.Count - 1], "Width") == expected && !ReferenceEquals(previous, layout),
                        "graph-width edits rebuild bounded, DPI-scaled geometry at " + dpi + " DPI, width " + width);
                    overlay.UpdateDisplay(config, new[] { metric }, new Rectangle(0, 0, 3840, 2160));
                    Check(ReferenceEquals(layout, ((IList)Get(overlay, "_metricLayouts"))[0]),
                        "unchanged graph width reuses geometry");
                    previous = layout;
                }
                config.FrameTimeGraphWidth = 160;
                metric.Style = metric.Style.Clone(); metric.Style.ValueColor = Color.Magenta.ToArgb();
                metric.Graph = Enumerable.Range(0, 100).Select(i => new FrameGraphPoint(10, i == 50 ? 60 : 12)).ToArray();
                foreach (int height in new[] { 20, 84, 8, 400, 57, int.MinValue, int.MaxValue })
                {
                    config.FrameTimeGraphHeight = height;
                    overlay.UpdateDisplay(config, new[] { metric }, new Rectangle(0, 0, 3840, 2160));
                    var layout = ((IList)Get(overlay, "_metricLayouts"))[0];
                    var parts = (IList)Get(layout, "Parts");
                    int expected = (int)Math.Round(Math.Max(8, Math.Min(400, height)) * dpi / 96f);
                    Check((int)Get(layout, "Height") == expected && (int)Get(parts[parts.Count - 1], "Width") == 160 * dpi / 96 &&
                        !ReferenceEquals(previous, layout),
                        "height edits rebuild independently with bounded DPI-scaled geometry at " + dpi + " DPI, height " + height);
                    int firstLine = int.MaxValue, lastLine = -1;
                    using (var bitmap = new Bitmap(overlay.Width, overlay.Height))
                    {
                        overlay.DrawToBitmap(bitmap, overlay.ClientRectangle);
                        bitmap.Save(Path.Combine(Path.GetTempPath(), "TrayTemps-graph-height-" + dpi + "-" + height + ".png"));
                        for (int y = 0; y < bitmap.Height; y++)
                        for (int x = 0; x < bitmap.Width; x++)
                        {
                            Color pixel = bitmap.GetPixel(x, y);
                            if (pixel.R <= pixel.G + 40 || pixel.B <= pixel.G + 40) continue;
                            firstLine = Math.Min(firstLine, y); lastLine = Math.Max(lastLine, y); break;
                        }
                    }
                    int top = (int)Get(layout, "Y");
                    Check(firstLine >= top && lastLine < top + expected && lastLine - firstLine >= expected * .6,
                        "rendered frametime line uses the selected height without spilling out of its row at " + dpi + " DPI, height " + height +
                        ": colored bounds=" + firstLine + ".." + lastLine + ", row=" + top + ".." + (top + expected));
                    overlay.UpdateDisplay(config, new[] { metric }, new Rectangle(0, 0, 3840, 2160));
                    Check(ReferenceEquals(layout, ((IList)Get(overlay, "_metricLayouts"))[0]), "unchanged graph height reuses geometry");
                    previous = layout;
                }
                metric = new OsdMetric("Frametime", "") { Key = "FrameTimeGraph", Style = metric.Style, ValueWidthTemplate = "graph",
                    Graph = Enumerable.Range(0, 100).Select(i => new FrameGraphPoint(10, i == 50 ? 60 : 12)).ToArray() };
                var numeric = new OsdMetric("CPU", "60") { Key = "CpuTemperature", Style = config.MetricStyles["CpuTemperature"], ValueWidthTemplate = "###" };
                foreach (int width in new[] { 20, 800 })
                foreach (int height in new[] { 8, 400 })
                foreach (int columns in new[] { 1, 2 })
                foreach (int rowGap in new[] { 0, 5 })
                {
                    config.FrameTimeGraphWidth = width; config.FrameTimeGraphHeight = height; config.Columns = columns; config.RowsSpacing = rowGap;
                    var area = new Rectangle(200, 100, 240, 180);
                    overlay.UpdateDisplay(config, new[] { metric, numeric }, area);
                    Check(overlay.Width <= area.Width && overlay.Height <= area.Height,
                        "graph and caption fit a narrow working area at " + dpi + " DPI, size " + width + " x " + height + ", columns=" + columns + ", gap=" + rowGap);
                    using (var bitmap = new Bitmap(overlay.Width, overlay.Height))
                        overlay.DrawToBitmap(bitmap, overlay.ClientRectangle);
                }
            }
            foreach (int dpi in new[] { 96, 120, 144, 192 })
            foreach (float fontSize in new[] { 8.25f, 12f })
            using (var graph = new HistoryGraphControl())
            using (var font = new Font("Segoe UI", fontSize * dpi / 96))
            using (var bitmap = new Bitmap(600 * dpi / 96, 155 * dpi / 96))
            {
                graph.Size = bitmap.Size; graph.Font = font;
                graph.BackColor = Color.FromArgb(24, 24, 24); graph.ForeColor = Color.White;
                IntPtr handle = graph.Handle;
                Set(graph, "deviceDpi", dpi);
                graph.SetData("Frametime", "ms", 0, 60, new[] { new HistoryTrace { Name = "Frametime", Color = Color.Gold,
                    Points = Enumerable.Range(0, 241).Select(i => new HistoryPoint { Time = i / 4d, Value = 10, Peak = i == 120 ? 60 : 12 }).ToArray() } });
                graph.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                bitmap.Save(Path.Combine(Path.GetTempPath(), "TrayTemps-history-dpi-" + dpi + "-font-" + fontSize + ".png"));
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    int textHeight = (int)Call(graph, "GetTextHeight", graphics);
                    var plot = (Rectangle)Call(graph, "GetPlotBounds", textHeight);
                    Check(graph.DeviceDpi == dpi && plot.Top >= 2 * textHeight + 5 * dpi / 96 && plot.Bottom + textHeight <= graph.Height,
                        "history title, legend, plot and axis do not overlap at " + dpi + " DPI and " + fontSize + " pt");
                }
            }
        }
        finally { flag.SetValue(null, prior); SetThreadDpiAwarenessContext(awareness); }
    }
    private static void FrameValueFormatting(Host host)
    {
        var config = host.NormalizeOsdConfiguration(new OsdConfiguration());
        foreach (string key in new[] { "Fps", "AverageFps", "FpsOnePercentLow", "FrameTime" })
        {
            string suffix = key == "FrameTime" ? ".## ms" : "";
            string placeholder = key == "FrameTime" ? "---.-- ms" : "---";
            var metric = (OsdMetric)Call(host, "CreateFrameValueMetric", config, key, null);
            Check(metric.Value == placeholder && metric.ValueWidthTemplate == "###" + suffix,
                key + " uses an honest three-digit missing-value placeholder");
            bool expanded = false;
            foreach (int value in new[] { 0, 9, 99, 999, 1000, 999, 6007, 9999, 9 })
            {
                expanded |= value == 1000;
                string text = value.ToString(System.Globalization.CultureInfo.InvariantCulture) + (key == "FrameTime" ? ".99 ms" : "");
                metric = (OsdMetric)Call(host, "CreateFrameValueMetric", config, key, text);
                Check(metric.Value == text && metric.ValueWidthTemplate == (expanded ? "####" : "###") + suffix,
                    key + " preserves the actual reading and expands only as needed: " + text);
            }
            metric = (OsdMetric)Call(host, "CreateFrameValueMetric", config, key, null);
            Check(metric.Value == placeholder && metric.ValueWidthTemplate == "###" + suffix,
                key + " returns to three digits when readings become unavailable");
        }
        Set(host, "_latestFrameStatistics", new FrameStatistics { AverageFps = 999.6, FrameTimeMs = 999.999, Source = 1 });
        Check(((OsdMetric)Call(host, "CreateFrameMetric", config, "AverageFps")).ValueWidthTemplate == "####" &&
            ((OsdMetric)Call(host, "CreateFrameMetric", config, "FrameTime")).ValueWidthTemplate == "####.## ms",
            "rounded four-digit average FPS and frametime expand before rendering");
        var monitor = FakeMonitor(); Set(host, "_fpsMonitor", monitor);
        Set(monitor, "_lastPresentTimestamp", Stopwatch.GetTimestamp()); Set(monitor, "_latestFps", 6007);
        Check(((OsdMetric)Call(host, "CreateFpsMetric", config, false)).ValueWidthTemplate == "####" &&
            ((OsdMetric)Call(host, "CreateFpsMetric", config, true)).Value == "---",
            "production FPS and missing 1% Low use the common adaptive value path independently");
        Call(host, "BeginFrameOsdRefresh", config, Stopwatch.GetTimestamp());
        Check(((Dictionary<string, int>)Get(host, "_frameValueDigits")).Count == 0,
            "a changed capture source clears previously expanded slots");
        Call(host, "CreateFrameValueMetric", config, "Fps", "6007");
        Set(monitor, "_targetGeneration", monitor.TargetGeneration + 1);
        Call(host, "BeginFrameOsdRefresh", config, Stopwatch.GetTimestamp());
        Check(((OsdMetric)Call(host, "CreateFrameValueMetric", config, "Fps", "60")).ValueWidthTemplate == "###",
            "a new foreground target starts with a compact slot");
        Call(host, "StopFpsMonitoring");
        Check(((Dictionary<string, int>)Get(host, "_frameValueDigits")).Count == 0,
            "stopping capture releases runtime width state");
    }

    private static void RefreshCadence(Host host)
    {
        var config = host.NormalizeOsdConfiguration(new OsdConfiguration { ShowCpu = false, ShowGpu = false,
            ShowFps = true, FpsRefreshIntervalSeconds = 10m });
        Set(host, "_osdConfiguration", config);
        var monitor = FakeMonitor(); Set(host, "_fpsMonitor", monitor);
        monitor.UpdateForegroundProcess();
        Set(monitor, "_lastPresentTimestamp", Stopwatch.GetTimestamp()); Set(monitor, "_latestFps", 111);
        host.SetHistoryRecording(true); Control<CheckBox>(host, "osdEnable").Checked = true;
        Call(host, "UpdateOsd", (float?)60, (float?)70);
        Set(monitor, "_latestFps", 222); Set(monitor, "_lastPresentTimestamp", Stopwatch.GetTimestamp());
        Call(host, "UpdateOsd", (float?)61, (float?)71);
        Check(((List<OsdMetric>)Get(host, "_lastOsdMetrics")).Single().Value == "111",
            "a hardware update cannot bypass a ten-second displayed FPS interval");
        Call(host, "RecordFrameHistory", config);
        var history = (PerformanceHistory)Get(host, "_history");
        Check(history.Snapshot("Fps", history.LastTime, 1).Last().Value == 222,
            "history records current FPS independently of the cached display interval");
        Set(host, "_lastFpsOsdRefresh", 0L); Call(host, "UpdateOsd", (float?)62, (float?)72);
        Check(((List<OsdMetric>)Get(host, "_lastOsdMetrics")).Single().Value == "222",
            "the next requested refresh shows the current FPS");
        Set(monitor, "_targetGeneration", monitor.TargetGeneration + 1);
        Set(monitor, "_latestFps", -1); Set(monitor, "_lastPresentTimestamp", 0L);
        Call(host, "UpdateOsd", (float?)63, (float?)73);
        Check(((List<OsdMetric>)Get(host, "_lastOsdMetrics")).Single().Value == "---",
            "a target change clears cached frame values immediately without waiting for the display interval");
        host.SetHistoryRecording(false); Control<CheckBox>(host, "osdEnable").Checked = false;
    }

    private static async Task Ui(Host host)
    {
        var button = Control<Button>(host, "historyButton");
        var iconSize = TextRenderer.MeasureText(button.Text, button.Font, Size.Empty, TextFormatFlags.SingleLine);
        Check(iconSize.Width <= button.ClientSize.Width && iconSize.Height <= button.ClientSize.Height &&
            button.Text.Length > 0 && button.Parent == Control<Label>(host, "tempTitle").Parent,
            "history Unicode icon fits the button beside the temperature heading: " + iconSize + " in " + button.ClientSize);
        var config = host.NormalizeOsdConfiguration(new OsdConfiguration { ShowCpu = false, ShowGpu = false, ShowFps = true, ShowAverageFps = true, ShowFrameTime = true, ShowFrameTimeGraph = true });
        Set(host, "_osdConfiguration", config);
        var legacyGaps = host.NormalizeOsdConfiguration(new OsdConfiguration { FpsLabelValueSpacing = 27 });
        Check(new[] { "Fps", "FpsOnePercentLow", "AverageFps" }.All(key => legacyGaps.MetricLabelValueGaps[key] == 27),
            "legacy FPS spacing migrates into the same per-metric gaps as other metrics");
        legacyGaps.LabelOverrides = OsdMetricDefinitions.CreateOverrides(legacyGaps);
        legacyGaps.MetricGroups["Fps"] = legacyGaps.MetricGroups["FpsOnePercentLow"] = legacyGaps.MetricGroups["AverageFps"] = "Frames";
        legacyGaps.LabelOverrides["Fps"] = "FPS"; legacyGaps.LabelOverrides["FpsOnePercentLow"] = "Low"; legacyGaps.LabelOverrides["AverageFps"] = "Avg";
        legacyGaps.MetricLabelValueGaps["Fps"] = 7; legacyGaps.MetricLabelValueGaps["FpsOnePercentLow"] = 13; legacyGaps.MetricLabelValueGaps["AverageFps"] = 21;
        using (var overlay = new OsdOverlay())
        {
            var frameMetrics = new[] { (OsdMetric)Call(host, "CreateFpsMetric", legacyGaps, false),
                (OsdMetric)Call(host, "CreateFpsMetric", legacyGaps, true), (OsdMetric)Call(host, "CreateFrameMetric", legacyGaps, "AverageFps") };
            overlay.UpdateDisplay(legacyGaps, OsdMetricDefinitions.Compose(legacyGaps, frameMetrics), new Rectangle(0, 0, 1920, 1080));
            var parts = ((IList)Get(((IList)Get(overlay, "_metricLayouts"))[0], "Parts")).Cast<object>().ToArray();
            for (int i = 0; i < frameMetrics.Length; i++)
            {
                var value = parts.Single(part => (int)Get(part, "Member") == i);
                var label = parts.Single(part => (int)Get(part, "Owner") == i && (bool)Get(part, "Label") && !(bool)Get(part, "IsGroupCaption"));
                Check((int)Get(value, "X") - (int)Get(label, "X") - (int)Get(label, "Width") ==
                    (int)Math.Round(legacyGaps.MetricLabelValueGaps[frameMetrics[i].Key] * overlay.DeviceDpi / 96f),
                    "production " + frameMetrics[i].Key + " uses its common per-metric gap instead of the legacy FPS override");
            }
        }
        var monitor = FakeMonitor(); Set(host, "_fpsMonitor", monitor);
        host.SetHistoryRecording(true);
        Check(ReferenceEquals(monitor, Get(host, "_fpsMonitor")) && !Control<CheckBox>(host, "osdEnable").Checked,
            "recording uses shared capture without enabling OSD");
        Call(host, "HistoryButton_Click", null, EventArgs.Empty);
        var dialog = (PerformanceHistoryDialog)Get(host, "_historyDialog"); await Task.Delay(20);
        Check(Control<CheckBox>(dialog, "recording").Checked && Control<ComboBox>(dialog, "range").Items.Count == 4,
            "history dialog reflects recording and offers four display ranges");
        host.SetHistoryRange(30); Call(dialog, "RefreshGraphs");
        Check(Control<ComboBox>(dialog, "range").SelectedIndex == 3, "an open history window reflects externally updated range settings");
        Set(host, "_isInternalCheckChange", true);
        Call(host, "SetDefaultControlValues");
        Set(host, "_isInternalCheckChange", false);
        Call(dialog, "RefreshGraphs");
        Check(Control<ComboBox>(dialog, "range").SelectedIndex == 1 && !Control<CheckBox>(dialog, "recording").Checked &&
            host.HistoryPreferences.Minutes == 5 && !host.HistoryPreferences.RecordingEnabled,
            "reset synchronizes the open history range and recording controls without writing them back");
        Set(host, "_osdConfiguration", config); Set(host, "_fpsMonitor", monitor); host.SetHistoryRecording(true);
        Call(host, "HistoryButton_Click", null, EventArgs.Empty);
        Check(ReferenceEquals(dialog, Get(host, "_historyDialog")), "reopening uses the same history window");
        dialog.WindowState = FormWindowState.Minimized;
        Call(host, "HistoryButton_Click", null, EventArgs.Empty);
        Check(dialog.WindowState == FormWindowState.Normal, "the history icon restores an existing minimized history window");
        foreach (bool light in new[] { false, true })
        {
            Control<CheckBox>(host, "lightModeSwitch").Checked = light;
            var history = (PerformanceHistory)Get(host, "_history");
            history.Clear();
            double now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
            for (int i = 0; i < 30; i++)
            {
                history.Add("CpuTemperature", now - 30 + i, 45 + i % 5);
                history.Add("GpuTemperature", now - 30 + i, 55 + i % 8);
                history.Add("CpuUsage", now - 30 + i, 30 + i);
                history.Add("GpuUsage", now - 30 + i, 90);
                history.Add("Fps", now - 30 + i, 144);
                history.Add("FrameTime", now - 30 + i, 6.94, 0, i == 20 ? 60 : 8);
            }
            Call(dialog, "RefreshGraphs");
            using (var image = new Bitmap(dialog.Width, dialog.Height))
            { dialog.DrawToBitmap(image, dialog.ClientRectangle); image.Save(Path.Combine(Path.GetTempPath(), "TrayTemps-performance-history-" + light + ".png")); }
            Check(Control<HistoryGraphControl>(dialog, "temperatureGraph").BackColor == ThemePalette.Create(light).SurfaceBack,
                "history graph follows " + (light ? "light" : "dark") + " theme");
        }
        dialog.Size = new Size(600, 400);
        Check(Control<ComboBox>(dialog, "range").Right <= Control<ComboBox>(dialog, "range").Parent.ClientSize.Width,
            "history controls remain within the minimum-size resizable window");
        dialog.Close();
        Check(host.HistoryPreferences.RecordingEnabled && ReferenceEquals(monitor, Get(host, "_fpsMonitor")),
            "closing history leaves recording enabled and keeps the shared FPS monitor");
        Call(host, "RecordHardwareHistory", (float?)60, (float?)70);
        var store = (PerformanceHistory)Get(host, "_history");
        Check(store.Snapshot("CpuTemperature", store.LastTime, 1).Last().Value == 60,
            "hardware collection continues with the history window closed");
        store.Clear();
        double frameTime = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        store.Add("Fps", frameTime - .5, 120);
        store.Add("FrameTime", frameTime - .5, 10);
        config.ShowFps = false; config.ShowFrameTime = false;
        Call(host, "SynchronizeFrameCapture");
        Check(double.IsNaN(store.Snapshot("Fps", store.LastTime, 1).Last().Value) && store.Snapshot("FrameTime", store.LastTime, 1).Last().Value == 10,
            "disabling FPS breaks its line while an enabled frametime graph retains its numeric series");
        config.ShowFrameTimeGraph = false; Call(host, "SynchronizeFrameCapture");
        Check(double.IsNaN(store.Snapshot("FrameTime", store.LastTime, 1).Last().Value), "disabling both frametime consumers breaks their history line");
        config.ShowFps = true; config.ShowFrameTime = true; config.ShowFrameTimeGraph = true;
        Control<CheckBox>(host, "osdEnable").Checked = true;
        config.FpsRefreshIntervalSeconds = 2m;
        monitor.UpdateForegroundProcess();
        Call(host, "UpdateOsd", (float?)60, (float?)70);
        Set(host, "_lastFpsOsdRefresh", Stopwatch.GetTimestamp());
        long refresh = (long)Get(host, "_lastFpsOsdRefresh");
        Call(host, "FpsTimer_Tick", null, EventArgs.Empty);
        Check((long)Get(host, "_lastFpsOsdRefresh") == refresh && ((Timer)Get(host, "_fpsTimer")).Interval == MainForm.FrameGraphRefreshIntervalMilliseconds,
            "smooth graph presentation preserves the selected numeric OSD refresh rate");
        var displayed = ((List<OsdMetric>)Get(host, "_lastOsdMetrics")).Single(metric => metric.Key == "FrameTimeGraph");
        Call(host, "UpdateOsd", (float?)62, (float?)72);
        Check(ReferenceEquals(displayed, ((List<OsdMetric>)Get(host, "_lastOsdMetrics")).Single(metric => metric.Key == "FrameTimeGraph")) &&
            (long)Get(host, "_lastFpsOsdRefresh") == refresh,
            "hardware refresh reuses displayed frame values and graph until their interval elapses");
        Set(host, "_lastFpsOsdRefresh", refresh - Stopwatch.Frequency * 3);
        Call(host, "UpdateOsd", (float?)63, (float?)73);
        Check(!ReferenceEquals(displayed, ((List<OsdMetric>)Get(host, "_lastOsdMetrics")).Single(metric => metric.Key == "FrameTimeGraph")),
            "hardware refresh updates frame metrics when the configured interval is due");
        var preview = config.Clone(); preview.MetricStyles["FrameTimeGraph"].ValueColor = Color.Red.ToArgb();
        Call(host, "PreviewOsdConfiguration", preview);
        Check(((List<OsdMetric>)Get(host, "_lastOsdMetrics")).Single(metric => metric.Key == "FrameTimeGraph").Style.ValueColor == Color.Red.ToArgb(),
            "frame metric appearance previews update immediately despite a pending refresh interval");
        Set(host, "_osdPreviewConfiguration", null); Call(host, "UpdateOsd", (float?)63, (float?)73);
        host.SetHistoryRecording(false);
        Check(ReferenceEquals(monitor, Get(host, "_fpsMonitor")), "stopping history preserves capture required by enabled OSD");
        int count = store.Snapshot("CpuTemperature", store.LastTime, 30).Length;
        Call(host, "RecordHardwareHistory", (float?)61, (float?)71);
        Check(store.Snapshot("CpuTemperature", store.LastTime, 30).Length == count, "unchecked recording adds no new history samples");
        host.SetHistoryRecording(true);
        Control<CheckBox>(host, "osdEnable").Checked = false;
        Check(ReferenceEquals(monitor, Get(host, "_fpsMonitor")), "turning OSD off preserves capture required by background recording");
        host.SetHistoryRecording(false);
        Check(Get(host, "_fpsMonitor") == null, "capture stops when neither history nor OSD needs it");

        using (var osd = new OsdSettingsDialog(host, config))
        {
            osd.Show(host); var list = Control<ListView>(osd, "metricsList");
            Check(list.Items.Count == 12 && list.Items.Cast<ListViewItem>().Any(item => (string)item.Tag == "FrameTimeGraph"), "OSD list includes all three new selectable metrics");
            var graphRow = list.Items.Cast<ListViewItem>().Single(item => (string)item.Tag == "FrameTimeGraph");
            graphRow.Selected = true; Call(osd, "BeginMetricCellEdit", 2);
            Check(!Control<TextBox>(osd, "metricLabelEditor").Visible, "graph Group editing is unavailable without adding extra UI");
            osd.Close();
        }
        using (var overlay = new OsdOverlay())
        {
            var graph = new OsdMetric("Frametime:", "") { Key = "FrameTimeGraph", Style = config.MetricStyles["FrameTimeGraph"], ValueWidthTemplate = "graph",
                Graph = Enumerable.Range(0, 100).Select(i => new FrameGraphPoint(6.94, i == 50 ? 60 : 8)).ToArray() };
            overlay.UpdateDisplay(config, new[] { graph }, new Rectangle(0, 0, 1920, 1080));
            var layouts = (IList)Get(overlay, "_metricLayouts"); object layout = layouts[0];
            graph = new OsdMetric("Frametime:", "") { Key = graph.Key, Style = graph.Style, ValueWidthTemplate = graph.ValueWidthTemplate,
                Graph = Enumerable.Range(0, 100).Select(i => new FrameGraphPoint(10, 12)).ToArray() };
            overlay.UpdateDisplay(config, new[] { graph }, new Rectangle(0, 0, 1920, 1080));
            Check(ReferenceEquals(layout, ((IList)Get(overlay, "_metricLayouts"))[0]) && overlay.Height >= 42,
                "sparkline data refreshes without rebuilding OSD geometry and reserves its graph height");
            using (var image = new Bitmap(overlay.Width, overlay.Height)) { overlay.DrawToBitmap(image, overlay.ClientRectangle); image.Save(Path.Combine(Path.GetTempPath(), "TrayTemps-frametime-osd.png")); }
            var graphParts = (IList)Get(((IList)Get(overlay, "_metricLayouts"))[0], "Parts");
            int graphWidth = (int)Get(graphParts[graphParts.Count - 1], "Width");
            graph.Style = graph.Style.Clone(); graph.Style.FontSize = 32;
            overlay.UpdateDisplay(config, new[] { graph }, new Rectangle(0, 0, 1920, 1080));
            graphParts = (IList)Get(((IList)Get(overlay, "_metricLayouts"))[0], "Parts");
            Check((int)Get(graphParts[graphParts.Count - 1], "Width") == graphWidth,
                "frametime font size preserves the graph width while reserving space for its caption");
            graph.Style.LabelColor = Color.Lime.ToArgb(); graph.Style.ValueColor = Color.Magenta.ToArgb();
            foreach (float fontSize in new[] { 10f, 32f, 48f })
            foreach (int graphHeight in new[] { 20, 42, 400 })
            {
                config.FrameTimeGraphHeight = graphHeight;
                var captionStyle = graph.Style.Clone(); captionStyle.FontSize = fontSize;
                var captionGraph = new OsdMetric("Frametime gj", "N/A") { Key = "FrameTimeGraph", Style = captionStyle,
                    ValueWidthTemplate = "graph", Graph = null };
                overlay.UpdateDisplay(config, new[] { captionGraph }, new Rectangle(0, 0, 1920, 1080));
                using (var image = new Bitmap(overlay.Width, overlay.Height))
                {
                    overlay.DrawToBitmap(image, overlay.ClientRectangle);
                    Check(Enumerable.Range(0, image.Width).Any(x => Enumerable.Range(0, image.Height).Any(y => image.GetPixel(x, y).ToArgb() == Color.Lime.ToArgb())),
                        "nonempty graph caption stays visible without samples at font size " + fontSize + ", graph height " + graphHeight);
                    Check(!Enumerable.Range(0, image.Width).Any(x => Enumerable.Range(0, image.Height).Any(y => image.GetPixel(x, y).ToArgb() == Color.Magenta.ToArgb())),
                        "null graph samples never draw N/A or a value-colored line");
                }
            }
            config.FrameTimeGraphHeight = OsdConfiguration.DefaultFrameTimeGraphHeight;
            graph = new OsdMetric("", "N/A") { Key = "FrameTimeGraph", Style = graph.Style, ValueWidthTemplate = "graph",
                Graph = Enumerable.Repeat(new FrameGraphPoint(double.NaN, double.NaN), 100).ToArray() };
            overlay.UpdateDisplay(config, new[] { graph }, new Rectangle(0, 0, 1920, 1080));
            using (var image = new Bitmap(overlay.Width, overlay.Height))
            {
                overlay.DrawToBitmap(image, overlay.ClientRectangle);
                Check(!Enumerable.Range(0, image.Width).Any(x => Enumerable.Range(0, image.Height).Any(y =>
                    image.GetPixel(x, y).ToArgb() == Color.Magenta.ToArgb() || image.GetPixel(x, y).ToArgb() == Color.Lime.ToArgb())),
                    "empty frametime graph draws no caption, N/A placeholder or value-colored line");
            }
            graph = new OsdMetric("", "") { Key = "FrameTimeGraph", Style = graph.Style, ValueWidthTemplate = "graph",
                Graph = Enumerable.Range(0, 100).Select(i => new FrameGraphPoint(6.94, 8)).ToArray() };
            overlay.UpdateDisplay(config, new[] { graph }, new Rectangle(0, 0, 1920, 1080));
            using (var image = new Bitmap(overlay.Width, overlay.Height))
            {
                overlay.DrawToBitmap(image, overlay.ClientRectangle);
                Check(Enumerable.Range(0, image.Width).Any(x => Enumerable.Range(0, image.Height).Any(y => {
                    Color pixel = image.GetPixel(x, y);
                    return pixel.R > pixel.G + 40 && pixel.B > pixel.G + 40 && Math.Abs(pixel.R - pixel.B) <= 5;
                })),
                    "frametime graph line uses the Appearance value color while its caption is blank");
            }
        }
    }
}
