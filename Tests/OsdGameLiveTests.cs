using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using TrayTemps;

internal static class OsdGameLiveTests
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly Color Marker = Color.FromArgb(247, 0, 181);
    private static readonly string[] EngineModules = { "UnityPlayer.dll", "GameAssembly.dll", "CrySystem.dll" };

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);

    private sealed class Host : MainForm
    {
        protected override void OnLoad(EventArgs e) { }
    }

    internal static int Run(int pid, string runtime, bool requirePixels)
    {
        using (var context = new WindowsFormsSynchronizationContext())
        {
            var previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(context);
            try
            {
                Task task = RunAsync(pid, runtime, requirePixels);
                while (!task.IsCompleted)
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
                task.GetAwaiter().GetResult();
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
            finally { SynchronizationContext.SetSynchronizationContext(previous); }
        }
    }

    private static async Task RunAsync(int pid, string runtime, bool requirePixels)
    {
        using (var target = Process.GetProcessById(pid))
        using (var host = new Host())
        {
            var config = host.NormalizeOsdConfiguration(new OsdConfiguration
            {
                ShowOnlyInGames = true, ShowCpu = false, ShowGpu = false, ShowCurrentTime = true,
                Position = OsdPosition.TopCenter, BackgroundColor = Marker.ToArgb(),
                BackgroundOpacityPercent = 100, OpacityPercent = 100
            });
            typeof(MainForm).GetField("_osdConfiguration", Instance).SetValue(host, config);
            ((CheckBox)Field(host, "osdEnable")).Checked = true;
            try
            {
                Console.WriteLine("Bring the renderer to the foreground.");
                await WaitFor(target, () => RendererInForeground(pid), "Renderer receives foreground focus", 30000);
                string[] modules = LogForeground(target, config.ExcludedProcesses);
                if (runtime != null &&
                    (modules == null || !modules.Contains(runtime, StringComparer.OrdinalIgnoreCase) ||
                    modules.Any(name => EngineModules.Contains(name, StringComparer.OrdinalIgnoreCase) ||
                        name.StartsWith("Unreal", StringComparison.OrdinalIgnoreCase))))
                    throw new InvalidOperationException("The graphics-only fixture must load the requested runtime without a recognized engine.");
                if (runtime != null)
                {
                    if (!FpsLimiterGameDetection.Evaluate(null, true, modules.Where(name =>
                        name.Equals(runtime, StringComparison.OrdinalIgnoreCase)), allowGraphicsOnly: true).Eligible)
                        throw new InvalidOperationException("The detected runtime does not qualify on its own.");
                    Console.WriteLine("PASS: live renderer modules include {0}, which qualifies on its own", runtime);
                }

                Update(host);
                await Visible(target, host, requirePixels, "Automatic OSD");

                config.ExcludedProcesses = target.ProcessName.ToUpperInvariant() + ".EXE";
                Update(host);
                await WaitFor(target, () => RendererInForeground(pid) && !OverlayVisible(host) &&
                    Inspection(host, pid, config.ExcludedProcesses) == false,
                    "Exclusion hides the OSD and replaces the cached result with the same foreground PID");

                config.ShowOnlyInGames = false;
                Update(host);
                await Visible(target, host, requirePixels, "Manual OSD with the exclusion still in place");

                config.ExcludedProcesses = "";
                config.ShowOnlyInGames = true;
                Update(host);
                await WaitFor(target, () => RendererInForeground(pid) && Inspection(host, pid, "") == true,
                    "Automatic inspection accepts the same PID after removing the exclusion");
                await Visible(target, host, requirePixels, "Automatic OSD after removing the exclusion");

                Console.WriteLine("Switch focus to Windows Search, Start, or the taskbar and leave it there until prompted.");
                await WaitFor(target, () => IsDesktopForeground() && !OverlayVisible(host),
                    "Windows shell focus hides the OSD", 30000);
                LogForeground(null, "");
                Console.WriteLine("Return focus to the renderer.");
                await Visible(target, host, requirePixels, "Automatic OSD after returning to the renderer", 30000);
                Console.WriteLine("ALL LIVE OSD GAME DETECTION CHECKS PASSED");
            }
            catch
            {
                Console.Error.WriteLine("OSD state: foreground PID={0}, cached PID={1}, inspection={2}, visible={3}",
                    ForegroundPid(), Field(host, "_osdGameProcessId"), Inspection(host, pid, config.ExcludedProcesses), OverlayVisible(host));
                throw;
            }
        }
    }

    private static async Task Visible(Process target, Host host, bool requirePixels, string label, int timeoutMs = 10000)
    {
        await WaitFor(target, () => RendererInForeground(target.Id) && OverlayVisible(host), label + " window is shown", timeoutMs);
        bool pixels = false;
        var settle = Stopwatch.StartNew();
        do
        {
            if (!RendererInForeground(target.Id) || !OverlayVisible(host))
                throw new InvalidOperationException("The renderer lost focus or the OSD window closed during the visibility sample.");
            pixels = MarkerVisible((Form)Field(host, "_osdOverlay"));
            if (!pixels) await Task.Delay(50);
        }
        while (!pixels && settle.ElapsedMilliseconds < 500);
        Console.WriteLine("PIXELS {0}: {1}", label, pixels ? "marker found" : "marker not found");
        if (requirePixels && !pixels)
            throw new InvalidOperationException("The desktop capture did not contain the OSD marker.");
    }

    private static async Task WaitFor(Process target, Func<bool> condition, string label, int timeoutMs = 10000)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.ElapsedMilliseconds < timeoutMs && !target.HasExited)
        {
            if (condition())
            {
                Console.WriteLine("PASS: " + label);
                return;
            }
            await Task.Delay(50);
        }
        throw new TimeoutException(label + (target.HasExited ? " (renderer exited)" : " (timed out)"));
    }

    private static string[] LogForeground(Process expected, string exclusions)
    {
        IntPtr window = GetForegroundWindow();
        GetWindowThreadProcessId(window, out int pid);
        int candidate = FpsLimiterGameDetection.GetForegroundCandidate();
        using (var process = Process.GetProcessById(pid))
        {
            if (expected != null && (pid != expected.Id || candidate != pid))
                throw new InvalidOperationException("Foreground changed before inspection.");
            Console.WriteLine("FOREGROUND pid={0} candidate={1} process={2} class={3} excluded={4} eligible={5}",
                pid, candidate, process.ProcessName, WindowClass(window),
                FpsLimiterGameDetection.MatchesExcludedProcess(process.ProcessName, exclusions),
                candidate != 0 && FpsLimiterGameDetection.IsGameProcess(candidate, exclusions));
            try
            {
                string[] modules = process.Modules.Cast<ProcessModule>().Select(module => module.ModuleName).ToArray();
                Console.WriteLine("MODULES " + string.Join(", ", modules));
                return modules;
            }
            catch (Win32Exception error)
            {
                Console.WriteLine("MODULES error={0}: {1}", error.NativeErrorCode, error.Message);
                return null;
            }
        }
    }

    private static bool IsDesktopForeground()
    {
        IntPtr window = GetForegroundWindow();
        GetWindowThreadProcessId(window, out int pid);
        if (pid == 0) return false;
        try
        {
            using (var process = Process.GetProcessById(pid))
            {
                string name = process.ProcessName;
                if (string.Equals(name, "SearchHost", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, "StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase))
                    return true;
                return string.Equals(name, "explorer", StringComparison.OrdinalIgnoreCase) &&
                    new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Progman", "WorkerW" }.Contains(WindowClass(window));
            }
        }
        catch (ArgumentException) { return false; }
    }

    private static string WindowClass(IntPtr window)
    {
        var name = new StringBuilder(256);
        GetClassName(window, name, name.Capacity);
        return name.ToString();
    }

    private static int ForegroundPid()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out int pid);
        return pid;
    }

    private static bool RendererInForeground(int expectedPid)
    {
        IntPtr window = GetForegroundWindow();
        GetWindowThreadProcessId(window, out int pid);
        // TFM shows a standard Windows configuration dialog under the renderer PID before Play.
        return pid == expectedPid && WindowClass(window) != "#32770";
    }

    private static bool MarkerVisible(Form overlay)
    {
        Rectangle bounds = overlay.Bounds;
        if (!Screen.FromHandle(GetForegroundWindow()).Bounds.IntersectsWith(bounds))
        {
            Console.WriteLine("PIXELS overlay is on a different monitor from the renderer");
            return false;
        }
        using (var image = new Bitmap(bounds.Width, bounds.Height))
        using (var graphics = Graphics.FromImage(image))
        {
            try { graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size); }
            catch (Win32Exception error)
            {
                Console.WriteLine("PIXELS capture error={0}: {1}", error.NativeErrorCode, error.Message);
                return false;
            }
            int matches = 0;
            for (int y = 0; y < image.Height; y += 3)
                for (int x = 0; x < image.Width; x += 3)
                {
                    Color color = image.GetPixel(x, y);
                    if (color.R >= 220 && color.G < 30 && color.B >= 150 && ++matches >= 12)
                        return true;
                }
            return false;
        }
    }

    private static object Field(Host host, string name) => typeof(MainForm).GetField(name, Instance).GetValue(host);
    private static bool OverlayVisible(Host host) => Field(host, "_osdOverlay") is Form overlay && overlay.Visible;
    private static void Update(Host host) => typeof(MainForm).GetMethod("UpdateOsd", Instance).Invoke(host, new object[] { null, null });

    private static bool? Inspection(Host host, int pid, string exclusions)
    {
        var task = (Task<bool>)Field(host, "_osdGameInspection");
        return (int)Field(host, "_osdGameProcessId") == pid &&
            string.Equals((string)Field(host, "_osdGameInspectionExclusions"), exclusions, StringComparison.Ordinal) &&
            task?.Status == TaskStatus.RanToCompletion ? (bool?)task.Result : null;
    }
}
