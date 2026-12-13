using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using FpsLimiter.Core;
using TrayTemps;

internal static class AppAuditTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static int _checks;
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);
    private sealed class Host : MainForm { protected override void OnLoad(EventArgs e) { } }
    private static T Find<T>(Control root, string name) where T : Control => (T)root.Controls.Find(name, true).Single();
    private static void Check(bool value, string message)
    {
        if (!value) throw new Exception(message);
        Console.WriteLine("PASS " + (++_checks) + ": " + message);
    }
    private static Task Refresh(HardwareDetailsDialog dialog) =>
        (Task)typeof(HardwareDetailsDialog).GetMethod("UpdateLiveSensorsAsync", Private).Invoke(dialog, new object[] { false });
    private static void StopTimer(HardwareDetailsDialog dialog) =>
        ((Timer)typeof(HardwareDetailsDialog).GetField("_liveTimer", Private).GetValue(dialog)).Stop();

    private static void HardwareDetailsLayout(HardwareDetailsDialog dialog)
    {
        var actionPanel = Find<Panel>(dialog, "detailsActionPanel");
        var status = Find<Label>(dialog, "_detailsStatusLabel");
        var refresh = Find<Button>(dialog, "_refreshDetailsBtn");
        var bottomBar = Find<Panel>(dialog, "bottomBar");
        var actions = Find<FlowLayoutPanel>(dialog, "bottomActionsPanel");
        var includeIds = Find<CheckBox>(dialog, "includeDeviceIdsCheckBox");
        var copy = Find<Button>(dialog, "_copyBtn");
        Color darkCheckboxBack = Color.Empty;

        foreach (bool light in new[] { false, true })
        {
            dialog.SetLightTheme(light);
            foreach (Size size in new[] { new Size(640, 440), new Size(920, 650) })
            {
                dialog.Size = size;
                Application.DoEvents();
                var buttons = new[] { copy, Find<Button>(dialog, "copyAllBtn"), refresh, Find<Button>(dialog, "_closeBtn") };
                bool buttonsFit = refresh.Parent == actions && actions.Parent == bottomBar &&
                    actions.Left >= 0 && actions.Right <= bottomBar.ClientSize.Width &&
                    actions.Top >= 0 && actions.Bottom <= bottomBar.ClientSize.Height &&
                    buttons.All(button => button.Parent == actions && button.Top >= 0 &&
                    button.Bottom <= actions.ClientSize.Height && button.Left >= 0 &&
                    button.Right <= actions.ClientSize.Width);
                for (int first = 0; first < buttons.Length; first++)
                    for (int second = first + 1; second < buttons.Length; second++)
                        buttonsFit &= !buttons[first].Bounds.IntersectsWith(buttons[second].Bounds);
                Check(buttonsFit,
                    "Refresh and copy buttons fit without overlap in the bottom bar at " + size +
                    " (actions " + actions.Bounds + ", widths " + string.Join(",", buttons.Select(button => button.Width)) + ")");
                Check(includeIds.Parent == bottomBar && !includeIds.Bounds.IntersectsWith(actions.Bounds),
                    "device ID option stays clear of the bottom-bar buttons at " + size +
                    " (checkbox " + includeIds.Bounds + ", actions " + actions.Bounds + ")");
            }
            Check(!includeIds.UseVisualStyleBackColor && includeIds.BackColor == bottomBar.BackColor &&
                includeIds.ForeColor != includeIds.BackColor,
                "device ID option follows the " + (light ? "light" : "dark") + " dialog theme");
            if (!light)
                darkCheckboxBack = includeIds.BackColor;
            else
                Check(darkCheckboxBack != includeIds.BackColor,
                    "device ID option changes surface color between themes");
        }

        dialog.SetLightTheme(false);
        dialog.Size = new Size(760, 520);
        Application.DoEvents();
    }

    internal static async Task Run()
    {
        _checks = 0;
        UpdateResponses();
        HardwareReportLabelsAndIdentity();
        HardwareReportFormatting();
        using (var host = new Host())
        {
            host.Show();
            foreach (bool light in new[] { false, true })
            {
                Find<CheckBox>(host, "lightModeSwitch").Checked = light;
                foreach (int count in new[] { 0, 64 })
                {
                    var config = new FpsLimiterConfiguration();
                    for (int i = 0; i < count; i++) config.GameLimits.Add(new GameLimit { ExecutablePath = @"C:\Games\Game" + i + ".exe" });
                    using (var dialog = new FpsLimiterSettingsDialog(host, config, null))
                    {
                        dialog.Show(host);
                        foreach (Size size in new[] { new Size(650, 500), new Size(920, 650), new Size(650, 500) })
                        {
                            dialog.Size = size;
                            await Task.Delay(30);
                            var games = Find<ListView>(dialog, "games");
                            Check((GetWindowLong(games.Handle, -16) & 0x100000) == 0,
                                "profile list fits without horizontal scrolling: " + count + " profiles, " + size + ", light=" + light);
                            var path = Find<Label>(dialog, "pathHeader");
                            var cap = Find<Label>(dialog, "capHeader");
                            Check(path.Left == games.Columns[0].Width && cap.Left == games.Columns[0].Width + games.Columns[1].Width &&
                                games.Items.Count == count,
                                "profile captions remain aligned with every data column after resizing");
                        }
                        dialog.Close();
                    }
                }
            }
            await LiveSensorUpdates(host);
            host.Close();
        }
        Console.WriteLine("ALL APP AUDIT CHECKS PASSED: " + _checks);
    }

    private static void UpdateResponses()
    {
        Check(UpdateCheckHelper.TryGetLatestGitHubTag("[null,42,{}, {\"name\":42}, {\"name\":null}, {\"name\":\"v2.4.0.0\"}, {\"name\":\"v2.5.1.0\"}]",
            out Version version, out string tag) && version == new Version(2, 5, 1, 0) && tag == "v2.5.1.0",
            "malformed tag entries cannot crash update checking or hide a valid release");
        Check(!UpdateCheckHelper.TryGetLatestGitHubTag("[null,{}, {\"name\":false}, {\"name\":\"preview\"}]", out version, out tag) &&
            version == null && tag == null, "responses without a valid version return no release");
        Check(!UpdateCheckHelper.TryGetLatestGitHubTag("{\"message\":\"Service unavailable\"}", out version, out tag),
            "service-error objects are handled without treating them as release lists");
    }

    private static void HardwareReportLabelsAndIdentity()
    {
        const long gib = 1024L * 1024 * 1024;
        string configuration = HardwareReportFormatHelper.FormatRamConfiguration(new List<long> { gib, gib + gib / 2 });
        Check(configuration.Contains(" + ") && configuration.Contains(HardwareReportFormatHelper.FormatRamCapacity(gib + gib / 2)),
            "fractional memory capacities remain distinct in the module summary");
        Check(HardwareInfoQueryHelper.FormatRamSummary("32 GiB", new HashSet<uint> { 26 }, new HashSet<uint> { 3200 })
            .Contains("DDR4 · 3200 MT/s"), "uniform DDR memory shows its configured transfer rate");
        Check(HardwareInfoQueryHelper.FormatRamSummary("32 GiB", new HashSet<uint> { 26, 34 }, new HashSet<uint> { 3200, 4800 })
            .Contains("Mixed memory types · Mixed configured rates"), "mixed memory types and configured rates are explicit");
        Check(!HardwareInfoQueryHelper.FormatRamSummary("32 GiB", new HashSet<uint> { 26 }, new HashSet<uint> { 0, 3200 })
            .Contains("3200"), "a partial configured rate is not reported as system-wide");

        const string firstDisk = @"SCSI\Disk&Ven_Example&Prod_SameSSD\Instance-A";
        const string secondDisk = @"SCSI\Disk&Ven_Example&Prod_SameSSD\Instance-B";
        var firstLife = new SmartLifeInfo(firstDisk.ToUpperInvariant() + "_0", 90, 10, "fixture");
        var secondLife = new SmartLifeInfo(secondDisk, 80, 20, "fixture");
        var disks = new[] { firstDisk, secondDisk };
        var readings = new[] { firstLife, secondLife };
        Check(StorageSmartInfoHelper.FindSmartLifeInfoForDisk(firstDisk, disks, readings) == firstLife &&
            StorageSmartInfoHelper.FindSmartLifeInfoForDisk(secondDisk, disks, readings) == secondLife,
            "same-model disks receive their own exact SMART instance, with or without a WMI suffix");
        Check(StorageSmartInfoHelper.FindSmartLifeInfoForDisk(firstDisk, disks,
            new[] { new SmartLifeInfo("SameSSD", 99, 1, "fixture"), new SmartLifeInfo(firstDisk + "extra", 99, 1, "fixture") }) == null,
            "model and partial instance matches are rejected");
        Check(StorageSmartInfoHelper.FindSmartLifeInfoForDisk(firstDisk, new[] { firstDisk, firstDisk + "_0" }, readings) == null &&
            StorageSmartInfoHelper.FindSmartLifeInfoForDisk(firstDisk, disks, new[] { firstLife, firstLife }) == null,
            "SMART results shared by two disk identities or duplicated by the provider stay unmatched");
        Check(StorageReportHelper.ModelEquals(" KINGSTON SA400S37480G ", "kingston sa400s37480g") &&
            !StorageReportHelper.ModelEquals("HS-SSD-E1000 1024G", "HS-SSD-E1000") &&
            !StorageReportHelper.ModelEquals("Example-A", "Example A"),
            "storage model comparison ignores casing and padding while preserving the full model");
        Check(StorageReportHelper.IsNvmePnpId(@"SCSI\DISK&VEN_NVME&PROD_HS-SSD-E1000_102\Instance") &&
            !StorageReportHelper.IsNvmePnpId(@"SCSI\DISK&VEN_USB&PROD_NVME_BRIDGE\Instance"),
            "NVMe transport recognition uses the Windows vendor marker and excludes generic bridges");
        DateTime sampledAt = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);
        Check(!StorageLiveSensorFallbackHelper.IsActivitySampleExpired(sampledAt, sampledAt.AddSeconds(9)) &&
            StorageLiveSensorFallbackHelper.IsActivitySampleExpired(sampledAt, sampledAt.AddSeconds(10)) &&
            StorageLiveSensorFallbackHelper.IsActivitySampleExpired(DateTime.MinValue, sampledAt) &&
            StorageLiveSensorFallbackHelper.IsActivitySampleExpired(sampledAt.AddSeconds(1), sampledAt),
            "storage activity fallback expires after its bounded WMI recovery grace period or a clock rollback");
        Check(HardwareReportFormatHelper.SizeHuman(gib, useBinaryUnitLabels: true).EndsWith(" GiB"),
            "binary storage capacities carry a GiB label");
    }

    private static void HardwareReportFormatting()
    {
        int renders = 0;
        var result = new HardwareDiscoveryResult("Example", () =>
        {
            renders++;
            return "Example report";
        }, new List<string> { "Example" }, 1);
        Check(result.Summary == "Example" && result.DisplayNames.Single() == "Example" && result.Count == 1 && renders == 0,
            "component rows can read discovery summaries without rendering full reports");
        Check(result.Details == "Example report" && result.Details == "Example report" && renders == 1,
            "reopening a details report reuses the rendered snapshot");
    }

    private static async Task LiveSensorUpdates(Form host)
    {
        int calls = 0;
        bool stopping = false;
        bool fail = false;
        string sample = "CPU temperature: 55 C\r\nCPU load: 12%";
        using (var dialog = new HardwareDetailsDialog("Example CPU", "CPU", "Example specifications",
            () => { calls++; if (fail) throw new InvalidOperationException("Controlled sensor failure"); return Task.FromResult(sample); }, () => stopping))
        {
            dialog.Show(host);
            await Task.Delay(30);
            StopTimer(dialog);
            var box = Find<RichTextBox>(dialog, "_liveBox");
            Check(calls == 0 && !((Timer)typeof(HardwareDetailsDialog).GetField("_liveTimer", Private).GetValue(dialog)).Enabled,
                "the details page does not poll live sensors");
            Find<Button>(dialog, "_sensorsMenuBtn").PerformClick();
            await Task.Delay(50);
            StopTimer(dialog);
            Check(calls == 1 && box.Text.Replace("\r\n", "\n") == sample.Replace("\r\n", "\n"),
                "opening the Sensors page immediately reads the first live sample");
            Check(!((Timer)typeof(HardwareDetailsDialog).GetField("_liveTimer", Private).GetValue(dialog)).Enabled,
                "the sensor timer can be stopped after a sample for serialized testing");
            var subtitle = Find<Label>(dialog, "_subtitleLabel");
            Check(subtitle.Parent.ClientRectangle.Contains(subtitle.Bounds), "hardware subtitle fits entirely inside its title bar");
            box.Select(4, 11);
            sample = "CPU temperature: 56 C\r\nCPU load: 13%";
            await Refresh(dialog);
            Check(box.Text.Replace("\r\n", "\n") == sample.Replace("\r\n", "\n") && box.SelectionStart == 4 && box.SelectionLength == 11,
                "changed sensor readings preserve the user's text selection");
            int textChanges = 0;
            box.TextChanged += (s, e) => textChanges++;
            await Refresh(dialog);
            Check(textChanges == 0 && box.SelectionLength == 11,
                "unchanged readings avoid replacing the native text buffer or clearing its selection");
            sample = "CPU";
            await Refresh(dialog);
            Check(box.Text == sample && box.SelectionStart <= box.TextLength &&
                box.SelectionStart + box.SelectionLength <= box.TextLength,
                "shorter readings clamp the saved selection to the new text");
            fail = true;
            await Refresh(dialog);
            Check(box.Text == "Error reading sensors.", "a failed sensor query displays its unavailable state");
            fail = false;
            await Refresh(dialog);
            Check(box.Text == sample, "the same sample can recover after a query error without stale text-cache suppression");
            int detailReads = 0;
            dialog.SetDetailsTextFactory(() => { detailReads++; return Task.FromResult("Updated specifications"); });
            var includeIds = Find<CheckBox>(dialog, "includeDeviceIdsCheckBox");
            Check(!includeIds.Checked, "device identifiers are omitted from copied reports by default");
            HardwareDetailsLayout(dialog);
            dialog.SetDetailsText("Previous specifications");
            await (Task)typeof(HardwareDetailsDialog).GetMethod("RefreshDetailsAsync", BindingFlags.Instance | BindingFlags.NonPublic, null, Type.EmptyTypes, null).Invoke(dialog, null);
            Check(detailReads == 1 && Find<RichTextBox>(dialog, "_detailsBox").Text == "Updated specifications",
                "details refresh uses its attached callback and replaces the report on success");
            dialog.SetDetailsText("Late initial report");
            Check(Find<RichTextBox>(dialog, "_detailsBox").Text == "Updated specifications",
                "a late initial report cannot overwrite a completed manual refresh");
            dialog.SetDetailsTextFactory(() => Task.FromResult<string>(null));
            await (Task)typeof(HardwareDetailsDialog).GetMethod("RefreshDetailsAsync", BindingFlags.Instance | BindingFlags.NonPublic, null, Type.EmptyTypes, null).Invoke(dialog, null);
            Check(Find<RichTextBox>(dialog, "_detailsBox").Text == "Updated specifications" &&
                Find<Label>(dialog, "_detailsStatusLabel").Text.Contains("previous report"),
                "an unavailable report refresh preserves the last complete report");
            dialog.SetDetailsTextFactory(() => Task.FromException<string>(new InvalidOperationException("Controlled details failure")));
            await (Task)typeof(HardwareDetailsDialog).GetMethod("RefreshDetailsAsync", BindingFlags.Instance | BindingFlags.NonPublic, null, Type.EmptyTypes, null).Invoke(dialog, null);
            Check(Find<RichTextBox>(dialog, "_detailsBox").Text == "Updated specifications" &&
                Find<Label>(dialog, "_detailsStatusLabel").Text.Contains("previous report") &&
                Find<Button>(dialog, "_refreshDetailsBtn").Enabled,
                "a failed details refresh reports the error without discarding the last report");
            string report = "Processor ID: 1234\r\nSerial: ABC\r\nInstance: /cpu/0\r\nModel: Example\r\nPNP ID: ROOT\\Example\r\nPNP Device ID: PCI\\VEN_1234";
            string filtered = (string)typeof(HardwareDetailsDialog).GetMethod("FilterDeviceIdentifiers", Private).Invoke(dialog, new object[] { report });
            Check(!filtered.Contains("1234") && !filtered.Contains("ABC") && !filtered.Contains("/cpu/0") &&
                !filtered.Contains("ROOT\\Example") && !filtered.Contains("PCI\\VEN_1234") && filtered.Contains("Model: Example"),
                "copy filtering removes serial, processor, PNP and instance identifiers while preserving hardware details");
            includeIds.Checked = true;
            Check((string)typeof(HardwareDetailsDialog).GetMethod("FilterDeviceIdentifiers", Private).Invoke(dialog, new object[] { report }) == report,
                "the Include device IDs option preserves all diagnostic identifiers");
            int before = calls;
            dialog.WindowState = FormWindowState.Minimized;
            await Refresh(dialog);
            Check(calls == before && !((Timer)typeof(HardwareDetailsDialog).GetField("_liveTimer", Private).GetValue(dialog)).Enabled,
                "minimized hardware dialogs stop polling and perform no live sensor reads");
            dialog.WindowState = FormWindowState.Normal;
            StopTimer(dialog);
            int beforeHide = calls;
            dialog.Hide();
            await Refresh(dialog);
            Check(calls == beforeHide && !((Timer)typeof(HardwareDetailsDialog).GetField("_liveTimer", Private).GetValue(dialog)).Enabled,
                "hidden hardware dialogs stop polling and perform no live sensor reads");
            dialog.Show(host);
            await Task.Delay(50);
            StopTimer(dialog);
            Check(calls == beforeHide + 1, "visible hardware dialogs resume polling and read sensors");
            int beforeShutdown = calls;
            stopping = true;
            await Refresh(dialog);
            Check(calls == beforeShutdown, "shutdown prevents a new live query from starting");
            dialog.Close();
            await Refresh(dialog);
            Check(calls == beforeShutdown, "closed hardware dialogs perform no further reads");
        }

        var pending = new TaskCompletionSource<string>();
        using (var dialog = new HardwareDetailsDialog("Pending CPU", "CPU", "Specifications", () => pending.Task))
        {
            dialog.Show(host);
            await Task.Delay(30);
            StopTimer(dialog);
            dialog.Close();
            pending.SetResult("late sample");
            await Task.Delay(30);
            Check(dialog.IsDisposed, "a pending live query completes safely after the hardware window closes");
        }
    }
}
