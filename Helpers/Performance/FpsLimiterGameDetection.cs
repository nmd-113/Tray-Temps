using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace TrayTemps
{
    internal struct GameDetectionDecision
    {
        internal bool Eligible { get; }
        internal string Reason { get; }
        internal GameDetectionDecision(bool eligible, string reason) { Eligible = eligible; Reason = reason; }
    }

    internal static class FpsLimiterGameDetection
    {
        private static readonly string[] DefaultExclusions = { "TrayFPS", "TrayTemps", "Tray-Temps", "explorer", "dwm", "csrss", "services", "svchost", "chrome", "msedge", "firefox", "Discord", "steam", "EpicGamesLauncher", "GameBar", "Widgets" };

        internal static bool IsDefaultExcluded(string name) =>
            DefaultExclusions.Contains(name, StringComparer.OrdinalIgnoreCase);

        private static readonly char[] ProcessListSeparators = { ',', ';', '\r', '\n' };

        internal static bool MatchesExcludedProcess(string name, string exclusions) =>
            !string.IsNullOrEmpty(exclusions) &&
            exclusions.Split(ProcessListSeparators, StringSplitOptions.RemoveEmptyEntries)
                .Select(item => item.Trim()).Where(item => item.Length != 0)
                .Any(item => string.Equals(item.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    ? item.Substring(0, item.Length - 4) : item, name, StringComparison.OrdinalIgnoreCase));

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();

        internal static int GetForegroundCandidate()
        {
            IntPtr window = GetForegroundWindow();
            if (window == IntPtr.Zero || !IsWindowVisible(window))
                return 0;
            GetWindowThreadProcessId(window, out uint pid);
            return pid != GetCurrentProcessId() && pid <= int.MaxValue ? (int)pid : 0;
        }

        internal static bool IsGameProcess(int pid, string exclusions)
        {
            try
            {
                using (var process = Process.GetProcessById(pid))
                {
                    string name = process.ProcessName;
                    // Start and Search can own a graphics-accelerated foreground window.
                    if (IsDefaultExcluded(name) ||
                        string.Equals(name, "SearchHost", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(name, "StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase) ||
                        MatchesExcludedProcess(name, exclusions))
                        return false;
                    return Evaluate(null, true,
                        process.Modules.Cast<ProcessModule>().Select(module => module.ModuleName),
                        allowGraphicsOnly: true).Eligible;
                }
            }
            catch (Exception error) when (IsInspectionDenied(error))
            {
                // The caller still checks that this PID owns the visible foreground
                // window. Access denial is inconclusive, so favor OSD compatibility.
                return true;
            }
            catch (Exception error) when (error is ArgumentException || error is InvalidOperationException ||
                error is Win32Exception || error is NotSupportedException)
            {
                return false;
            }
        }

        internal static bool IsInspectionDenied(Exception error) =>
            error is UnauthorizedAccessException || error is System.Security.SecurityException ||
            (error is Win32Exception nativeError && nativeError.NativeErrorCode == 5);

        private static readonly string[] GameLocations = { @"\steamapps\common\", @"\epic games\", @"\xboxgames\", @"\gog games\" };
        internal static GameDetectionDecision Evaluate(string path, bool visibleWindow, IEnumerable<string> modules,
            bool allowGraphicsOnly = false)
        {
            if (!visibleWindow) return new GameDetectionDecision(false, "No visible game window");
            if (!allowGraphicsOnly)
            {
                if (string.IsNullOrEmpty(path)) return new GameDetectionDecision(false, "Executable path unavailable");
                if (GameLocations.Any(location => path.IndexOf(location, StringComparison.OrdinalIgnoreCase) >= 0))
                    return new GameDetectionDecision(true, "Recognized game location");
            }

            bool gameSdk = false, graphics = false;
            if (modules != null)
                foreach (string name in modules)
                {
                    if (string.IsNullOrEmpty(name)) continue;
                    if (name.Equals("UnityPlayer.dll", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("GameAssembly.dll", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("Unreal", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("CrySystem.dll", StringComparison.OrdinalIgnoreCase))
                        return new GameDetectionDecision(true, "Recognized game engine");
                    gameSdk |= name.Equals("steam_api64.dll", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("steam_api.dll", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("EOSSDK-Win64-Shipping.dll", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("EOSSDK-Win32-Shipping.dll", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("PartyXboxLive.dll", StringComparison.OrdinalIgnoreCase);
                    graphics |= IsLimiterGraphicsRuntime(name);
                    if (allowGraphicsOnly && (graphics ||
                        name.Equals("ddraw.dll", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("d3d8.dll", StringComparison.OrdinalIgnoreCase)))
                        return new GameDetectionDecision(true, "Supported graphics runtime");
                }
            return gameSdk && graphics ? new GameDetectionDecision(true, "Game SDK and supported graphics runtime") :
                new GameDetectionDecision(false, gameSdk ? "Waiting for graphics runtime" : "Game evidence missing");
        }

        internal static bool IsLimiterGraphicsRuntime(string name) =>
            string.Equals(name, "d3d9.dll", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "d3d10.dll", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "d3d10_1.dll", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "d3d11.dll", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "d3d12.dll", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "opengl32.dll", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "vulkan-1.dll", StringComparison.OrdinalIgnoreCase);
    }
}
