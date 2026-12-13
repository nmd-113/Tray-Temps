using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TrayTemps
{
    public partial class MainForm : Form
    {
        #region [ Fields / Constants ]

        private const string AppName = "TrayTemps";
        private string InstallPath;
        private string SettingsFilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppName, "settings.json");
        private const int IconSize = 16;
        private const int SmCxSmallIcon = 49;
        private const int CsDropShadow = 0x00020000;
        private const int MainMenuShadowWidth = 10;
        private const decimal MinimumRefreshIntervalSeconds = 0.25M;
        private const decimal DefaultRefreshIntervalSeconds = 0.50M;
        private const decimal MaximumRefreshIntervalSeconds = 10M;
        private const int MinimumIconSizePercent = 30;
        private const int MaximumIconSizePercent = 100;
        private const int DefaultIconSizePercent = 90;
        private const int StartupTaskQueryTimeoutMs = 2000;
        private const int MaximumFpsStartFailures = 3;
        private bool _fpsTraceAccessDenied;
        private const int OsdHotkeyId = 0x5453;
        private const int OsdHotkeyTestId = 0x5454;
        private const float SingleTrayTextPadding = 0.25f;
        private const float SingleTrayOutlineWidth = 0.55f;
        private const float CombinedTrayTextPadding = 0.35f;
        private const float CombinedTrayOutlineWidth = 0.45f;
        private const float CombinedTraySlotAdvanceFactor = 1.02f;
        private const float CombinedTrayTextOccupancy = 1f;
        private static readonly TimeSpan TemperatureAlertCooldown = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan FpsStartRetryDelay = TimeSpan.FromSeconds(15);
        private static readonly Size HardwareDialogMinimumSize = new Size(640, 440);

        private Computer _computer;
        private readonly Timer _tempTimer = new Timer();
        private readonly Timer _fpsTimer = new Timer();
        private readonly Timer _osdGameTimer = new Timer { Interval = 250 };

        private List<IHardware> _cpuHardwares;
        private IHardware _selectedCpuHardware;
        private string _selectedCpuIdentifier;
        private string _savedCpuTemperatureSensorIdentifier;
        private List<string> _wmiCpuDisplayNames = new List<string>();
        private int _wmiCpuCount;

        private List<IHardware> _gpuHardwares;
        private List<string> _wmiGpuDisplayNames = new List<string>();
        private IHardware _selectedGpuHardware;
        private string _selectedGpuIdentifier;
        private string _savedGpuTemperatureSensorIdentifier;

        private List<IHardware> _storageHardwares;
        private List<string> _wmiStorageDisplayNames = new List<string>();
        private int _wmiRamModuleCount;
        private int _wmiMotherboardCount;
        private readonly object _backgroundDiscoveryLock = new object();
        private readonly TaskCompletionSource<bool> _backgroundExpansionReady =
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private Task _componentSensorDiscoveryTask;
        private Task _backgroundHardwareDiscoveryTask;
        private Task<IHardware> _memoryHardwareTask;
        private Task<HardwareDiscoveryResult> _cpuInfoTask;
        private Task<HardwareDiscoveryResult> _gpuInfoTask;
        private Task<HardwareDiscoveryResult> _ramInfoTask;
        private Task<HardwareDiscoveryResult> _storageInfoTask;
        private Task<HardwareDiscoveryResult> _motherboardInfoTask;
        private bool _storageFallbackDiskQuerySucceeded;
        private OsdConfiguration _osdConfiguration = OsdConfiguration.CreateAppDefault();
        private OsdConfiguration _osdPreviewConfiguration;
        private Task<bool> _osdGameInspection;
        private int _osdGameProcessId;
        private string _osdGameInspectionExclusions;
        private long _osdGameInspectionAt;
        private bool _osdGameDetected;
        private OsdOverlay _osdOverlay;
        private OsdSettingsDialog _osdSettingsDialog;
        private ForegroundFpsMonitor _fpsMonitor;
        private List<OsdMetric> _lastOsdMetrics;
        private int _fpsMonitoringStartFailures;
        private DateTime _nextFpsMonitoringStartAttemptUtc = DateTime.MinValue;
        private bool _osdHotkeyRegistered;
        private OsdHotkeyModifiers _registeredOsdHotkeyModifiers;
        private Keys _registeredOsdHotkeyKey;

        private int _savedCpuIndex = 0;
        private int _savedGpuIndex = 0;
        private string _savedCpuIdentifier;
        private string _savedGpuIdentifier;

        public int WarmTempMin;
        public int WarmTempMax;

        public Color NormalColor;
        public Color WarningColor;
        public Color CriticalColor;
        public bool TemperatureAlertsEnabled { get; set; }

        public bool IsLightModeEnabled => lightModeSwitch != null && lightModeSwitch.Checked;
        public bool UsesFahrenheit => tempsFahrenheit != null && tempsFahrenheit.Checked;
        private bool _showTemperatureColorCorners = true;
        internal bool ShowTemperatureColorCorners
        {
            get => _showTemperatureColorCorners;
            set
            {
                _showTemperatureColorCorners = value;
                UpdateTrayColorLabels();
            }
        }

        private bool ShowDeviceIdentityMarkers =>
            colortempsEnable != null && colortempsEnable.Checked && ShowTemperatureColorCorners;
        public event EventHandler ThemeChanged;

        private ISensor _cpuTempSensor;
        private ISensor _gpuTempSensor;
        private float _cpuMaxTemp = float.MinValue;
        private float _cpuMinTemp = float.MaxValue;
        private float _gpuMaxTemp = float.MinValue;
        private float _gpuMinTemp = float.MaxValue;
        private float? _cpuLoadPercent;
        private float? _gpuLoadPercent;

        private string _lastCpuTempText;
        private string _lastGpuTempText;
        private bool _settingsLoaded = false;
        private bool _isInternalCheckChange = false;
        private bool _desiredEnableCpuTray = false;
        private bool _desiredEnableGpuTray = false;
        private bool _desiredSingleIconTray = false;
        private bool _desiredColorTempsEnabled = false;
        private bool _startMinimizedWithAdminRights = true;
        private bool _isShutdownInitiated = false;
        private bool _isRefreshingTemps = false;
        private bool _resourcesDisposed = false;
        private bool _sensorElevationPromptShown = false;
        private bool _isInitializingHardwareSelectors = false;
        private bool _isInitializingTemperatureSensorSelectors = false;
        private bool _temperatureTimerConfigured = false;
        private readonly bool _startHiddenFromCommandLine;
        private readonly bool _forceVisibleOnStartup;
        private readonly bool _requireStartupElevationConsent;
        private bool _deferPawnIoPrompt;
        private bool _initialWindowDisplaySuppressed = true;
        private bool _initialHardwareInitializationCompleted;
        private int _cpuInvalidSensorCycles;
        private int _gpuInvalidSensorCycles;
        private bool _cpuHotAlertRaised;
        private bool _gpuHotAlertRaised;
        private DateTime _nextTemperatureAlertUtc = DateTime.MinValue;
        private Rectangle? _savedHardwareDialogBounds;
        private Rectangle? _lastNormalWindowBounds;
        private bool _restoreLastWindowBoundsWhenShown;
        private bool _explicitShowPending;

        private bool IsStartMinimizedWithAdminRights =>
            minimizeOnStart != null && minimizeOnStart.Checked && _startMinimizedWithAdminRights;

        private bool ShouldStartHidden =>
            !_forceVisibleOnStartup &&
            (_startHiddenFromCommandLine || (minimizeOnStart != null && minimizeOnStart.Checked));

        private bool ShouldDpiRestartHidden =>
            !_explicitShowPending &&
            (!Visible || WindowState == FormWindowState.Minimized || _restoreLastWindowBoundsWhenShown);

        private readonly object _hardwareUpdateLock = new object();
        private readonly Dictionary<HardwareDetailsDialog, Func<Task<string>>> _gpuDisplayReports =
            new Dictionary<HardwareDetailsDialog, Func<Task<string>>>();
        private readonly Dictionary<IHardware, long> _hardwareSampleTimes = new Dictionary<IHardware, long>();
        private readonly List<HardwareDetailsDialog> _openHardwareDialogs = new List<HardwareDetailsDialog>();

        private string _trayFontFamily;
        private int _lastTrayIconPixelSize;
        private float _dpiScale = 1f;
        private float? _windowBoundsScaleFactorOverride;
        private bool _dpiMonitoringReady;
        private bool _dpiRestartPending;
        private bool _windowMoveResizeActive;
        private bool _osdDisplayRefreshPending;
        private DpiRestartRequest? _deferredDpiRestart;

        private Font _trayFont;
        private SolidBrush _cpuBrush;
        private SolidBrush _gpuBrush;
        private readonly Dictionary<string, TrayGlyphMetrics> _trayGlyphMetricsCache = new Dictionary<string, TrayGlyphMetrics>();

        #endregion

        #region [ Native Methods ]

        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int WM_DPICHANGED = 0x02E0;
        private const int WM_HOTKEY = 0x0312;
        private const uint ModNoRepeat = 0x4000;
        private const int HTCAPTION = 0x2;
        private const int HTBOTTOMRIGHT = 17;

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern int SendMessage(IntPtr hWnd, int Msg, int wParam, int lParam);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForSystem();

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr window);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint virtualKey);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;

            public Rectangle ToRectangle()
            {
                return Rectangle.FromLTRB(Left, Top, Right, Bottom);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public NativePoint(int x, int y)
            {
                X = x;
                Y = y;
            }

            public int X;
            public int Y;
        }

        private struct DpiRestartRequest
        {
            public DpiRestartRequest(int oldDpi, int newDpi, Rectangle? normalBounds, Rectangle? suggestedBounds)
            {
                OldDpi = oldDpi;
                NewDpi = newDpi;
                NormalBounds = normalBounds;
                SuggestedBounds = suggestedBounds;
            }

            public int OldDpi;
            public int NewDpi;
            public Rectangle? NormalBounds;
            public Rectangle? SuggestedBounds;
        }

        #endregion

        #region [ Form Lifecycle ]

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);

            if (EmbeddedFonts.IsDesignTime(this))
                return;

            if (!_dpiMonitoringReady)
                RefreshCurrentDpiScale();

            if (resizeGrip != null && !resizeGrip.IsDisposed)
            {
                resizeGrip.LightTheme = IsLightModeEnabled;
                resizeGrip.UpdateDpiSize();
            }

            WindowCornerHelper.ApplyRoundedCorners(Handle);

            if (_settingsLoaded && !_isShutdownInitiated)
            {
                ApplyOsdHotkeyRegistration(showError: false);
                SynchronizeFrameCapture();
                ApplyFpsLimiterHotkey();
            }
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (!EmbeddedFonts.IsDesignTime(this))
            {
                UnregisterOsdHotkey();
                UnregisterFpsLimiterHotkey();
            }
            base.OnHandleDestroyed(e);
        }

        private void RefreshCurrentDpiScale()
        {
            if (IsHandleCreated)
            {
                uint windowDpi = GetDpiForWindow(Handle);
                if (windowDpi > 0)
                {
                    _dpiScale = windowDpi / 96f;
                    return;
                }
            }

            using (Graphics graphics = Graphics.FromHwnd(Handle))
            {
                if (graphics.DpiX > 0)
                    _dpiScale = graphics.DpiX / 96f;
            }
        }

        private void RefreshCurrentDpiScale(Point location)
        {
            IntPtr monitor = MonitorFromPoint(new NativePoint(location.X, location.Y), 2);
            if (monitor != IntPtr.Zero && GetDpiForMonitor(monitor, 0, out uint dpiX, out uint dpiY) == 0 && dpiX > 0)
            {
                _dpiScale = dpiX / 96f;
                return;
            }

            RefreshCurrentDpiScale();
        }

        #endregion

        #region [ Constructor / Form Lifecycle ]

        public MainForm()
            : this(false, false, false, false, false, 0)
        {
        }

        public MainForm(
            bool startHiddenFromCommandLine,
            bool forceVisibleOnStartup,
            bool suppressStartupElevationPrompt,
            bool requireStartupElevationConsent,
            bool deferPawnIoPrompt,
            int initialPageIndex)
        {
            _startHiddenFromCommandLine = startHiddenFromCommandLine;
            _forceVisibleOnStartup = forceVisibleOnStartup;
            _requireStartupElevationConsent = requireStartupElevationConsent;
            _deferPawnIoPrompt = deferPawnIoPrompt;
            _sensorElevationPromptShown = suppressStartupElevationPrompt;
            InitializeComponent();

            if (EmbeddedFonts.IsDesignTime(this))
                return;

            _fpsTimer.Tick += FpsTimer_Tick;
            _osdGameTimer.Tick += OsdGameTimer_Tick;

            if (initialPageIndex >= 0 && initialPageIndex < mainTabControl.TabCount)
                mainTabControl.SelectedIndex = initialPageIndex;

            EmbeddedFonts.ApplyTo(this);
            PopulateFontFamilyOptions();
            MainFormShadowHelper.InitializeCardShadows(
                MainFormShadowHelper.GetShadowCards(
                    mainComponentsPanel,
                    gpuPanel,
                    cpuPanel,
                    generalSettingsPanel,
                    traySettingsPanel,
                    appAboutExtra),
                ShadowCardParent_Paint,
                CardShadowParent_Changed);
            MainFormShadowHelper.InitializeMainMenuShadow(
                MainFormShadowHelper.GetMainMenuShadowHosts(homePage, settingsPage, aboutPage),
                mainMenu,
                ShadowMainMenuHost_Paint,
                MainMenuShadow_Changed);
            ApplyLabelHover(cpuModel,
                gpuModel,
                ramDetails,
                storageDetails,
                motherboardDetails);

            // WinForms shows the startup form before its Load handler can hide it.
            // Keep that first show invisible until the loaded settings decide whether
            // the app should open normally or remain in the notification area.
            Opacity = 0;
            ShowInTaskbar = false;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams createParams = base.CreateParams;
                if (!EmbeddedFonts.IsDesignTime(this))
                    createParams.ClassStyle |= CsDropShadow;
                return createParams;
            }
        }

        private async void MainForm_Load(object sender, EventArgs e)
        {
            if (EmbeddedFonts.IsDesignTime(this))
                return;

            try
            {
                appVersion.Text = $"Version: {Application.ProductVersion}";

                SetDefaultControlValues();
                LoadSettings();
                RefreshCurrentDpiScale();
                ClampInitialBoundsToWorkingArea();
                _dpiMonitoringReady = true;
                // Startup can go straight to the tray before the form is visible.
                // Keep the loaded size before Windows can move the hidden window.
                _lastNormalWindowBounds = Bounds;
                CacheDisplaySettings();
                SubscribeToSessionChanges();

                if (!PromptForElevationAtStartupIfNeeded())
                    return;

                InitializeFpsLimiterRuntime();

                bool startHidden = ShouldStartHidden;

                if (!startHidden)
                {
                    RestoreInitialWindowDisplay();
                    UpdateOsd(GetCurrentKnownTemperature(_cpuTempSensor), GetCurrentKnownTemperature(_gpuTempSensor));
                }

                UpdateTrayIcons();

                if (startHidden)
                    BeginInvoke((MethodInvoker)HideToTrayAfterStartup);

                try
                {
                    await InitializeHardwareMonitorAsync();
                }
                finally
                {
                    _initialHardwareInitializationCompleted = true;
                    UpdateTrayIcons();
                }

                // The form can be closed while the initial hardware task is still
                // unwinding. Shutdown owns and disposes the timer in that case.
                if (_isShutdownInitiated || _resourcesDisposed || IsDisposed || !IsHandleCreated)
                    return;

                SetupTimer();
                _backgroundExpansionReady.TrySetResult(true);
                StartBackgroundHardwareDiscovery();
            }
            catch (Exception ex)
            {
                if (_isShutdownInitiated || _resourcesDisposed || IsDisposed)
                    return;

                Debug.WriteLine("Unhandled exception in MainForm_Load: " + ex);
                RestoreInitialWindowDisplay();
                try { MessageBox.Show(this, $"An unexpected error occurred:\n{ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error); } catch { Debug.WriteLine("Failed to show error MessageBox in MainForm_Load."); }
            }
        }

        private void MainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (EmbeddedFonts.IsDesignTime(this))
                return;

            if (DeferFpsLimiterClose(e))
                return;

            if (_settingsLoaded)
                SaveSettings();
            ExecuteShutdownSequence();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!EmbeddedFonts.IsDesignTime(this))
                UpdateTrayIcons();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (EmbeddedFonts.IsDesignTime(this))
                return;

            if (WindowState == FormWindowState.Minimized)
            {
                HideToTray();
                return;
            }

            if (resizeGrip != null && !resizeGrip.IsDisposed)
                UpdateResizeGripSize();
            RememberNormalWindowBounds();
        }

        protected override void OnLocationChanged(EventArgs e)
        {
            base.OnLocationChanged(e);
            if (!EmbeddedFonts.IsDesignTime(this))
                RememberNormalWindowBounds();
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            // The replacement process lays out the controls at the destination DPI.
            // Scaling this window during the native drag can leave its children clipped.
            if (_dpiMonitoringReady && e.DeviceDpiNew != e.DeviceDpiOld)
                e.Cancel = true;
            base.OnDpiChanged(e);
        }

        private void QueueOsdDisplayRefresh()
        {
            if (_osdDisplayRefreshPending || _osdOverlay == null || !IsHandleCreated ||
                _isShutdownInitiated || _resourcesDisposed)
                return;

            _osdDisplayRefreshPending = true;
            BeginInvoke((MethodInvoker)delegate
            {
                _osdDisplayRefreshPending = false;
                if (_isShutdownInitiated || _resourcesDisposed || _osdOverlay == null ||
                    _osdOverlay.IsDisposed || !_osdOverlay.Visible || _lastOsdMetrics == null)
                    return;

                _osdOverlay.UpdateDisplay(_osdPreviewConfiguration ?? _osdConfiguration,
                    _lastOsdMetrics, Screen.FromControl(this).WorkingArea, refreshPlacement: true);
            });
        }

        private bool _sessionLocked, _systemSuspended, _sessionEventsSubscribed;
        private bool TelemetryPaused => _sessionLocked || _systemSuspended;

        private void SubscribeToSessionChanges()
        {
            try
            {
                SystemEvents.SessionSwitch += SystemEvents_SessionSwitch;
                _sessionEventsSubscribed = true;
            }
            catch (InvalidOperationException ex)
            {
                Debug.WriteLine("Session change notifications unavailable: " + ex.Message);
            }
        }

        private void SystemEvents_SessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason != SessionSwitchReason.SessionLock && e.Reason != SessionSwitchReason.SessionUnlock)
                return;
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    if (_isShutdownInitiated || _resourcesDisposed) return;
                    bool locked = e.Reason == SessionSwitchReason.SessionLock;
                    if (_sessionLocked == locked) return;
                    _sessionLocked = locked;
                    RefreshTelemetryAvailability();
                });
            }
            catch (InvalidOperationException)
            {
                // The window handle can disappear during shutdown.
            }
        }

        private void RefreshTelemetryAvailability()
        {
            if (!_settingsLoaded || _isShutdownInitiated || _resourcesDisposed) return;
            if (TelemetryPaused)
            {
                _tempTimer.Stop();
                _osdGameTimer.Stop();
                _osdOverlay?.Hide();
                _fpsTimer.Stop();
                _fpsMonitor?.PauseForegroundCapture();
                _latestFrameStatistics = default;
                _lastFpsOsdRefresh = 0;
                _osdGameInspectionExclusions = null;
                _osdGameDetected = false;
                return;
            }

            SynchronizeFrameCapture();
            if (_temperatureTimerConfigured && !_isRefreshingTemps)
                TempTimer_Tick(this, EventArgs.Empty);
        }

        private void QueueDpiRestart(DpiRestartRequest request)
        {
            if (_dpiRestartPending || IsDisposed || _isShutdownInitiated || _resourcesDisposed)
                return;

            _dpiRestartPending = true;

            BeginInvoke((MethodInvoker)async delegate
            {
                if (IsDisposed || _isShutdownInitiated || _resourcesDisposed)
                    return;

                bool startHidden = ShouldDpiRestartHidden;

                if (!startHidden && request.SuggestedBounds.HasValue &&
                    request.SuggestedBounds.Value.Width > 0 && request.SuggestedBounds.Value.Height > 0)
                {
                    Rectangle destinationBounds = request.SuggestedBounds.Value;
                    Rectangle sourceBounds = request.NormalBounds ?? destinationBounds;
                    Rectangle scaledBounds = request.NormalBounds.HasValue
                        ? ScaleWindowBounds(sourceBounds, request.OldDpi, request.NewDpi)
                        : destinationBounds;
                    _lastNormalWindowBounds = new Rectangle(destinationBounds.Location, scaledBounds.Size);
                }
                else if (request.NormalBounds.HasValue)
                {
                    _lastNormalWindowBounds = ScaleWindowBounds(
                        request.NormalBounds.Value,
                        request.OldDpi,
                        request.NewDpi);
                }

                int selectedPageIndex = mainTabControl != null
                    ? mainTabControl.SelectedIndex
                    : 0;

                if (!await PrepareFpsLimiterForRestartAsync())
                {
                    _dpiRestartPending = false;
                    if (!IsDisposed && !_isShutdownInitiated && !_resourcesDisposed)
                        RecoverWindowAfterDpiRestart(request, startHidden);
                    return;
                }

                if (!Program.RequestDpiRestart(startHidden, _deferPawnIoPrompt, selectedPageIndex))
                {
                    _dpiRestartPending = false;
                    ResumeFpsLimiterAfterCancelledRestart();
                    RecoverWindowAfterDpiRestart(request, startHidden);
                    return;
                }

                _windowBoundsScaleFactorOverride = request.NewDpi / 96f;
                Hide();
                Close();
            });
        }

        private void RecoverWindowAfterDpiRestart(DpiRestartRequest request, bool startHidden)
        {
            _dpiScale = request.NewDpi / 96f;
            if (!startHidden && Visible && WindowState == FormWindowState.Normal &&
                _lastNormalWindowBounds.HasValue)
            {
                Bounds = _lastNormalWindowBounds.Value;
                ClampInitialBoundsToWorkingArea();
            }

            PerformLayout();
            Invalidate(true);

            if (_explicitShowPending)
                ShowWindow();
            else if (!startHidden)
                RestoreInitialWindowDisplay();
        }

        private static Rectangle ScaleWindowBounds(Rectangle bounds, int oldDpi, int newDpi)
        {
            double scaleFactor = oldDpi > 0 && newDpi > 0
                ? newDpi / (double)oldDpi
                : 1d;
            return new Rectangle(
                bounds.Location,
                new Size(
                    Math.Max(1, (int)Math.Round(bounds.Width * scaleFactor)),
                    Math.Max(1, (int)Math.Round(bounds.Height * scaleFactor))));
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_NCHITTEST = 0x84;
            const int WM_ENTERSIZEMOVE = 0x0231;
            const int WM_EXITSIZEMOVE = 0x0232;
            const int WM_DISPLAYCHANGE = 0x007E;
            const int WM_POWERBROADCAST = 0x0218;
            const int PBT_APMSUSPEND = 0x0004;
            const int PBT_APMRESUMEAUTOMATIC = 0x0012;
            const int WM_SETTINGCHANGE = 0x001A;
            const int SPI_SETWORKAREA = 0x002F;
            const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13;
            const int HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16;

            if (EmbeddedFonts.IsDesignTime(this))
            {
                base.WndProc(ref m);
                return;
            }

            if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == FpsLimiterHotkeyId)
            {
                ToggleFpsLimiterFromHotkey();
                return;
            }

            if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == OsdHotkeyId)
            {
                if (!_osdHotkeyRegistered) return;
                if (CaptureHotkeyInSettings(_registeredOsdHotkeyModifiers, _registeredOsdHotkeyKey))
                {
                    return;
                }

                ToggleOsdFromHotkey();
                return;
            }

            if (m.Msg == WM_ENTERSIZEMOVE)
            {
                _windowMoveResizeActive = true;
                _deferredDpiRestart = null;
            }

            int newDpi = m.Msg == WM_DPICHANGED
                ? unchecked((int)((long)m.WParam & 0xFFFF))
                : 0;
            bool dpiActuallyChanged = _dpiMonitoringReady &&
                                      newDpi > 0 &&
                                      Math.Abs(newDpi - (_dpiScale * 96f)) >= 1f;
            bool restartHidden = ShouldDpiRestartHidden;
            // While restoring from the tray, Windows may have already resized the
            // live window. The saved normal bounds still belong to oldDpi.
            Rectangle? normalBounds = !_restoreLastWindowBoundsWhenShown &&
                WindowState == FormWindowState.Normal && Visible
                ? Bounds
                : _lastNormalWindowBounds;
            Rectangle? suggestedBounds = dpiActuallyChanged && !restartHidden && m.LParam != IntPtr.Zero
                ? Marshal.PtrToStructure<NativeRect>(m.LParam).ToRectangle()
                : (Rectangle?)null;
            int oldDpi = Math.Max(1, (int)Math.Round(_dpiScale * 96f));
            DpiRestartRequest? dpiRestart = dpiActuallyChanged
                ? new DpiRestartRequest(oldDpi, newDpi, normalBounds, suggestedBounds)
                : (DpiRestartRequest?)null;

            base.WndProc(ref m);

            if (m.Msg == WM_POWERBROADCAST &&
                (m.WParam == new IntPtr(PBT_APMSUSPEND) || m.WParam == new IntPtr(PBT_APMRESUMEAUTOMATIC)))
            {
                bool suspended = m.WParam == new IntPtr(PBT_APMSUSPEND);
                if (_systemSuspended != suspended)
                {
                    _systemSuspended = suspended;
                    RefreshTelemetryAvailability();
                }
            }

            if (m.Msg == WM_DISPLAYCHANGE ||
                (m.Msg == WM_SETTINGCHANGE && m.WParam == new IntPtr(SPI_SETWORKAREA)))
                QueueOsdDisplayRefresh();

            if (m.Msg == WM_DISPLAYCHANGE && !_gpuDisplayRefreshPending &&
                !_isShutdownInitiated && IsHandleCreated && _gpuDisplayReports?.Count > 0)
            {
                _gpuDisplayRefreshPending = true;
                BeginInvoke((MethodInvoker)RefreshGpuDisplayReports);
            }

            if (m.Msg == WM_DPICHANGED)
            {
                if (_windowMoveResizeActive)
                {
                    if (newDpi == oldDpi)
                    {
                        _deferredDpiRestart = null;
                    }
                    else if (dpiRestart.HasValue)
                    {
                        DpiRestartRequest source = _deferredDpiRestart ?? dpiRestart.Value;
                        _deferredDpiRestart = new DpiRestartRequest(
                            source.OldDpi,
                            newDpi,
                            source.NormalBounds,
                            suggestedBounds);
                    }
                }
                else if (dpiRestart.HasValue)
                    QueueDpiRestart(dpiRestart.Value);
            }

            if (m.Msg == WM_EXITSIZEMOVE)
            {
                _windowMoveResizeActive = false;

                if (_deferredDpiRestart.HasValue)
                {
                    DpiRestartRequest request = _deferredDpiRestart.Value;

                    if (Visible && WindowState == FormWindowState.Normal)
                    {
                        request = new DpiRestartRequest(
                            request.OldDpi,
                            request.NewDpi,
                            request.NormalBounds,
                            Bounds);
                    }

                    QueueDpiRestart(request);
                }

                _deferredDpiRestart = null;
            }

            if (m.Msg == WM_NCHITTEST)
            {
                int resizeAreaSize = GetResizeGripSize();
                int x = (short)(m.LParam.ToInt64() & 0xFFFF);
                int y = (short)((m.LParam.ToInt64() >> 16) & 0xFFFF);
                Point cursor = PointToClient(new Point(x, y));

                bool left = cursor.X <= resizeAreaSize;
                bool right = cursor.X >= Width - resizeAreaSize;
                bool top = cursor.Y <= resizeAreaSize;
                bool bottom = cursor.Y >= Height - resizeAreaSize;

                if (left && top) m.Result = (IntPtr)HTTOPLEFT;
                else if (left && bottom) m.Result = (IntPtr)HTBOTTOMLEFT;
                else if (right && top) m.Result = (IntPtr)HTTOPRIGHT;
                else if (right && bottom) m.Result = (IntPtr)HTBOTTOMRIGHT;
                else if (left) m.Result = (IntPtr)HTLEFT;
                else if (right) m.Result = (IntPtr)HTRIGHT;
                else if (top) m.Result = (IntPtr)HTTOP;
                else if (bottom) m.Result = (IntPtr)HTBOTTOM;
            }
        }

        private int GetResizeGripSize()
        {
            return Math.Max(6, (int)Math.Round(8d * _dpiScale));
        }

        private void UpdateResizeGripSize()
        {
            if (resizeGrip == null || resizeGrip.IsDisposed)
                return;

            resizeGrip.UpdateDpiSize();
        }

        private void MainForm_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                ReleaseCapture();
                SendMessage(Handle, WM_NCLBUTTONDOWN, HTCAPTION, 0);
            }
        }

        #endregion

        #region [ Startup / Hardware Initialization ]

        private Task InitializeHardwareMonitorAsync()
        {
            return Task.Run(() =>
            {
                Computer newComputer = null;

                try
                {
                    var cpuHardwares = new List<IHardware>();
                    var gpuHardwares = new List<IHardware>();

                    lock (_hardwareUpdateLock)
                    {
                        if (_isShutdownInitiated || _resourcesDisposed)
                            return;

                        try
                        {
                            newComputer = new Computer
                            {
                                IsCpuEnabled = true,
                                IsGpuEnabled = true
                            };

                            newComputer.Open();

                            cpuHardwares = newComputer.Hardware
                                .Where(h => h.HardwareType == HardwareType.Cpu)
                                .ToList();

                            gpuHardwares = newComputer.Hardware
                                .Where(h =>
                                    h.HardwareType == HardwareType.GpuAmd ||
                                    h.HardwareType == HardwareType.GpuNvidia ||
                                    h.HardwareType == HardwareType.GpuIntel)
                                .ToList();

                            UpdateInitialSensorHardware(cpuHardwares, _savedCpuIdentifier, _savedCpuIndex);
                            UpdateInitialSensorHardware(gpuHardwares, _savedGpuIdentifier, _savedGpuIndex);

                            _computer = newComputer;
                            newComputer = null;
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine("LibreHardwareMonitor initialization failed; continuing with WMI fallbacks: " + ex);

                            try
                            {
                                newComputer?.Close();
                            }
                            catch (Exception closeException)
                            {
                                Debug.WriteLine("Failed to close partially initialized hardware monitor: " + closeException);
                            }

                            newComputer = null;
                        }

                        _cpuHardwares = cpuHardwares;
                        _gpuHardwares = gpuHardwares;
                        _storageHardwares = new List<IHardware>();
                    }

                    if (!IsHandleCreated || IsDisposed || _isShutdownInitiated || _resourcesDisposed)
                        return;

                    Invoke((MethodInvoker)delegate
                    {
                        if (_isShutdownInitiated || _resourcesDisposed || IsDisposed)
                            return;

                        _isInitializingHardwareSelectors = true;

                        try
                        {
                            PopulateHardwareSelector(cpuIndexSelect, _cpuHardwares, GetSavedHardwareIndex(_cpuHardwares, _savedCpuIdentifier, _savedCpuIndex), cpuModel, "CPU");
                            PopulateHardwareSelector(gpuIndexSelect, _gpuHardwares, GetSavedHardwareIndex(_gpuHardwares, _savedGpuIdentifier, _savedGpuIndex), gpuModel, "GPU");
                            cpuConfigButton.Enabled = GetCpuMonitoringStatus().SensorConfigurationAvailable;
                            gpuConfigButton.Enabled = _gpuHardwares != null && _gpuHardwares.Count > 0;

                            if (_cpuHardwares.Count == 0 && _wmiCpuCount > 0)
                                ApplyWmiCpuFallbackDisplay();

                            if (_gpuHardwares.Count == 0 && _wmiGpuDisplayNames.Count > 0)
                                ApplyWmiGpuFallbackDisplay();
                        }
                        finally
                        {
                            _isInitializingHardwareSelectors = false;
                        }

                        ApplySelectedCpuHardwareFromCurrentIndex(updateHardware: false);
                        ApplySelectedGpuHardwareFromCurrentIndex(updateHardware: false);
                        UpdateCpuModelText();
                        UpdateGpuModelText();
                        float? cpuTemp = IsUsableTemperatureSensor(_cpuTempSensor) ? _cpuTempSensor.Value : null;
                        float? gpuTemp = IsUsableTemperatureSensor(_gpuTempSensor) ? _gpuTempSensor.Value : null;

                        RecordHardwareHistory(cpuTemp, gpuTemp);
                        UpdateTemperatures(cpuTemp, gpuTemp);
                        UpdateTemperatureTrayCheckboxAvailability();
                        UpdateAllTrayIcons(cpuTemp, gpuTemp);
                        EvaluateTemperatureAlerts(cpuTemp, gpuTemp);
                        UpdateOsd(cpuTemp, gpuTemp);

                        UpdateHardwareBrandImages();

                        PromptForElevationIfCriticalSensorsAreMissing();
                    });
                }
                catch (Exception ex)
                {
                    try
                    {
                        newComputer?.Close();
                    }
                    catch (Exception innerEx)
                    {
                        Debug.WriteLine(innerEx.ToString());
                    }

                    if (!_isShutdownInitiated && !_resourcesDisposed && IsHandleCreated && !IsDisposed)
                    {
                        try
                        {
                            Invoke((MethodInvoker)delegate
                            {
                                if (!IsRunningAsAdministrator() && PromptForElevatedSensorRestart("Hardware initialization failed: " + ex.Message))
                                    return;

                                MessageBox.Show(
                                    this,
                                    $"Hardware initialization failed.\n\n{ex.Message}",
                                    "Hardware Error",
                                    MessageBoxButtons.OK,
                                    MessageBoxIcon.Error);
                            });
                        }
                        catch (Exception innerEx)
                        {
                            Debug.WriteLine(innerEx.ToString());
                        }
                    }
                }
            });
        }

        private void StartBackgroundHardwareDiscovery()
        {
            lock (_backgroundDiscoveryLock)
            {
                if (_backgroundHardwareDiscoveryTask != null || _isShutdownInitiated || _resourcesDisposed)
                    return;

                _componentSensorDiscoveryTask = DiscoverNonEssentialComponentSensorsAsync();
                _cpuInfoTask = StartHardwareInfoTask("CPU", () => HardwareCpuInfoQueryHelper.GetCpuInfo(WmiQueryHelper.WmiQuery));
                _gpuInfoTask = StartHardwareInfoTask("GPU", () => HardwareGpuInfoQueryHelper.GetGpuInfo(WmiQueryHelper.WmiQuery));
                _ramInfoTask = StartHardwareInfoTask("RAM", () => HardwareInfoQueryHelper.GetRamInfo(WmiQueryHelper.WmiQuery));
                _motherboardInfoTask = StartHardwareInfoTask("motherboard/BIOS", () => HardwareInfoQueryHelper.GetMotherboardInfo(WmiQueryHelper.WmiQuery));
                _storageInfoTask = LoadStorageInfoAsync(_componentSensorDiscoveryTask);
                _memoryHardwareTask = DiscoverMemoryHardwareAsync();
                _backgroundHardwareDiscoveryTask = CompleteBackgroundHardwareDiscoveryAsync(
                    _componentSensorDiscoveryTask,
                    _memoryHardwareTask,
                    _cpuInfoTask,
                    _gpuInfoTask,
                    _ramInfoTask,
                    _storageInfoTask,
                    _motherboardInfoTask);
            }
        }

        private static Task<HardwareDiscoveryResult> StartHardwareInfoTask(
            string category,
            Func<HardwareDiscoveryResult> factory,
            bool reportErrors = false)
        {
            return Task.Run(() =>
            {
                try
                {
                    return factory();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("Background " + category + " discovery failed: " + ex);
                    if (reportErrors)
                        throw;
                    return new HardwareDiscoveryResult(
                        "Unknown " + category,
                        "Detailed " + category + " information is unavailable.",
                        new List<string>(),
                        0);
                }
            });
        }

        private async Task DiscoverNonEssentialComponentSensorsAsync()
        {
            if (!await _backgroundExpansionReady.Task.ConfigureAwait(false))
                return;

            await Task.Run(() =>
            {
                lock (_hardwareUpdateLock)
                {
                    Computer computer = _computer;
                    if (computer == null || _isShutdownInitiated || _resourcesDisposed)
                        return;

                    try
                    {
                        // Storage is deliberately initialized after the first CPU/GPU
                        // tray update so its discovery cannot delay temperature icons.
                        if (!computer.IsStorageEnabled)
                            computer.IsStorageEnabled = true;

                        _storageHardwares = GetStorageHardwares(computer);
                        foreach (IHardware storageHardware in _storageHardwares)
                        {
                            try
                            {
                                UpdateHardwareRecursive(storageHardware);
                            }
                            catch (Exception ex)
                            {
                                // A single problematic device must not prevent later
                                // NVMe/SATA devices from receiving their first update.
                                Debug.WriteLine(
                                    "Initial background storage sensor update failed for " +
                                    HardwareReportFormatHelper.Safe(storageHardware?.Name) + ": " + ex);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine("Background LibreHardwareMonitor storage discovery failed: " + ex);
                    }

                    // A storage-provider failure must not prevent an otherwise valid
                    // motherboard/Super I/O tree from being expanded for its dialog.
                    try
                    {
                        if (!computer.IsMotherboardEnabled)
                            computer.IsMotherboardEnabled = true;

                        if (!computer.IsControllerEnabled)
                            computer.IsControllerEnabled = true;
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine("Background LibreHardwareMonitor motherboard discovery failed: " + ex);
                    }
                }
            }).ConfigureAwait(false);
        }

        private async Task<HardwareDiscoveryResult> LoadStorageInfoAsync(Task componentDiscoveryTask, bool reportErrors = false)
        {
            bool diskQuerySucceeded = false;
            HardwareDiscoveryResult result = await StartHardwareInfoTask(
                "storage",
                () =>
                {
                    StorageNativeData nativeData = StorageReportHelper.QueryNativeStorageData(
                        query =>
                        {
                            diskQuerySucceeded = WmiQueryHelper.TryWmiQuery(query, out List<ManagementObject> disks);
                            return disks;
                        },
                        WmiQueryHelper.WmiQuery);

                    using (nativeData)
                    {
                        if (reportErrors && !diskQuerySucceeded)
                            throw new InvalidOperationException("Windows storage inventory is unavailable.");
                        componentDiscoveryTask.GetAwaiter().GetResult();

                        lock (_hardwareUpdateLock)
                        {
                            if (_isShutdownInitiated || _resourcesDisposed)
                            {
                                return new HardwareDiscoveryResult(
                                    "Unknown Storage",
                                    "Detailed storage information is unavailable.",
                                    new List<string>(),
                                    0);
                            }

                            return StorageReportHelper.GetStorageInfo(
                                GetStorageHardwares(_computer),
                                UpdateHardwareRecursive,
                                nativeData);
                        }
                    }
                }, reportErrors).ConfigureAwait(false);

            _storageFallbackDiskQuerySucceeded = diskQuerySucceeded;
            return result;
        }

        private async Task<IHardware> DiscoverMemoryHardwareAsync()
        {
            if (!await _backgroundExpansionReady.Task.ConfigureAwait(false))
                return null;

            return await Task.Run(() =>
            {
                lock (_hardwareUpdateLock)
                {
                    Computer computer = _computer;
                    if (computer == null || _isShutdownInitiated || _resourcesDisposed)
                        return null;

                    try
                    {
                        if (!computer.IsMemoryEnabled)
                            computer.IsMemoryEnabled = true;

                        if (_isShutdownInitiated || _resourcesDisposed)
                            return null;

                        List<IHardware> memoryHardwares = computer.Hardware
                            .Where(hardware => hardware.HardwareType == HardwareType.Memory)
                            .ToList();
                        IHardware memoryHardware = memoryHardwares.FirstOrDefault(hardware =>
                                                       hardware.Name.Equals("Total Memory", StringComparison.OrdinalIgnoreCase))
                            ?? memoryHardwares.FirstOrDefault();
                        memoryHardware?.Update();
                        return memoryHardware;
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine("Background LibreHardwareMonitor memory discovery failed: " + ex);
                        return null;
                    }
                }
            }).ConfigureAwait(false);
        }

        private async Task CompleteBackgroundHardwareDiscoveryAsync(
            Task componentDiscoveryTask,
            Task<IHardware> memoryHardwareTask,
            Task<HardwareDiscoveryResult> cpuInfoTask,
            Task<HardwareDiscoveryResult> gpuInfoTask,
            Task<HardwareDiscoveryResult> ramInfoTask,
            Task<HardwareDiscoveryResult> storageInfoTask,
            Task<HardwareDiscoveryResult> motherboardInfoTask)
        {
            Task applyComponentsTask = ApplyBackgroundResultAsync(componentDiscoveryTask, () =>
            {
                UpdateStorageDetailsText();
                PromptForElevationIfCriticalSensorsAreMissing();
            });

            Task applyMemoryTask = ApplyBackgroundResultAsync(memoryHardwareTask, () =>
            {
                OsdConfiguration displayConfiguration = _osdPreviewConfiguration ?? _osdConfiguration;
                if (osdEnable.Checked && displayConfiguration.ShowRamUsage)
                    UpdateOsd(GetCurrentKnownTemperature(_cpuTempSensor), GetCurrentKnownTemperature(_gpuTempSensor));
            });

            Task applyCpuTask = ApplyInventoryResultAsync(cpuInfoTask, () => _cpuInfoTask, ApplyCpuInventory);
            Task applyGpuTask = ApplyInventoryResultAsync(gpuInfoTask, () => _gpuInfoTask, ApplyGpuInventory);
            Task applyRamTask = ApplyInventoryResultAsync(ramInfoTask, () => _ramInfoTask, ApplyRamInventory);
            Task applyStorageTask = ApplyInventoryResultAsync(storageInfoTask, () => _storageInfoTask, info =>
            {
                ApplyStorageInventory(info);
                PromptForElevationIfCriticalSensorsAreMissing(
                    storageFallbackDiscoveryCompleted: _storageFallbackDiskQuerySucceeded,
                    storageFallbackAvailable: info.Count > 0);
            });
            Task applyMotherboardTask = ApplyInventoryResultAsync(motherboardInfoTask, () => _motherboardInfoTask, ApplyMotherboardInventory);

            await Task.WhenAll(applyComponentsTask, applyMemoryTask, applyCpuTask, applyGpuTask,
                applyRamTask, applyStorageTask, applyMotherboardTask).ConfigureAwait(false);
        }

        private Task ApplyInventoryResultAsync(Task<HardwareDiscoveryResult> task,
            Func<Task<HardwareDiscoveryResult>> current, Action<HardwareDiscoveryResult> apply) =>
            ApplyBackgroundResultAsync(task, info =>
            {
                if (ReferenceEquals(task, current()))
                    apply(info);
            });

        private void ApplyCpuInventory(HardwareDiscoveryResult info)
        {
            _wmiCpuDisplayNames = info.DisplayNames;
            _wmiCpuCount = info.Count;
            if ((_cpuHardwares == null || _cpuHardwares.Count == 0) && _wmiCpuCount > 0)
                ApplyWmiCpuFallbackDisplay();
            else
                UpdateCpuModelText();
            UpdateHardwareBrandImages();
        }

        private void ApplyGpuInventory(HardwareDiscoveryResult info)
        {
            _wmiGpuDisplayNames = info.DisplayNames;
            if ((_gpuHardwares == null || _gpuHardwares.Count == 0) && _wmiGpuDisplayNames.Count > 0)
                ApplyWmiGpuFallbackDisplay();
            else
                UpdateGpuModelText();
            UpdateHardwareBrandImages();
        }

        private void ApplyRamInventory(HardwareDiscoveryResult info)
        {
            _wmiRamModuleCount = info.Count;
            ramDetails.Text = info.Summary;
        }

        private void ApplyStorageInventory(HardwareDiscoveryResult info)
        {
            // WMI enumerates physical disks; LHM may expose controller labels.
            _wmiStorageDisplayNames = info.DisplayNames;
            UpdateStorageDetailsText();
        }

        private void ApplyMotherboardInventory(HardwareDiscoveryResult info)
        {
            _wmiMotherboardCount = info.Count;
            motherboardDetails.Text = info.Summary;
        }

        private async Task ApplyBackgroundResultAsync(Task task, Action applyResult)
        {
            await task.ConfigureAwait(false);
            QueueBackgroundUiUpdate(applyResult);
        }

        private async Task ApplyBackgroundResultAsync<T>(Task<T> task, Action<T> applyResult)
        {
            T result = await task.ConfigureAwait(false);
            QueueBackgroundUiUpdate(() => applyResult(result));
        }

        private void QueueBackgroundUiUpdate(Action update)
        {
            if (_isShutdownInitiated || _resourcesDisposed || IsDisposed || !IsHandleCreated)
                return;

            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    if (_isShutdownInitiated || _resourcesDisposed || IsDisposed)
                        return;

                    try
                    {
                        update();
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine("Applying background hardware discovery failed: " + ex);
                    }
                });
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Applying background hardware discovery failed: " + ex);
            }
        }

        private Task<HardwareDiscoveryResult> GetCpuInfoTask()
        {
            StartBackgroundHardwareDiscovery();
            lock (_backgroundDiscoveryLock) { return _cpuInfoTask; }
        }

        private Task<HardwareDiscoveryResult> GetGpuInfoTask()
        {
            StartBackgroundHardwareDiscovery();
            lock (_backgroundDiscoveryLock) { return _gpuInfoTask; }
        }

        private Task<HardwareDiscoveryResult> GetRamInfoTask()
        {
            StartBackgroundHardwareDiscovery();
            lock (_backgroundDiscoveryLock) { return _ramInfoTask; }
        }

        private Task<HardwareDiscoveryResult> GetStorageInfoTask()
        {
            StartBackgroundHardwareDiscovery();
            lock (_backgroundDiscoveryLock) { return _storageInfoTask; }
        }

        private Task<HardwareDiscoveryResult> GetMotherboardInfoTask()
        {
            StartBackgroundHardwareDiscovery();
            lock (_backgroundDiscoveryLock) { return _motherboardInfoTask; }
        }

        private static List<ManagementObject> QueryHardwareInventory(string statement)
        {
            if (WmiQueryHelper.TryWmiQuery(statement, out var rows))
                return rows;
            WmiQueryHelper.DisposeAll(rows);
            throw new InvalidOperationException("Windows hardware inventory is unavailable.");
        }

        private readonly Dictionary<string, Task<HardwareDiscoveryResult>> _hardwareInventoryRefreshes =
            new Dictionary<string, Task<HardwareDiscoveryResult>>(StringComparer.Ordinal);

        private async Task<string> RefreshHardwareReportAsync(
            string category, Func<Task<HardwareDiscoveryResult>> refresh,
            Action<Task<HardwareDiscoveryResult>> setCache, Action<HardwareDiscoveryResult> updateRow,
            Func<HardwareDiscoveryResult, string> format = null)
        {
            if (_isShutdownInitiated || _resourcesDisposed)
                return null;

            if (!_hardwareInventoryRefreshes.TryGetValue(category, out var task))
            {
                task = RefreshAndApplyAsync();
                _hardwareInventoryRefreshes.Add(category, task);
            }

            try
            {
                var result = await task;
                return _isShutdownInitiated || _resourcesDisposed ? null :
                    format != null ? format(result) : result.Details;
            }
            finally
            {
                if (_hardwareInventoryRefreshes.TryGetValue(category, out var current) && ReferenceEquals(current, task))
                    _hardwareInventoryRefreshes.Remove(category);
            }

            async Task<HardwareDiscoveryResult> RefreshAndApplyAsync()
            {
                var result = await refresh();
                // Format before committing a new cached result, so a failed
                // report leaves both the previous row and report available.
                _ = result.Details;
                if (!_isShutdownInitiated && !_resourcesDisposed)
                {
                    lock (_backgroundDiscoveryLock)
                        setCache(Task.FromResult(result));
                    updateRow(result);
                }
                return result;
            }
        }

        private bool _gpuDisplayRefreshPending;

        private void RefreshGpuDisplayReports()
        {
            _gpuDisplayRefreshPending = false;
            if (_isShutdownInitiated || _resourcesDisposed)
                return;
            foreach (var report in _gpuDisplayReports.ToArray())
                _ = report.Key.RefreshDetailsAsync(report.Value);
        }

        private void UpdateHardwareBrandImages()
        {
            string cpuText = _selectedCpuHardware != null
                ? HardwareReportFormatHelper.Safe(_selectedCpuHardware.Name)
                : _wmiCpuDisplayNames.FirstOrDefault() ?? cpuName.Text;
            string gpuText = _selectedGpuHardware != null
                ? HardwareReportFormatHelper.Safe(_selectedGpuHardware.Name)
                : _wmiGpuDisplayNames.FirstOrDefault() ?? gpuName.Text;

            if (gpuText.IndexOf("nvidia", StringComparison.OrdinalIgnoreCase) >= 0)
                gpuBrandPic.Image = Properties.Resources.nvidia;
            else if (gpuText.IndexOf("amd", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     gpuText.IndexOf("radeon", StringComparison.OrdinalIgnoreCase) >= 0)
                gpuBrandPic.Image = Properties.Resources.amd;
            else if (gpuText.IndexOf("intel", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     gpuText.IndexOf("arc", StringComparison.OrdinalIgnoreCase) >= 0)
                gpuBrandPic.Image = Properties.Resources.intel;

            if (cpuText.IndexOf("intel", StringComparison.OrdinalIgnoreCase) >= 0)
                cpuBrandPic.Image = Properties.Resources.intel;
            else if (cpuText.IndexOf("amd", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     cpuText.IndexOf("ryzen", StringComparison.OrdinalIgnoreCase) >= 0)
                cpuBrandPic.Image = Properties.Resources.amd;
        }

        private void UpdateInitialSensorHardware(List<IHardware> hardwares, string savedIdentifier, int savedIndex)
        {
            if (hardwares == null || hardwares.Count == 0)
                return;

            int index = GetSavedHardwareIndex(hardwares, savedIdentifier, savedIndex);

            try
            {
                UpdateHardwareRecursive(hardwares[index]);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Initial sensor update failed for " + hardwares[index].Name + ": " + ex);
            }
        }

        private void UpdateHardwareRecursive(IHardware hardware)
        {
            hardware.Update();

            foreach (IHardware subHardware in hardware.SubHardware)
            {
                UpdateHardwareRecursive(subHardware);
            }
            RememberHardwareSample(hardware);
        }

        private void RememberHardwareSample(IHardware hardware)
        {
            if (_hardwareSampleTimes.Count >= 64 && !_hardwareSampleTimes.ContainsKey(hardware))
                _hardwareSampleTimes.Clear();
            _hardwareSampleTimes[hardware] = Stopwatch.GetTimestamp();
        }

        private void UpdateHardwareForDialog(IHardware hardware)
        {
            long now = Stopwatch.GetTimestamp();
            if (!_hardwareSampleTimes.TryGetValue(hardware, out long sampled) ||
                now - sampled >= Stopwatch.Frequency * 3 / 4)
                UpdateHardwareRecursive(hardware);
        }

        private void SetupTimer()
        {
            _tempTimer.Stop();
            _tempTimer.Tick -= TempTimer_Tick;
            _tempTimer.Tick += TempTimer_Tick;

            UpdateTimerInterval();
            _temperatureTimerConfigured = true;
            if (!TelemetryPaused)
                _tempTimer.Start();
        }

        private void UpdateTimerInterval()
        {
            _tempTimer.Interval = Math.Max(250, (int)(GetSelectedRefreshInterval() * 1000));
        }

        private async void TempTimer_Tick(object sender, EventArgs e)
        {
            if (_isShutdownInitiated || _isRefreshingTemps || _resourcesDisposed || TelemetryPaused)
                return;

            if (!_temperatureTimerConfigured && _computer == null)
                return;

            _isRefreshingTemps = true;
            try
            {
                _tempTimer.Stop();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("TempTimer_Tick: failed to stop timer: " + ex);
            }

            try
            {
                OsdConfiguration displayConfiguration = _osdPreviewConfiguration ?? _osdConfiguration;
                IHardware osdMemoryHardware = (osdEnable.Checked || HistoryRecording) && displayConfiguration.ShowRamUsage
                    ? GetCompletedMemoryHardware()
                    : null;

                bool cpuRead = false, gpuRead = false;
                await Task.Run(() =>
                {
                    lock (_hardwareUpdateLock)
                    {
                        if (_isShutdownInitiated || _resourcesDisposed || _computer == null)
                            return;

                        try
                        {
                            IHardware cpu = _selectedCpuHardware;
                            cpu?.Update();
                            if (cpu != null && cpu.SubHardware.Length == 0)
                                RememberHardwareSample(cpu);
                            RefreshCpuFallbackSensorHardware();
                            cpuRead = true;
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine("CPU sensor update failed: " + ex);
                        }

                        try
                        {
                            if (_selectedGpuHardware != null)
                                UpdateHardwareRecursive(_selectedGpuHardware);
                            gpuRead = true;
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine("GPU sensor update failed: " + ex);
                        }

                        if (osdMemoryHardware != null)
                        {
                            try
                            {
                                osdMemoryHardware.Update();
                                if (osdMemoryHardware.SubHardware.Length == 0)
                                    RememberHardwareSample(osdMemoryHardware);
                            }
                            catch (Exception ex)
                            {
                                Debug.WriteLine("Memory sensor update failed: " + ex);
                            }
                        }
                    }
                });

                if (_isShutdownInitiated || _resourcesDisposed || IsDisposed || !IsHandleCreated || TelemetryPaused)
                    return;

                // Sensor selection reads ComboBox.SelectedItem and must run on
                // the UI thread after the worker finishes updating the hardware.
                RefreshUnavailableTemperatureSensors();

                float? cpuTemp = cpuRead ? GetCurrentKnownTemperature(_cpuTempSensor) : null;
                float? gpuTemp = gpuRead ? GetCurrentKnownTemperature(_gpuTempSensor) : null;

                RecordHardwareHistory(cpuTemp, gpuTemp);
                UpdateTemperatures(cpuTemp, gpuTemp);
                UpdateTemperatureTrayCheckboxAvailability();
                UpdateAllTrayIcons(cpuTemp, gpuTemp);
                EvaluateTemperatureAlerts(cpuTemp, gpuTemp);
                UpdateOsd(cpuTemp, gpuTemp);
            }
            catch (Exception ex)
            {
                // Hardware read errors can be transient.
                Debug.WriteLine("TempTimer_Tick error: " + ex);
            }
            finally
            {
                _isRefreshingTemps = false;

                if (_temperatureTimerConfigured && !_isShutdownInitiated && !_resourcesDisposed &&
                    !TelemetryPaused && IsHandleCreated && !IsDisposed)
                {
                    try
                    {
                        _tempTimer.Start();
                    }
                    catch
                    {
                        // Timer may already be disposed during shutdown.
                    }
                }
            }
        }

        #endregion

        #region [ Timer / Temperature Refresh ]

        private void ShowWindow()
        {
            _explicitShowPending = true;
            bool restorationStarted = false;

            try
            {
                if (_dpiRestartPending)
                    return;

                restorationStarted = true;
                WindowState = FormWindowState.Normal;
                // Keep bounds tracking suspended until the form is visible again.
                // Windows can report a temporary position while displays resume.
                RestoreLastWindowBoundsWhenShown();
                PerformLayout();
                Show();

                if (_dpiRestartPending)
                    return;

                if (!_initialWindowDisplaySuppressed)
                    Update();

                RestoreInitialWindowDisplay();

                if (_dpiRestartPending)
                    return;

                BringToFront();
                Activate();
                UpdateTrayIcons();

                if (!HandleDeferredPawnIoPrompt())
                    return;
            }
            finally
            {
                if (restorationStarted)
                    _restoreLastWindowBoundsWhenShown = false;

                if (!_dpiRestartPending)
                    _explicitShowPending = false;
            }
        }

        private void RestoreInitialWindowDisplay()
        {
            if (!_initialWindowDisplaySuppressed || IsDisposed)
                return;

            ShowInTaskbar = true;

            if (_dpiRestartPending)
                return;

            PerformLayout();
            Update();
            Opacity = 1;
            _initialWindowDisplaySuppressed = false;
        }

        private void RememberNormalWindowBounds()
        {
            if (!Visible || _restoreLastWindowBoundsWhenShown || _dpiRestartPending ||
                WindowState != FormWindowState.Normal)
                return;

            Rectangle bounds = Bounds;
            if (bounds.Width > 0 && bounds.Height > 0 && IsWindowBoundsVisible(bounds))
                _lastNormalWindowBounds = bounds;
        }

        private void RestoreLastWindowBoundsWhenShown()
        {
            if (!_restoreLastWindowBoundsWhenShown)
                return;

            if (_lastNormalWindowBounds.HasValue && IsWindowBoundsVisible(_lastNormalWindowBounds.Value))
                Bounds = _lastNormalWindowBounds.Value;
            else
                CenterToScreen();
        }

        private void UpdateTrayIcons()
        {
            if (_isShutdownInitiated || _resourcesDisposed)
                return;

            bool cpuChecked = enableCpuTray != null && enableCpuTray.Checked;
            bool gpuChecked = enableGpuTray != null && enableGpuTray.Checked;
            bool combinedTray = singleIconTray != null && singleIconTray.Checked && cpuChecked && gpuChecked;

            if (cpuTrayIcon != null)
                cpuTrayIcon.Visible = cpuChecked;

            if (gpuTrayIcon != null)
                gpuTrayIcon.Visible = gpuChecked && !combinedTray;

            bool isHidden =
                !Visible ||
                WindowState == FormWindowState.Minimized ||
                (_initialWindowDisplaySuppressed && ShouldStartHidden);
            bool hasTemperatureTrayIcon =
                (cpuTrayIcon?.Visible == true && cpuTrayIcon.Icon != null) ||
                (gpuTrayIcon?.Visible == true && gpuTrayIcon.Icon != null);
            bool waitForInitialTemperatureTrayIcon =
                _initialWindowDisplaySuppressed &&
                !_initialHardwareInitializationCompleted &&
                (cpuChecked || gpuChecked);

            if (NotifyIcon != null)
            {
                NotifyIcon.Visible =
                    isHidden &&
                    _settingsLoaded &&
                    !hasTemperatureTrayIcon &&
                    !waitForInitialTemperatureTrayIcon;
            }
        }

        private void UpdateTemperatures(float? cpuTemp, float? gpuTemp)
        {
            bool useFahrenheit = tempsFahrenheit.Checked;
            string unit = TemperatureFormatHelper.GetUnit(useFahrenheit);

            if (cpuTemp.HasValue)
            {
                float temp = cpuTemp.Value;
                if (temp < _cpuMinTemp) _cpuMinTemp = temp;
                if (temp > _cpuMaxTemp) _cpuMaxTemp = temp;

                SetTextIfChanged(cpuTempCur, $"{TemperatureFormatHelper.GetDisplayTemp(temp, useFahrenheit):F0}{unit}");
                SetTextIfChanged(cpuTempMin, $"{TemperatureFormatHelper.GetDisplayTemp(_cpuMinTemp, useFahrenheit):F0}{unit}");
                SetTextIfChanged(cpuTempMax, $"{TemperatureFormatHelper.GetDisplayTemp(_cpuMaxTemp, useFahrenheit):F0}{unit}");
            }
            else
            {
                SetTextIfChanged(cpuTempCur, "N/A");
                SetTextIfChanged(cpuTempMin, "N/A");
                SetTextIfChanged(cpuTempMax, "N/A");
            }

            if (gpuTemp.HasValue)
            {
                float temp = gpuTemp.Value;
                if (temp < _gpuMinTemp) _gpuMinTemp = temp;
                if (temp > _gpuMaxTemp) _gpuMaxTemp = temp;

                SetTextIfChanged(gpuTempCur, $"{TemperatureFormatHelper.GetDisplayTemp(temp, useFahrenheit):F0}{unit}");
                SetTextIfChanged(gpuTempMin, $"{TemperatureFormatHelper.GetDisplayTemp(_gpuMinTemp, useFahrenheit):F0}{unit}");
                SetTextIfChanged(gpuTempMax, $"{TemperatureFormatHelper.GetDisplayTemp(_gpuMaxTemp, useFahrenheit):F0}{unit}");
            }
            else
            {
                SetTextIfChanged(gpuTempCur, "N/A");
                SetTextIfChanged(gpuTempMin, "N/A");
                SetTextIfChanged(gpuTempMax, "N/A");
            }

            UpdateLoadIndicators();
        }

        private void UpdateLoadIndicators()
        {
            _cpuLoadPercent = ClampLoadPercent(GetLoadValueForCard(_selectedCpuHardware, isCpu: true));
            _gpuLoadPercent = ClampLoadPercent(GetLoadValueForCard(_selectedGpuHardware, isCpu: false));

            UpdateLoadIndicator(cpuLoadValue, cpuLoadTrack, cpuLoadFill, _cpuLoadPercent);
            UpdateLoadIndicator(gpuLoadValue, gpuLoadTrack, gpuLoadFill, _gpuLoadPercent);
        }

        private void UpdateLoadIndicator(Label valueLabel, Panel track, Panel fill, float? loadPercent)
        {
            SetTextIfChanged(valueLabel, loadPercent.HasValue ? $"{loadPercent.Value:F0}%" : "N/A");
            Color fillColor = loadPercent.HasValue ? GetLoadColor(loadPercent.Value) : Color.Gray;
            if (fill.BackColor != fillColor)
                fill.BackColor = fillColor;
            UpdateLoadFill(track, fill, loadPercent);
        }

        private static float? ClampLoadPercent(float? value)
        {
            if (!value.HasValue || float.IsNaN(value.Value) || float.IsInfinity(value.Value))
                return null;

            return Math.Max(0f, Math.Min(100f, value.Value));
        }

        private static Color GetLoadColor(float percentage)
        {
            float clamped = float.IsNaN(percentage)
                ? 0f
                : Math.Max(0f, Math.Min(100f, percentage));
            float ratio = clamped / 100f;
            Color start = Color.LimeGreen;
            Color end = Color.Red;
            return Color.FromArgb(
                (int)Math.Round(start.R + ((end.R - start.R) * ratio), MidpointRounding.AwayFromZero),
                (int)Math.Round(start.G + ((end.G - start.G) * ratio), MidpointRounding.AwayFromZero),
                (int)Math.Round(start.B + ((end.B - start.B) * ratio), MidpointRounding.AwayFromZero));
        }

        private static float? GetLoadValueForCard(IHardware hardware, bool isCpu)
        {
            float? preferredValue = GetPreferredLoadValue(hardware, isCpu);
            if (preferredValue.HasValue)
                return preferredValue;

            return EnumerateSensorsRecursive(hardware)
                .FirstOrDefault(sensor => sensor.SensorType == SensorType.Load && sensor.Value.HasValue)
                ?.Value;
        }

        private static void UpdateLoadFill(Panel track, Panel fill, float? loadPercent)
        {
            int trackWidth = track.ClientSize.Width;
            int fillWidth = loadPercent.HasValue
                ? (int)Math.Round(trackWidth * loadPercent.Value / 100f, MidpointRounding.AwayFromZero)
                : 0;

            fill.Size = new Size(Math.Max(0, Math.Min(trackWidth, fillWidth)), track.ClientSize.Height);
        }

        private void LoadTrack_SizeChanged(object sender, EventArgs e)
        {
            if (sender == cpuLoadTrack)
                UpdateLoadFill(cpuLoadTrack, cpuLoadFill, _cpuLoadPercent);
            else if (sender == gpuLoadTrack)
                UpdateLoadFill(gpuLoadTrack, gpuLoadFill, _gpuLoadPercent);
        }

        private void EvaluateTemperatureAlerts(float? cpuTemp, float? gpuTemp)
        {
            if (!TemperatureAlertsEnabled)
            {
                ResetTemperatureAlertState();
                return;
            }

            UpdateHotTemperatureAlert(ref _cpuHotAlertRaised, "CPU", cpuTemp);
            UpdateHotTemperatureAlert(ref _gpuHotAlertRaised, "GPU", gpuTemp);
        }

        private void UpdateHotTemperatureAlert(ref bool alertRaised, string deviceName, float? temperature)
        {
            if (!temperature.HasValue || temperature.Value <= WarmTempMax)
            {
                alertRaised = false;
                return;
            }

            if (alertRaised)
                return;

            if (DateTime.UtcNow < _nextTemperatureAlertUtc)
                return;

            NotifyIcon alertIcon = GetVisibleTrayIconForAlert();
            if (alertIcon == null)
                return;

            bool useFahrenheit = UsesFahrenheit;
            string unit = TemperatureFormatHelper.GetUnit(useFahrenheit);
            float displayTemperature = TemperatureFormatHelper.GetDisplayTemp(temperature.Value, useFahrenheit);
            float displayThreshold = TemperatureFormatHelper.GetDisplayTemp(WarmTempMax, useFahrenheit);

            try
            {
                alertIcon.ShowBalloonTip(
                    5000,
                    $"TrayTemps: {deviceName} temperature is Hot",
                    $"{deviceName} is {displayTemperature:F0}{unit}. Hot threshold: {displayThreshold:F0}{unit}.",
                    ToolTipIcon.Warning);
                alertRaised = true;
                _nextTemperatureAlertUtc = DateTime.UtcNow + TemperatureAlertCooldown;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Temperature alert failed: " + ex);
            }
        }

        private void ResetTemperatureAlertState()
        {
            _cpuHotAlertRaised = false;
            _gpuHotAlertRaised = false;
            _nextTemperatureAlertUtc = DateTime.MinValue;
        }

        private NotifyIcon GetVisibleTrayIconForAlert()
        {
            if (cpuTrayIcon?.Visible == true)
                return cpuTrayIcon;

            if (gpuTrayIcon?.Visible == true)
                return gpuTrayIcon;

            if (NotifyIcon?.Visible == true)
                return NotifyIcon;

            return null;
        }

        private static void SetTextIfChanged(Control control, string text)
        {
            if (control.Text != text)
                control.Text = text;
        }

        private static void SetNotifyIconTextIfChanged(NotifyIcon icon, string text)
        {
            if (icon.Text != text)
                icon.Text = text;
        }

        private void UpdateAllTrayIcons(float? cpuTemp, float? gpuTemp)
        {
            RefreshTrayIconRenderSize();

            bool useFahrenheit = tempsFahrenheit.Checked;
            string unit = TemperatureFormatHelper.GetUnit(useFahrenheit);
            string cpuHover = cpuTemp.HasValue ? $"{TemperatureFormatHelper.GetDisplayTemp(cpuTemp.Value, useFahrenheit):F0}{unit}" : "N/A";
            string gpuHover = gpuTemp.HasValue ? $"{TemperatureFormatHelper.GetDisplayTemp(gpuTemp.Value, useFahrenheit):F0}{unit}" : "N/A";

            UpdateTrayBrushColor(_cpuBrush, GetTemperatureDisplayColor(cpuTemp, cpuColorValue.BackColor));
            UpdateTrayBrushColor(_gpuBrush, GetTemperatureDisplayColor(gpuTemp, gpuColorValue.BackColor));

            // ---------------------------------

            if (singleIconTray.Checked && enableCpuTray.Checked && enableGpuTray.Checked)
            {
                string cpuText = TemperatureFormatHelper.FormatTrayTemperature(cpuTemp, useFahrenheit);
                string gpuText = TemperatureFormatHelper.FormatTrayTemperature(gpuTemp, useFahrenheit);

                cpuTrayIcon.Visible = true;
                gpuTrayIcon.Visible = false;
                UpdateCombinedTrayIcon(
                    cpuTrayIcon,
                    cpuText,
                    gpuText);
                SetNotifyIconTextIfChanged(cpuTrayIcon, $"CPU: {cpuHover} | GPU: {gpuHover}");
                return;
            }

            string cpuTrayText = TemperatureFormatHelper.FormatTrayTemperature(cpuTemp, useFahrenheit);
            string gpuTrayText = TemperatureFormatHelper.FormatTrayTemperature(gpuTemp, useFahrenheit);
            string sharedReferenceText = TrayTextHelper.GetTrayReferenceText(
                enableCpuTray.Checked ? cpuTrayText : null,
                enableGpuTray.Checked ? gpuTrayText : null);

            UpdateNonCombinedTrayIcons(cpuTrayText, gpuTrayText, sharedReferenceText);

            if (enableCpuTray.Checked)
                SetNotifyIconTextIfChanged(cpuTrayIcon, $"CPU: {cpuHover}");

            if (enableGpuTray.Checked)
                SetNotifyIconTextIfChanged(gpuTrayIcon, $"GPU: {gpuHover}");

            if (!enableCpuTray.Checked && !enableGpuTray.Checked)
            {
                SetNotifyIconTextIfChanged(NotifyIcon, $"CPU: {cpuHover} | GPU: {gpuHover}");
            }
            else
            {
                SetNotifyIconTextIfChanged(NotifyIcon, AppName);
            }
        }

        private static void UpdateTrayBrushColor(SolidBrush brush, Color color)
        {
            if (brush != null && brush.Color.ToArgb() != color.ToArgb())
                brush.Color = color;
        }

        private void UpdateCombinedTrayIcon(NotifyIcon icon, string cpuText, string gpuText)
        {
            if (icon == null || _cpuBrush == null || _gpuBrush == null)
                return;

            bool showDeviceIdentityMarkers = ShowDeviceIdentityMarkers;
            string cacheKey = TrayIconCacheKeyHelper.GetCombinedTrayCacheKey(
                cpuText,
                gpuText,
                _cpuBrush.Color.ToArgb(),
                _gpuBrush.Color.ToArgb(),
                showDeviceIdentityMarkers,
                showDeviceIdentityMarkers ? cpuColorValue.BackColor.ToArgb() : 0,
                showDeviceIdentityMarkers ? gpuColorValue.BackColor.ToArgb() : 0);

            if (cacheKey == _lastCpuTempText)
                return;

            Icon newIcon = CreateCombinedTempIcon(
                cpuText,
                gpuText,
                showDeviceIdentityMarkers ? cpuColorValue.BackColor : (Color?)null,
                showDeviceIdentityMarkers ? gpuColorValue.BackColor : (Color?)null);

            ReplaceTrayIconImage(icon, newIcon);

            _lastCpuTempText = cacheKey;
        }

        private void UpdateNonCombinedTrayIcons(string cpuText, string gpuText, string referenceText)
        {
            bool cpuEnabled = enableCpuTray.Checked;
            bool gpuEnabled = enableGpuTray.Checked;
            bool showDeviceIdentityMarkers = ShowDeviceIdentityMarkers;

            if ((!cpuEnabled && !gpuEnabled) || _trayFont == null || _cpuBrush == null || _gpuBrush == null)
                return;

            string cpuCacheKey = cpuEnabled
                ? TrayIconCacheKeyHelper.GetSingleTrayCacheKey(
                    cpuText,
                    referenceText,
                    _cpuBrush.Color.ToArgb(),
                    showDeviceIdentityMarkers,
                    showDeviceIdentityMarkers ? cpuColorValue.BackColor.ToArgb() : 0)
                : null;
            string gpuCacheKey = gpuEnabled
                ? TrayIconCacheKeyHelper.GetSingleTrayCacheKey(
                    gpuText,
                    referenceText,
                    _gpuBrush.Color.ToArgb(),
                    showDeviceIdentityMarkers,
                    showDeviceIdentityMarkers ? gpuColorValue.BackColor.ToArgb() : 0)
                : null;
            bool cpuChanged = cpuEnabled && cpuCacheKey != _lastCpuTempText;
            bool gpuChanged = gpuEnabled && gpuCacheKey != _lastGpuTempText;

            if (!cpuChanged && !gpuChanged)
                return;

            // Both icons depend on the shared geometry, but a color-only change
            // must not rebuild the other icon when the geometry is unchanged.
            bool refreshTogether = cpuEnabled && gpuEnabled &&
                (_lastSharedTrayLayoutCpuText != cpuText || _lastSharedTrayLayoutGpuText != gpuText);
            Icon newCpuIcon = null;
            Icon newGpuIcon = null;

            try
            {
                TrayPathTextLayout sharedLayout = CreateSingleTrayTextLayout(cpuEnabled, gpuEnabled, cpuText, gpuText, referenceText);

                if (cpuEnabled && (refreshTogether || cpuChanged))
                    newCpuIcon = CreateTempIcon(
                        cpuText,
                        _cpuBrush,
                        sharedLayout,
                        showDeviceIdentityMarkers ? cpuColorValue.BackColor : (Color?)null);

                if (gpuEnabled && (refreshTogether || gpuChanged))
                    newGpuIcon = CreateTempIcon(
                        gpuText,
                        _gpuBrush,
                        sharedLayout,
                        showDeviceIdentityMarkers ? gpuColorValue.BackColor : (Color?)null);
                if (newCpuIcon != null)
                {
                    Icon icon = newCpuIcon;
                    newCpuIcon = null;
                    ReplaceTrayIconImage(cpuTrayIcon, icon);
                    _lastCpuTempText = cpuCacheKey;
                }

                if (newGpuIcon != null)
                {
                    Icon icon = newGpuIcon;
                    newGpuIcon = null;
                    ReplaceTrayIconImage(gpuTrayIcon, icon);
                    _lastGpuTempText = gpuCacheKey;
                }
                _lastSharedTrayLayoutCpuText = cpuEnabled ? cpuText : null;
                _lastSharedTrayLayoutGpuText = gpuEnabled ? gpuText : null;
            }
            finally
            {
                newCpuIcon?.Dispose();
                newGpuIcon?.Dispose();
            }
        }

        private string _lastSharedTrayLayoutCpuText, _lastSharedTrayLayoutGpuText;

        private TrayPathTextLayout CreateSingleTrayTextLayout(
            bool cpuEnabled,
            bool gpuEnabled,
            string cpuText,
            string gpuText,
            string referenceText)
        {
            int size = GetTrayIconPixelSize();
            float occupancy = Math.Max(0.3f, Math.Min(1f, GetSelectedIconSize() / 100f));
            var texts = new List<string>();

            if (cpuEnabled)
                texts.Add(cpuText);

            if (gpuEnabled)
                texts.Add(gpuText);

            float textHeight = size - (ShowDeviceIdentityMarkers ? GetDeviceIdentityLineReservedSpace(size) : 0f);

            return CreateTrayTextLayout(
                texts,
                referenceText,
                _trayFont,
                new RectangleF(0, 0, size, textHeight),
                size * occupancy,
                textHeight * occupancy,
                SingleTrayTextPadding,
                SingleTrayOutlineWidth);
        }

        private Icon CreateTempIcon(string text, SolidBrush brush, TrayPathTextLayout layout, Color? deviceMarkerColor)
        {
            int size = GetTrayIconPixelSize();

            using (var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;

                float textHeight = size - (deviceMarkerColor.HasValue ? GetDeviceIdentityLineReservedSpace(size) : 0f);
                var textTarget = new RectangleF(0, 0, size, textHeight);

                DrawTrayPathText(
                    g,
                    text,
                    _trayFont,
                    layout,
                    textTarget,
                    brush);

                if (deviceMarkerColor.HasValue)
                    DrawDeviceIdentityLine(g, new RectangleF(0, 0, size, size), deviceMarkerColor.Value, DeviceIdentityLineEdge.Bottom);

                return CreateOwnedIconFromBitmap(bmp);
            }
        }

        private int GetTrayIconPixelSize()
        {
            try
            {
                uint systemDpi = GetDpiForSystem();
                int dpiAwareSize = GetSystemMetricsForDpi(SmCxSmallIcon, systemDpi);
                if (dpiAwareSize > 0)
                    return dpiAwareSize;
            }
            catch (EntryPointNotFoundException)
            {
                // Windows versions before these DPI APIs use the fallback below.
            }

            int systemSmallIconSize = GetSystemMetrics(SmCxSmallIcon);
            if (systemSmallIconSize > 0)
                return systemSmallIconSize;

            return Math.Max(IconSize, (int)Math.Round(IconSize * _dpiScale));
        }

        private Color GetTemperatureDisplayColor(float? temperature, Color hardwareColor)
        {
            if (!colortempsEnable.Checked)
                return hardwareColor;

            return GetTemperatureStateColor(temperature);
        }

        private Color GetTemperatureStateColor(float? temperature)
        {
            if (!temperature.HasValue)
                return Color.Gray;

            if (temperature.Value < WarmTempMin)
                return NormalColor;

            return temperature.Value <= WarmTempMax ? WarningColor : CriticalColor;
        }

        private static float GetDeviceIdentityLineReservedSpace(int iconPixelSize)
        {
            float scale = iconPixelSize / (float)IconSize;
            float lineThickness = Math.Max(1f, scale);
            float lineGap = Math.Max(1f, scale);
            return lineThickness + lineGap;
        }

        private Icon CreateCombinedTempIcon(string cpuText, string gpuText, Color? cpuMarkerColor, Color? gpuMarkerColor)
        {
            int size = GetTrayIconPixelSize();

            using (var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp))
            using (var combinedFont = CreateCombinedTrayFont(size))
            {
                g.Clear(Color.Transparent);
                float occupancy = CombinedTrayTextOccupancy;

                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;

                float rowGap = Math.Max(1f, size * 0.04f);
                float rowHeight = (size - rowGap) / 2f;
                float lineReservedSpace = (cpuMarkerColor.HasValue || gpuMarkerColor.HasValue)
                    ? GetDeviceIdentityLineReservedSpace(size)
                    : 0f;
                bool useVerticalIdentityLines = lineReservedSpace > 0f && !UsesFahrenheit;
                float textRowHeight = useVerticalIdentityLines
                    ? rowHeight
                    : Math.Max(1f, rowHeight - lineReservedSpace);
                float textWidth = useVerticalIdentityLines
                    ? Math.Max(1f, size - lineReservedSpace)
                    : size;
                string referenceText = TrayTextHelper.GetTrayReferenceText(cpuText, gpuText);
                TrayTextLayout sharedLayout = CreateTrayTextLayout(
                    new[] { cpuText, gpuText },
                    referenceText,
                    combinedFont,
                    new RectangleF(0, 0, textWidth, textRowHeight),
                    textWidth * occupancy,
                    textRowHeight * occupancy,
                    CombinedTrayTextPadding,
                    CombinedTrayOutlineWidth,
                    CombinedTraySlotAdvanceFactor);

                DrawStableTrayText(
                    g,
                    cpuText,
                    combinedFont,
                    sharedLayout,
                    new RectangleF(useVerticalIdentityLines ? lineReservedSpace : 0f, useVerticalIdentityLines ? 0f : lineReservedSpace, textWidth, textRowHeight),
                    _cpuBrush);

                DrawStableTrayText(
                    g,
                    gpuText,
                    combinedFont,
                    sharedLayout,
                    new RectangleF(useVerticalIdentityLines ? lineReservedSpace : 0f, rowHeight + rowGap, textWidth, textRowHeight),
                    _gpuBrush);

                if (cpuMarkerColor.HasValue)
                    DrawDeviceIdentityLine(
                        g,
                        new RectangleF(0, 0, size, rowHeight),
                        cpuMarkerColor.Value,
                        useVerticalIdentityLines ? DeviceIdentityLineEdge.Left : DeviceIdentityLineEdge.Top);

                if (gpuMarkerColor.HasValue)
                    DrawDeviceIdentityLine(
                        g,
                        new RectangleF(0, rowHeight + rowGap, size, rowHeight),
                        gpuMarkerColor.Value,
                        useVerticalIdentityLines ? DeviceIdentityLineEdge.Left : DeviceIdentityLineEdge.Bottom);

                return CreateOwnedIconFromBitmap(bmp);
            }
        }

        private static Icon CreateOwnedIconFromBitmap(Bitmap bitmap)
        {
            IntPtr hIcon = IntPtr.Zero;

            try
            {
                hIcon = bitmap.GetHicon();
                return (Icon)Icon.FromHandle(hIcon).Clone();
            }
            finally
            {
                if (hIcon != IntPtr.Zero)
                    DestroyIcon(hIcon);
            }
        }

        private static void ReplaceTrayIconImage(NotifyIcon trayIcon, Icon newIcon)
        {
            Icon oldIcon = null;

            try
            {
                oldIcon = trayIcon.Icon;
                trayIcon.Icon = newIcon;
            }
            catch
            {
                newIcon?.Dispose();
                throw;
            }

            oldIcon?.Dispose();
        }

        private Font CreateCombinedTrayFont(int iconPixelSize)
        {
            float fontSize = Math.Max(IconSize, iconPixelSize) * 0.95f;
            return OsdFontHelper.CreatePixelFont(_trayFontFamily, fontSize);
        }

        private void DrawStableTrayText(
            Graphics g,
            string text,
            Font font,
            TrayTextLayout layout,
            RectangleF target,
            Brush brush)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;

            if (layout.Metrics.SlotWidth <= 0 || layout.Metrics.MaxHeight <= 0)
                return;

            float scale = layout.Scale;
            float textWidth = GetTrayGroupWidth(text.Length, layout.Metrics.SlotWidth, layout.SlotAdvance) * scale;
            float groupLeft = target.Left + (target.Width - textWidth) / 2f;
            float minLeft = target.Left + layout.Padding;
            float maxRight = target.Right - layout.Padding;

            if (groupLeft < minLeft)
                groupLeft = minLeft;

            if (groupLeft + textWidth > maxRight)
                groupLeft = maxRight - textWidth;

            for (int i = 0; i < text.Length; i++)
            {
                using (GraphicsPath glyphPath = CreateTrayTextPath(text[i].ToString(), font))
                {
                    RectangleF glyphBounds = glyphPath.GetBounds();
                    float slotLeft = groupLeft + (i * layout.SlotAdvance * scale);
                    float x = slotLeft + (layout.Metrics.SlotWidth * scale / 2f) - (glyphBounds.Width * scale / 2f) - (glyphBounds.X * scale);
                    float y = target.Top + (target.Height / 2f) - (glyphBounds.Height * scale / 2f) - (glyphBounds.Y * scale);

                    ClampTextTransformInsideTarget(glyphBounds, scale, target, layout.Padding, ref x, ref y);

                    GraphicsState state = g.Save();
                    g.TranslateTransform(x, y);
                    g.ScaleTransform(scale, scale);
                    DrawTrayGlyphOutline(g, glyphPath, scale, layout.OutlineWidth);
                    g.FillPath(brush, glyphPath);
                    g.Restore(state);
                }
            }
        }

        private void DrawTrayPathText(
            Graphics g,
            string text,
            Font font,
            TrayPathTextLayout layout,
            RectangleF target,
            Brush brush)
        {
            if (string.IsNullOrWhiteSpace(text) || layout.Scale <= 0)
                return;

            using (GraphicsPath textPath = CreateTrayTextPath(text, font))
            {
                RectangleF bounds = textPath.GetBounds();
                if (bounds.Width <= 0 || bounds.Height <= 0)
                    return;

                float scale = layout.Scale;
                float x = target.Left + (target.Width / 2f) - (bounds.Width * scale / 2f) - (bounds.X * scale);
                float y = target.Top + (target.Height / 2f) - (bounds.Height * scale / 2f) - (bounds.Y * scale);

                ClampTextTransformInsideTarget(bounds, scale, target, layout.Padding, ref x, ref y);

                GraphicsState state = g.Save();
                g.TranslateTransform(x, y);
                g.ScaleTransform(scale, scale);
                DrawTrayGlyphOutline(g, textPath, scale, layout.OutlineWidth);
                g.FillPath(brush, textPath);
                g.Restore(state);
            }
        }

        private static void DrawTrayGlyphOutline(Graphics g, GraphicsPath glyphPath, float scale, float outlineWidth)
        {
            float scaledOutlineWidth = outlineWidth / Math.Max(0.01f, scale);

            using (var pen = new Pen(Color.FromArgb(220, 0, 0, 0), scaledOutlineWidth))
            {
                pen.LineJoin = LineJoin.Round;
                g.DrawPath(pen, glyphPath);
            }
        }

        private enum DeviceIdentityLineEdge
        {
            Top,
            Bottom,
            Left,
            Right
        }

        private static void DrawDeviceIdentityLine(Graphics g, RectangleF target, Color color, DeviceIdentityLineEdge edge)
        {
            float scale = target.Width / IconSize;
            float lineThickness = Math.Max(1f, scale);
            float edgeInset = Math.Max(1f, scale);

            using (var brush = new SolidBrush(color))
            {
                switch (edge)
                {
                    case DeviceIdentityLineEdge.Top:
                        g.FillRectangle(brush, target.Left + edgeInset, target.Top, Math.Max(1f, target.Width - (edgeInset * 2f)), lineThickness);
                        break;

                    case DeviceIdentityLineEdge.Bottom:
                        g.FillRectangle(brush, target.Left + edgeInset, target.Bottom - lineThickness, Math.Max(1f, target.Width - (edgeInset * 2f)), lineThickness);
                        break;

                    case DeviceIdentityLineEdge.Left:
                        float leftLineHeight = Math.Min(target.Height, Math.Max(5f, 5f * scale));
                        g.FillRectangle(brush, target.Left, target.Top + ((target.Height - leftLineHeight) / 2f), lineThickness, leftLineHeight);
                        break;

                    case DeviceIdentityLineEdge.Right:
                        float rightLineHeight = Math.Min(target.Height, Math.Max(5f, 5f * scale));
                        g.FillRectangle(brush, target.Right - lineThickness, target.Top + ((target.Height - rightLineHeight) / 2f), lineThickness, rightLineHeight);
                        break;
                }
            }
        }

        private TrayPathTextLayout CreateTrayTextLayout(
            IEnumerable<string> texts,
            string referenceText,
            Font font,
            RectangleF target,
            float maxWidth,
            float maxHeight,
            float padding,
            float outlineWidth)
        {
            var textValues = (texts ?? Enumerable.Empty<string>())
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .ToList();

            if (!string.IsNullOrWhiteSpace(referenceText))
                textValues.Add(referenceText);

            if (textValues.Count == 0)
                return new TrayPathTextLayout(1f, padding, outlineWidth);

            float requiredWidth = 0f;
            float requiredHeight = 0f;

            foreach (string value in textValues)
            {
                using (GraphicsPath textPath = CreateTrayTextPath(value, font))
                {
                    RectangleF bounds = textPath.GetBounds();
                    requiredWidth = Math.Max(requiredWidth, bounds.Width);
                    requiredHeight = Math.Max(requiredHeight, bounds.Height);
                }
            }

            if (requiredWidth <= 0 || requiredHeight <= 0)
                return new TrayPathTextLayout(1f, padding, outlineWidth);

            float safePadding = Math.Max(padding, outlineWidth / 2f);
            float safeMaxWidth = Math.Max(1f, Math.Min(maxWidth, target.Width - (safePadding * 2f)));
            float safeMaxHeight = Math.Max(1f, Math.Min(maxHeight, target.Height - (safePadding * 2f)));
            float scale = Math.Min(1f, Math.Min(safeMaxWidth / requiredWidth, safeMaxHeight / requiredHeight));

            return new TrayPathTextLayout(scale, safePadding, outlineWidth);
        }

        private TrayTextLayout CreateTrayTextLayout(
            IEnumerable<string> texts,
            string referenceText,
            Font font,
            RectangleF target,
            float maxWidth,
            float maxHeight,
            float padding,
            float outlineWidth,
            float slotAdvanceFactor)
        {
            string[] textValues = (texts ?? Enumerable.Empty<string>())
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .ToArray();
            TrayGlyphMetrics metrics = GetTrayGlyphMetrics(textValues, font);

            if (metrics.SlotWidth <= 0 || metrics.MaxHeight <= 0)
                return new TrayTextLayout(metrics, 0f, 1f, padding, outlineWidth);

            int referenceSlots = Math.Max(
                referenceText?.Length ?? 0,
                textValues.Length > 0 ? textValues.Max(value => value.Length) : 0);
            float slotAdvance = GetTraySlotAdvance(metrics.SlotWidth, slotAdvanceFactor);
            float safePadding = Math.Max(padding, outlineWidth / 2f);
            float safeMaxWidth = Math.Max(1f, Math.Min(maxWidth, target.Width - (safePadding * 2f)));
            float safeMaxHeight = Math.Max(1f, Math.Min(maxHeight, target.Height - (safePadding * 2f)));
            float referenceWidth = GetTrayGroupWidth(referenceSlots, metrics.SlotWidth, slotAdvance);
            float scale = referenceWidth <= 0f
                ? 1f
                : Math.Min(1f, Math.Min(safeMaxWidth / referenceWidth, safeMaxHeight / metrics.MaxHeight));

            return new TrayTextLayout(metrics, slotAdvance, scale, safePadding, outlineWidth);
        }

        private TrayGlyphMetrics GetTrayGlyphMetrics(IEnumerable<string> texts, Font font)
        {
            string charSet = GetTrayMetricCharacters(texts);
            string cacheKey = GetTrayGlyphMetricsCacheKey(charSet, font);

            if (_trayGlyphMetricsCache.TryGetValue(cacheKey, out TrayGlyphMetrics cached))
                return cached;

            float maxWidth = 0f;
            float maxHeight = 0f;

            foreach (char c in charSet)
            {
                using (GraphicsPath glyphPath = CreateTrayTextPath(c.ToString(), font))
                {
                    RectangleF bounds = glyphPath.GetBounds();
                    maxWidth = Math.Max(maxWidth, bounds.Width);
                    maxHeight = Math.Max(maxHeight, bounds.Height);
                }
            }

            var metrics = new TrayGlyphMetrics(maxWidth, maxHeight);
            _trayGlyphMetricsCache[cacheKey] = metrics;
            return metrics;
        }

        private static string GetTrayMetricCharacters(IEnumerable<string> texts)
        {
            var chars = new HashSet<char>("0123456789");

            foreach (string text in texts ?? Enumerable.Empty<string>())
            {
                foreach (char c in text ?? string.Empty)
                {
                    if (!char.IsDigit(c))
                        chars.Add(c);
                }
            }

            return new string(chars.OrderBy(c => c).ToArray());
        }

        private string GetTrayGlyphMetricsCacheKey(string charSet, Font font)
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "{0}|{1}|{2:F2}|{3}",
                font.FontFamily.Name,
                (int)font.Style,
                font.Size,
                charSet);
        }

        private static float GetTraySlotAdvance(float slotWidth, float factor)
        {
            return slotWidth * factor;
        }

        private static float GetTrayGroupWidth(int slots, float slotWidth, float slotAdvance)
        {
            if (slots <= 0)
                return 0f;

            return slotWidth + ((slots - 1) * slotAdvance);
        }

        private struct TrayGlyphMetrics
        {
            public TrayGlyphMetrics(float slotWidth, float maxHeight)
            {
                SlotWidth = slotWidth;
                MaxHeight = maxHeight;
            }

            public float SlotWidth { get; }
            public float MaxHeight { get; }
        }

        private struct TrayTextLayout
        {
            public TrayTextLayout(TrayGlyphMetrics metrics, float slotAdvance, float scale, float padding, float outlineWidth)
            {
                Metrics = metrics;
                SlotAdvance = slotAdvance;
                Scale = scale;
                Padding = padding;
                OutlineWidth = outlineWidth;
            }

            public TrayGlyphMetrics Metrics { get; }
            public float SlotAdvance { get; }
            public float Scale { get; }
            public float Padding { get; }
            public float OutlineWidth { get; }
        }

        private struct TrayPathTextLayout
        {
            public TrayPathTextLayout(float scale, float padding, float outlineWidth)
            {
                Scale = scale;
                Padding = padding;
                OutlineWidth = outlineWidth;
            }

            public float Scale { get; }
            public float Padding { get; }
            public float OutlineWidth { get; }
        }

        private GraphicsPath CreateTrayTextPath(string text, Font font)
        {
            var path = new GraphicsPath();
            try
            {
                using (StringFormat format = StringFormat.GenericTypographic)
                    path.AddString(text, font.FontFamily, (int)font.Style, font.Size, Point.Empty, format);
                return path;
            }
            catch
            {
                path.Dispose();
                throw;
            }
        }

        private static void ClampTextTransformInsideTarget(RectangleF textBounds, float scale, RectangleF target, float padding, ref float x, ref float y)
        {
            float left = x + textBounds.Left * scale;
            float right = x + textBounds.Right * scale;
            float top = y + textBounds.Top * scale;
            float bottom = y + textBounds.Bottom * scale;

            float minX = target.Left + padding;
            float maxX = target.Right - padding;
            float minY = target.Top + padding;
            float maxY = target.Bottom - padding;

            if (left < minX)
                x += minX - left;

            if (right > maxX)
                x -= right - maxX;

            if (top < minY)
                y += minY - top;

            if (bottom > maxY)
                y -= bottom - maxY;
        }

        private void CacheDisplaySettings()
        {
            _trayFontFamily = fontFamilyValue.Text.Trim();
            if (string.IsNullOrWhiteSpace(_trayFontFamily))
                _trayFontFamily = OsdFontHelper.DefaultFamily;

            int iconPixelSize = GetTrayIconPixelSize();
            _lastTrayIconPixelSize = iconPixelSize;
            float calculatedFontSize = iconPixelSize;

            _trayFont?.Dispose();
            _trayFont = OsdFontHelper.CreatePixelFont(_trayFontFamily, calculatedFontSize);
            _trayGlyphMetricsCache.Clear();

            _cpuBrush?.Dispose();
            _cpuBrush = new SolidBrush(cpuColorValue.BackColor);

            _gpuBrush?.Dispose();
            _gpuBrush = new SolidBrush(gpuColorValue.BackColor);
        }

        private void RefreshTrayIconRenderSize()
        {
            int iconPixelSize = GetTrayIconPixelSize();
            if (_lastTrayIconPixelSize == iconPixelSize)
                return;

            CacheDisplaySettings();
            ResetTrayCache();
        }

        #endregion

        #region [ Settings Load / Save ]

        private void SetDefaultControlValues()
        {
            lightModeSwitch.Checked = false;
            tempsFahrenheit.Checked = false;
            minimizeOnStart.Checked = false;
            enableCpuTray.Checked = false;
            enableGpuTray.Checked = false;
            singleIconTray.Checked = false;
            colortempsEnable.Checked = false;
            _historySettings = new HistorySettings();
            _history.Clear();
            _osdConfiguration = OsdConfiguration.CreateAppDefault();
            osdEnable.Checked = _osdConfiguration.Enabled;
            osdSettings.Enabled = osdEnable.Checked;
            _fpsLimiterConfiguration = new FpsLimiterConfiguration();
            SyncFpsLimiterControls();

            _desiredEnableCpuTray = false;
            _desiredEnableGpuTray = false;
            _desiredSingleIconTray = false;
            _desiredColorTempsEnabled = false;
            _startMinimizedWithAdminRights = true;
            UpdateMinimizeOnStartLabel();
            ShowTemperatureColorCorners = true;
            TemperatureAlertsEnabled = false;

            SelectRefreshInterval(DefaultRefreshIntervalSeconds);
            SelectIconSize(DefaultIconSizePercent);

            cpuColorValue.BackColor = Color.Aqua;
            gpuColorValue.BackColor = Color.Gold;

            if (fontFamilyValue.Items.Count > 0)
                SelectFontFamily(OsdFontHelper.DefaultFamily, 0);

            WarmTempMin = 60;
            WarmTempMax = 80;

            NormalColor = Color.FromArgb(240, 240, 255);
            WarningColor = Color.Yellow;
            CriticalColor = Color.Red;

            UpdateCombinedTrayCheckboxAvailability();
            UpdateTemperatureColorsCheckboxAvailability();

        }

        public void SaveSettings()
        {
            if (this.InvokeRequired)
            {
                this.Invoke(new Action(SaveSettings));
                return;
            }

            try
            {
                HardwareDialogStateHelper.CaptureOpenHardwareDialogBounds(
                    _openHardwareDialogs,
                    bounds => _savedHardwareDialogBounds = bounds);

                bool isInstalled = IsInstalledAppPresent();
                bool hasStartupTask = isInstalled && IsStartupEntryPresent();

                var settings = new AppSettings
                {
                    // Autostart is retained for backward-compatible readers; it now
                    // correctly represents the scheduled task rather than install state.
                    Autostart = hasStartupTask,
                    LightMode = lightModeSwitch.Checked,
                    TempsFahrenheit = tempsFahrenheit.Checked,
                    SingleIconTray = _desiredSingleIconTray,
                    CpuTrayIcon = _desiredEnableCpuTray,
                    GpuTrayIcon = _desiredEnableGpuTray,
                    TempBasedIconColor = _desiredColorTempsEnabled,
                    TemperatureAlertsEnabled = TemperatureAlertsEnabled,
                    ShowTemperatureColorCorners = ShowTemperatureColorCorners,
                    UpdateInterval = GetSelectedRefreshInterval(),
                    MinWarmTemp = WarmTempMin,
                    MaxWarmTemp = WarmTempMax,
                    NormalTempColor = NormalColor.ToArgb(),
                    WarmTempColor = WarningColor.ToArgb(),
                    HotTempColor = CriticalColor.ToArgb(),
                    FontFamily = fontFamilyValue.SelectedIndex,
                    TrayFontFamily = fontFamilyValue.Text,
                    CpuColor = cpuColorValue.BackColor.ToArgb(),
                    GpuColor = gpuColorValue.BackColor.ToArgb(),
                    IconSize = GetSelectedIconSize(),
                    CpuIndex = cpuIndexSelect.SelectedIndex,
                    GpuIndex = gpuIndexSelect.SelectedIndex,
                    CpuIdentifier = _selectedCpuIdentifier,
                    GpuIdentifier = _selectedGpuIdentifier,
                    CpuTemperatureSensorIdentifier = GetSelectedTemperatureSensorIdentifier(cpuTempSensorSelect),
                    GpuTemperatureSensorIdentifier = GetSelectedTemperatureSensorIdentifier(gpuTempSensorSelect),
                    InstallFolder = InstallPath,
                    StartMinimizedToTray = minimizeOnStart.Checked,
                    StartMinimizedWithAdminRights = _startMinimizedWithAdminRights,
                    Osd = CaptureOsdConfiguration(),
                    FpsLimiter = _fpsLimiterConfiguration.Clone(),
                    History = _historySettings.Clone(),
                    ScaleFactor = _windowBoundsScaleFactorOverride ?? _dpiScale
                };

                Rectangle? windowBounds = Visible && WindowState == FormWindowState.Normal && IsWindowBoundsVisible(Bounds)
                    ? Bounds
                    : _lastNormalWindowBounds;

                if (windowBounds.HasValue)
                {
                    Rectangle bounds = windowBounds.Value;
                    settings.WindowWidth = bounds.Width;
                    settings.WindowHeight = bounds.Height;
                    settings.WindowX = bounds.X;
                    settings.WindowY = bounds.Y;
                }

                if (_savedHardwareDialogBounds.HasValue)
                {
                    Rectangle bounds = _savedHardwareDialogBounds.Value;
                    settings.HardwareDialogWidth = bounds.Width;
                    settings.HardwareDialogHeight = bounds.Height;
                    settings.HardwareDialogX = bounds.X;
                    settings.HardwareDialogY = bounds.Y;
                }

                SettingsFileHelper.WriteSettings(SettingsFilePath, settings);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Eroare critica la salvarea setarilor:\n{ex.Message}", "Save Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void LoadSettings()
        {
            try
            {
                if (!SettingsFileHelper.HasSettingsFile(SettingsFilePath))
                {
                    CenterToScreen();
                    SetDefaultControlValues();
                    _settingsLoaded = true;
                    return;
                }

                string json = SettingsFileHelper.ReadSettingsJson(SettingsFilePath);
                var settings = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json);

                if (settings == null)
                {
                    SetDefaultControlValues();
                    CenterToScreen();
                    return;
                }

                ApplySavedWindowBounds(settings);

                _savedHardwareDialogBounds = GetSavedHardwareDialogBounds(settings);

                ApplyLoadedBasicControlSettings(settings);
                ApplyLoadedVisualAndThresholdSettings(settings);
                ApplyLoadedSelectionAndInstallSettings(settings);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to load settings: {ex.Message}");
                SetDefaultControlValues();
                CenterToScreen();
            }
            finally
            {
                ApplyPostLoadUiSync();
            }
        }

        private void ApplySavedWindowBounds(AppSettings settings)
        {
            if (settings.WindowWidth > 0 && settings.WindowHeight > 0)
            {
                Rectangle savedBounds = new Rectangle(
                    settings.WindowX,
                    settings.WindowY,
                    settings.WindowWidth,
                    settings.WindowHeight);
                bool restoreSavedLocation = settings.WindowX != -1 && IsWindowBoundsVisible(savedBounds);

                if (restoreSavedLocation)
                {
                    Location = new Point(settings.WindowX, settings.WindowY);
                    RefreshCurrentDpiScale(new Point(
                        settings.WindowX + Math.Max(1, settings.WindowWidth / 2),
                        settings.WindowY + Math.Max(1, settings.WindowHeight / 2)));
                }

                double boundsScale = 1d;
                if (settings.ScaleFactor > 0f &&
                    !float.IsNaN(settings.ScaleFactor) &&
                    !float.IsInfinity(settings.ScaleFactor))
                {
                    double detectedScale = _dpiScale / (double)settings.ScaleFactor;
                    if (detectedScale > 0d &&
                        !double.IsNaN(detectedScale) &&
                        !double.IsInfinity(detectedScale))
                    {
                        boundsScale = detectedScale;
                    }
                }

                int maximumWidth = MaximumSize.Width > 0 ? MaximumSize.Width : int.MaxValue;
                int maximumHeight = MaximumSize.Height > 0 ? MaximumSize.Height : int.MaxValue;
                int width = (int)Math.Max(
                    MinimumSize.Width,
                    Math.Min(maximumWidth, Math.Round(settings.WindowWidth * boundsScale)));
                int height = (int)Math.Max(
                    MinimumSize.Height,
                    Math.Min(maximumHeight, Math.Round(settings.WindowHeight * boundsScale)));

                Size = new Size(width, height);

                if (!restoreSavedLocation)
                    CenterToScreen();
            }
            else
            {
                CenterToScreen();
            }
        }

        private void ClampInitialBoundsToWorkingArea()
        {
            Rectangle workingArea = Screen.FromRectangle(Bounds).WorkingArea;
            if (workingArea.Width <= 0 || workingArea.Height <= 0)
                return;

            int width = Math.Max(MinimumSize.Width, Math.Min(Width, workingArea.Width));
            int height = Math.Max(MinimumSize.Height, Math.Min(Height, workingArea.Height));
            int left = width >= workingArea.Width
                ? workingArea.Left
                : Math.Max(workingArea.Left, Math.Min(Left, workingArea.Right - width));
            int top = height >= workingArea.Height
                ? workingArea.Top
                : Math.Max(workingArea.Top, Math.Min(Top, workingArea.Bottom - height));

            Bounds = new Rectangle(left, top, width, height);
        }

        private void ApplyLoadedBasicControlSettings(AppSettings settings)
        {
            lightModeSwitch.Checked = settings.LightMode;
            tempsFahrenheit.Checked = settings.TempsFahrenheit;
            minimizeOnStart.Checked = settings.StartMinimizedToTray;
            _startMinimizedWithAdminRights = settings.StartMinimizedWithAdminRights;
            UpdateMinimizeOnStartLabel();
            singleIconTray.Checked = settings.SingleIconTray;
            enableCpuTray.Checked = settings.CpuTrayIcon;
            enableGpuTray.Checked = settings.GpuTrayIcon;
            colortempsEnable.Checked = settings.TempBasedIconColor;
            TemperatureAlertsEnabled = settings.TemperatureAlertsEnabled;
            ShowTemperatureColorCorners = settings.ShowTemperatureColorCorners;
            _fpsLimiterConfiguration = FpsLimiterConfiguration.Normalize(settings.FpsLimiter);
            SyncFpsLimiterControls();
            _historySettings = HistorySettings.Normalize(settings.History);
            _osdConfiguration = NormalizeOsdConfiguration(settings.Osd);
            osdEnable.Checked = _osdConfiguration.Enabled;
            osdSettings.Enabled = osdEnable.Checked;

            _desiredEnableCpuTray = enableCpuTray.Checked;
            _desiredEnableGpuTray = enableGpuTray.Checked;
            _desiredSingleIconTray = singleIconTray.Checked;
            _desiredColorTempsEnabled = colortempsEnable.Checked;

            SelectRefreshInterval(settings.UpdateInterval);
            SelectIconSize(settings.IconSize);
        }

        private void ApplyLoadedVisualAndThresholdSettings(AppSettings settings)
        {
            if (fontFamilyValue.Items.Count > 0)
                SelectFontFamily(settings.TrayFontFamily, settings.FontFamily);

            cpuColorValue.BackColor = ValueHelper.LoadColorOrDefault(settings.CpuColor, Color.Aqua);
            gpuColorValue.BackColor = ValueHelper.LoadColorOrDefault(settings.GpuColor, Color.Gold);

            WarmTempMin = ValueHelper.ClampInt(settings.MinWarmTemp, 0, 230);
            WarmTempMax = ValueHelper.ClampInt(settings.MaxWarmTemp, WarmTempMin, 230);

            NormalColor = ValueHelper.LoadColorOrDefault(settings.NormalTempColor, Color.FromArgb(240, 240, 255));
            WarningColor = ValueHelper.LoadColorOrDefault(settings.WarmTempColor, Color.Yellow);
            CriticalColor = ValueHelper.LoadColorOrDefault(settings.HotTempColor, Color.Red);
        }

        private void ApplyLoadedSelectionAndInstallSettings(AppSettings settings)
        {
            _savedCpuIndex = Math.Max(0, settings.CpuIndex);
            _savedGpuIndex = Math.Max(0, settings.GpuIndex);
            _savedCpuIdentifier = settings.CpuIdentifier;
            _savedGpuIdentifier = settings.GpuIdentifier;
            _savedCpuTemperatureSensorIdentifier = settings.CpuTemperatureSensorIdentifier;
            _savedGpuTemperatureSensorIdentifier = settings.GpuTemperatureSensorIdentifier;

            InstallPath = settings.InstallFolder;
        }

        private void ApplyPostLoadUiSync()
        {
            UpdateCombinedTrayCheckboxAvailability();
            UpdateTemperatureColorsCheckboxAvailability();
            SingleIconTray_CheckedChanged(this, EventArgs.Empty);
            ColortempsEnable_CheckedChanged(this, EventArgs.Empty);
            ApplyTheme();
            UpdateAutostartCheckboxStateAndText();
            _settingsLoaded = true;
            ApplyOsdHotkeyRegistration(showError: false);
            SynchronizeFrameCapture();

            // During initial startup, wait until MainForm_Load has resolved whether
            // the main window should be shown or hidden before creating the OSD.
            if (!_initialWindowDisplaySuppressed)
                UpdateOsd(GetCurrentKnownTemperature(_cpuTempSensor), GetCurrentKnownTemperature(_gpuTempSensor));
        }

        private void PopulateFontFamilyOptions()
        {
            fontFamilyValue.Items.Clear();
            fontFamilyValue.Items.AddRange(OsdFontHelper.GetAvailableFamilyNames());
        }

        private void SelectFontFamily(string familyName, int fallbackIndex)
        {
            familyName = OsdFontHelper.NormalizeFamilyName(familyName);

            if (!string.IsNullOrWhiteSpace(familyName))
            {
                for (int i = 0; i < fontFamilyValue.Items.Count; i++)
                {
                    if (string.Equals(fontFamilyValue.Items[i].ToString(), familyName, StringComparison.OrdinalIgnoreCase))
                    {
                        fontFamilyValue.SelectedIndex = i;
                        return;
                    }
                }
            }

            fontFamilyValue.SelectedIndex = ValueHelper.ClampInt(fallbackIndex, 0, fontFamilyValue.Items.Count - 1);
        }

        private static bool IsWindowBoundsVisible(Rectangle bounds)
        {
            foreach (Screen screen in Screen.AllScreens)
            {
                if (screen.WorkingArea.IntersectsWith(bounds))
                    return true;
            }

            return false;
        }

        private static Rectangle? GetSavedHardwareDialogBounds(AppSettings settings)
        {
            if (settings.HardwareDialogWidth <= 0 || settings.HardwareDialogHeight <= 0)
                return null;

            int width = Math.Max(HardwareDialogMinimumSize.Width, settings.HardwareDialogWidth);
            int height = Math.Max(HardwareDialogMinimumSize.Height, settings.HardwareDialogHeight);
            var bounds = new Rectangle(settings.HardwareDialogX, settings.HardwareDialogY, width, height);

            if (settings.HardwareDialogX == -1 || !IsWindowBoundsVisible(bounds))
                return null;

            return bounds;
        }

        private void RegisterHardwareDialog(HardwareDetailsDialog dialog)
        {
            HardwareDialogStateHelper.RegisterHardwareDialog(
                dialog,
                _openHardwareDialogs,
                _savedHardwareDialogBounds,
                HardwareDialogMinimumSize,
                IsLightModeEnabled,
                HardwareDialog_BoundsChanged,
                HardwareDialog_FormClosed,
                IsWindowBoundsVisible);
        }

        private void UnregisterHardwareDialog(HardwareDetailsDialog dialog)
        {
            _gpuDisplayReports.Remove(dialog);
            HardwareDialogStateHelper.UnregisterHardwareDialog(
                dialog,
                _openHardwareDialogs,
                HardwareDialog_BoundsChanged,
                HardwareDialog_FormClosed);
        }

        private void HardwareDialog_BoundsChanged(object sender, EventArgs e)
        {
            if (sender is Form dialog)
                HardwareDialogStateHelper.RememberHardwareDialogBounds(
                    dialog,
                    bounds => _savedHardwareDialogBounds = bounds);
        }

        private void HardwareDialog_FormClosed(object sender, FormClosedEventArgs e)
        {
            if (!(sender is HardwareDetailsDialog dialog))
                return;

            HardwareDialogStateHelper.RememberHardwareDialogBounds(
                dialog,
                bounds => _savedHardwareDialogBounds = bounds);
            UnregisterHardwareDialog(dialog);

            if (!_isShutdownInitiated && !_resourcesDisposed)
                SaveSettings();
        }

        private void ApplyTheme()
        {
            ThemePalette theme = ThemePalette.Create(IsLightModeEnabled);

            ApplyThemeToMainContainers(theme);
            ApplyThemeToLabels(theme);
            ApplyThemeToCheckboxes(theme);
            ApplyThemeToInputsAndButtons(theme);
            ApplyThemeToMenus(theme);
            ApplyThemeInvalidation();
            ApplyThemeExitButtonHoverOverrides();

            if (resizeGrip != null && !resizeGrip.IsDisposed)
                resizeGrip.LightTheme = IsLightModeEnabled;
        }

        private void ApplyThemeToMainContainers(ThemePalette theme)
        {
            Color subtleSeparator = Color.FromArgb(
                (theme.SurfaceBack.R + theme.Border.R) / 2,
                (theme.SurfaceBack.G + theme.Border.G) / 2,
                (theme.SurfaceBack.B + theme.Border.B) / 2);
            Color loadTrackColor = Color.FromArgb(
                ((theme.PageBack.R * 3) + theme.Border.R) / 4,
                ((theme.PageBack.G * 3) + theme.Border.G) / 4,
                ((theme.PageBack.B * 3) + theme.Border.B) / 4);

            BackColor = theme.WindowBack;
            ForeColor = theme.Text;

            ApplyBackColor(theme.PageBack, panelWrapper, homePage, settingsPage, aboutPage, tempsWrapper);
            ApplyBackColor(theme.SurfaceBack,
                mainComponentsPanel,
                cpuPanel,
                gpuPanel,
                generalSettingsPanel,
                traySettingsPanel,
                appAboutExtra,
                refreshPanel,
                fontFamilyPanel,
                cpuColorPanel,
                gpuColorPanel,
                iconsizePanel,
                colortempsPanel);
            ApplyBackColor(theme.SurfaceBack, osdPanel, fpsLimiterPanel);
            ApplyBackColor(subtleSeparator, cpuLoadSeparator, gpuLoadSeparator);
            mainComponentsPanel.Invalidate();
            generalSettingsPanel.Invalidate();
            traySettingsPanel.Invalidate();
            ApplyBackColor(loadTrackColor, cpuLoadTrack, gpuLoadTrack);
            ApplyBackColor(theme.NavBack, mainMenu, AppDataPnl);
            ApplyBackColor(theme.Accent, divider1, divider2, divider3, sidepanelHome, sidepanelSettings, sidepanelAbout);
        }

        private void TableRows_Layout(object sender, LayoutEventArgs e)
        {
            ((TableLayoutPanel)sender).Invalidate();
        }

        private void TableRows_Paint(object sender, PaintEventArgs e)
        {
            var table = (TableLayoutPanel)sender;
            Rectangle area = table.DisplayRectangle;
            int[] heights = table.GetRowHeights();
            int thickness = Math.Max(1, (int)Math.Round(table.DeviceDpi / 96f));
            int y = area.Top;

            using (var brush = new SolidBrush(cpuLoadSeparator.BackColor))
            {
                for (int row = 0; row < heights.Length - 1; row++)
                {
                    y += heights[row];
                    e.Graphics.FillRectangle(brush, area.Left, y - thickness, area.Width, thickness);
                }
            }
        }

        private void ApplyThemeToLabels(ThemePalette theme)
        {
            foreach (Label label in MainFormShadowHelper.FindControls<Label>(this))
            {
                if (label != appAboutExtra &&
                    label != homeIconLabel &&
                    label != settingsIconLabel &&
                    label != aboutIconLabel)
                    label.BackColor = label.Parent?.BackColor ?? theme.PageBack;

                label.ForeColor = theme.Text;
            }

            appAboutExtra.BackColor = theme.SurfaceBack;

            ApplyForeColor(theme.TitleText,
                appTitle,
                mainComponentsTitle,
                sysmonTitle,
                tempTitle,
                settingsTitle,
                genSettings,
                traySettingsLabel,
                aboutTitle,
                appTitleAbout);

            ApplyForeColor(theme.MutedText,
                componentType,
                componentModel,
                indexLabel,
                compCpuLabel,
                compGpuLabel,
                compRamLabel,
                CompStorageLabel,
                CompMotherboardLabel,
                cpuTempLabel,
                gpuTempLabel,
                cpuTempCurLabel,
                cpuTempMinLabel,
                cpuTempMaxLabel,
                gpuTempCurLabel,
                gpuTempMinLabel,
                gpuTempMaxLabel,
                cpuLoadLabel,
                gpuLoadLabel,
                appAboutExtra,
                appVersion);

            ApplyForeColor(theme.Text,
                cpuModel,
                gpuModel,
                ramDetails,
                storageDetails,
                motherboardDetails,
                cpuName,
                gpuName,
                cpuLoadValue,
                gpuLoadValue,
                refreshLabel,
                fontFamilyLabel,
                cpuColorLabel,
                gpuColorLabel,
                iconsizeLabel);

            ApplyForeColor(theme.CurrentTemp, cpuTempCur, gpuTempCur);
            ApplyForeColor(theme.Success, cpuTempMin, gpuTempMin);
            ApplyForeColor(theme.Danger, cpuTempMax, gpuTempMax);
            githubLink.ForeColor = theme.Link;
        }

        private void ApplyThemeToCheckboxes(ThemePalette theme)
        {
            foreach (CheckBox checkBox in MainFormShadowHelper.FindControls<CheckBox>(this))
            {
                checkBox.BackColor = checkBox.Parent?.BackColor ?? theme.SurfaceBack;
                checkBox.ForeColor = theme.Text;
                checkBox.UseVisualStyleBackColor = false;
            }
        }

        private void ApplyThemeToInputsAndButtons(ThemePalette theme)
        {
            ApplyComboBoxTheme(theme, refreshValue, iconsizeValue, fontFamilyValue);
            ApplyNavButtonTheme(theme, homeBtn, settingsBtn, aboutBtn);
            ApplyNavSelectionColors(mainTabControl.SelectedIndex, theme.NavSelected, theme.NavBack);
            ApplyComponentButtonTheme(theme, cpuConfigButton, gpuConfigButton, historyButton);
            historyButton.BackColor = temperatureHeader.BackColor;
            historyButton.FlatAppearance.BorderColor = temperatureHeader.BackColor;
            ApplyWindowButtonTheme(theme, minimizeBtn);
            ApplyWindowButtonTheme(theme, exitBtn);
            ApplyAccentButtonTheme(theme, colortempsConfig);
            ApplyAccentButtonTheme(theme, osdSettings);
            ApplyAccentButtonTheme(theme, fpsLimiterSettings);
            ApplyColorButtonTheme(theme, cpuColorValue, gpuColorValue);
        }

        private void ApplyThemeToMenus(ThemePalette theme)
        {
            contextMenuStrip.BackColor = theme.SurfaceBack;
            contextMenuStrip.ForeColor = theme.Text;
            contextMenuStrip.Renderer = new ToolStripProfessionalRenderer(new TrayMenuColorTable(theme));
            ConfigureTrayDisplayDropDown(theme);
            ApplyTrayMenuTheme(theme, ShowForm, trayDisplayMenu, openSettingsTray);
            ApplyTrayMenuTheme(theme,
                trayCpuEnabledMenu,
                trayGpuEnabledMenu,
                trayCombinedMenu,
                trayFahrenheitMenu,
                trayTemperatureColorsMenu,
                trayConfigureColorsMenu);
            SettingsTray.BackColor = theme.SurfaceBack;
            SettingsTray.ForeColor = theme.Danger;
            SettingsTray.Font = contextMenuStrip.Font;
        }

        private void ConfigureTrayDisplayDropDown(ThemePalette theme)
        {
            if (!(trayDisplayMenu.DropDown is ToolStripDropDownMenu dropDown))
                return;

            dropDown.BackColor = theme.SurfaceBack;
            dropDown.ForeColor = theme.Text;
            dropDown.Font = contextMenuStrip.Font;
            dropDown.Renderer = contextMenuStrip.Renderer;
            dropDown.ShowImageMargin = false;
            dropDown.ShowCheckMargin = true;
        }

        private void ApplyTrayMenuTheme(ThemePalette theme, params ToolStripMenuItem[] menuItems)
        {
            foreach (ToolStripMenuItem menuItem in menuItems)
            {
                menuItem.BackColor = theme.SurfaceBack;
                menuItem.ForeColor = theme.Text;
                menuItem.Font = contextMenuStrip.Font;
            }
        }

        private void ApplyThemeInvalidation()
        {
            MainFormShadowHelper.InvalidateCardShadowParents(
                MainFormShadowHelper.GetShadowCards(
                    mainComponentsPanel,
                    gpuPanel,
                    cpuPanel,
                    generalSettingsPanel,
                    traySettingsPanel,
                    appAboutExtra));
            MainFormShadowHelper.InvalidateMainMenuShadowHosts(
                MainFormShadowHelper.GetMainMenuShadowHosts(homePage, settingsPage, aboutPage));
            SelectedTabChanged(null, EventArgs.Empty);
        }

        private void ApplyThemeExitButtonHoverOverrides()
        {
            exitBtn.FlatAppearance.MouseDownBackColor = Color.FromArgb(242, 60, 60);
            exitBtn.FlatAppearance.MouseOverBackColor = Color.FromArgb(210, 50, 50);
        }

        private static void ApplyBackColor(Color color, params Control[] controls)
        {
            foreach (Control control in controls)
            {
                if (control != null)
                    control.BackColor = color;
            }
        }

        private static void ApplyForeColor(Color color, params Control[] controls)
        {
            foreach (Control control in controls)
            {
                if (control != null)
                    control.ForeColor = color;
            }
        }

        private static void ApplyComboBoxTheme(ThemePalette theme, params ComboBox[] comboBoxes)
        {
            foreach (ComboBox comboBox in comboBoxes)
            {
                if (comboBox == null)
                    continue;

                comboBox.BackColor = theme.InputBack;
                comboBox.ForeColor = theme.Text;
            }
        }

        private static void ApplyNavButtonTheme(ThemePalette theme, params Button[] buttons)
        {
            foreach (Button button in buttons)
            {
                if (button == null)
                    continue;

                button.BackColor = theme.NavBack;
                button.ForeColor = theme.Text;
                button.FlatAppearance.BorderColor = theme.NavBack;
                button.FlatAppearance.MouseDownBackColor = theme.NavSelected;
                button.FlatAppearance.MouseOverBackColor = theme.NavSelected;
            }
        }

        private void NavPanel_MouseEnter(object sender, EventArgs e)
        {
            TableLayoutPanel panel = GetNavPanel(sender);
            Button button = GetNavButton(panel);
            if (panel != null && button != null)
            {
                panel.BackColor = button.FlatAppearance.MouseOverBackColor;
                button.BackColor = button.FlatAppearance.MouseOverBackColor;
            }
        }

        private void NavPanel_MouseLeave(object sender, EventArgs e)
        {
            TableLayoutPanel panel = GetNavPanel(sender);
            Button button = GetNavButton(panel);
            if (panel == null || button == null || panel.ClientRectangle.Contains(panel.PointToClient(Cursor.Position)))
                return;

            ThemePalette theme = ThemePalette.Create(IsLightModeEnabled);
            int tabIndex = mainTabControl.SelectedIndex;
            bool isSelected =
                (panel == homePanel && tabIndex == 0) ||
                (panel == settingsPanel && tabIndex == 1) ||
                (panel == aboutPanel && tabIndex == 2);
            Color backColor = isSelected ? theme.NavSelected : theme.NavBack;
            panel.BackColor = backColor;
            button.BackColor = backColor;
        }

        private TableLayoutPanel GetNavPanel(object sender)
        {
            Control control = sender as Control;
            return control as TableLayoutPanel ?? control?.Parent as TableLayoutPanel;
        }

        private Button GetNavButton(TableLayoutPanel panel)
        {
            if (panel == homePanel) return homeBtn;
            if (panel == settingsPanel) return settingsBtn;
            if (panel == aboutPanel) return aboutBtn;
            return null;
        }

        private static void ApplyComponentButtonTheme(ThemePalette theme, params Button[] buttons)
        {
            foreach (Button button in buttons)
            {
                if (button == null)
                    continue;

                button.BackColor = theme.SurfaceBack;
                button.ForeColor = theme.MutedText;
                button.FlatAppearance.BorderColor = theme.SurfaceBack;
                button.FlatAppearance.MouseDownBackColor = theme.NavSelected;
                button.FlatAppearance.MouseOverBackColor = theme.NavSelected;
            }
        }

        private static void ApplyWindowButtonTheme(ThemePalette theme, Button button)
        {
            if (button == null)
                return;

            button.BackColor = theme.WindowBack;
            button.ForeColor = theme.TitleText;
            button.FlatAppearance.MouseDownBackColor = theme.NavSelected;
            button.FlatAppearance.MouseOverBackColor = theme.NavSelected;
        }

        private static void ApplyAccentButtonTheme(ThemePalette theme, Button button)
        {
            if (button == null)
                return;

            button.BackColor = theme.Accent;
            button.ForeColor = theme.ButtonText;
            button.FlatAppearance.BorderColor = theme.Border;
        }

        private static void ApplyColorButtonTheme(ThemePalette theme, params Button[] buttons)
        {
            foreach (Button button in buttons)
            {
                if (button == null)
                    continue;

                button.ForeColor = Color.Black;
                button.FlatAppearance.BorderColor = theme.Border;
            }
        }

        private void CardShadowParent_Changed(object sender, EventArgs e)
        {
            MainFormShadowHelper.InvalidateCardShadowParents(
                MainFormShadowHelper.GetShadowCards(
                    mainComponentsPanel,
                    gpuPanel,
                    cpuPanel,
                    generalSettingsPanel,
                    traySettingsPanel,
                    appAboutExtra));
        }

        private void MainMenuShadow_Changed(object sender, EventArgs e)
        {
            MainFormShadowHelper.InvalidateMainMenuShadowHosts(
                MainFormShadowHelper.GetMainMenuShadowHosts(homePage, settingsPage, aboutPage));
        }

        private void ShadowCardParent_Paint(object sender, PaintEventArgs e)
        {
            MainFormShadowHelper.CardShadowParent_Paint(
                sender,
                e,
                MainFormShadowHelper.GetShadowCards(
                    mainComponentsPanel,
                    gpuPanel,
                    cpuPanel,
                    generalSettingsPanel,
                    traySettingsPanel,
                    appAboutExtra),
                IsLightModeEnabled);
        }

        private void ShadowMainMenuHost_Paint(object sender, PaintEventArgs e)
        {
            MainFormShadowHelper.MainMenuShadowHost_Paint(
                sender,
                e,
                mainMenu,
                IsLightModeEnabled,
                MainMenuShadowWidth);
        }

        private sealed class TrayMenuColorTable : ProfessionalColorTable
        {
            private readonly ThemePalette _theme;

            public TrayMenuColorTable(ThemePalette theme)
            {
                _theme = theme;
            }

            public override Color ToolStripDropDownBackground => _theme.SurfaceBack;
            public override Color MenuItemSelected => _theme.NavSelected;
            public override Color MenuItemSelectedGradientBegin => _theme.NavSelected;
            public override Color MenuItemSelectedGradientEnd => _theme.NavSelected;
            public override Color MenuItemPressedGradientBegin => _theme.NavSelected;
            public override Color MenuItemPressedGradientMiddle => _theme.NavSelected;
            public override Color MenuItemPressedGradientEnd => _theme.NavSelected;
            public override Color MenuItemBorder => _theme.Border;
            public override Color ToolStripBorder => _theme.Border;
            public override Color ImageMarginGradientBegin => _theme.SurfaceBack;
            public override Color ImageMarginGradientMiddle => _theme.SurfaceBack;
            public override Color ImageMarginGradientEnd => _theme.SurfaceBack;
            public override Color SeparatorDark => _theme.Border;
            public override Color SeparatorLight => _theme.SurfaceBack;
            public override Color CheckBackground => _theme.NavSelected;
            public override Color CheckSelectedBackground => _theme.NavSelected;
            public override Color CheckPressedBackground => _theme.NavSelected;
        }

        #endregion

        #region [ Window / Navigation / UI Events ]

        private void SetTab(int index)
        {
            mainTabControl.SelectedIndex = index;
            SelectedTabChanged(null, EventArgs.Empty);
        }

        private void HomeBtn_Click(object sender, EventArgs e) => SetTab(0);
        private void SettingsBtn_Click(object sender, EventArgs e) => SetTab(1);
        private void AboutBtn_Click(object sender, EventArgs e) => SetTab(2);

        private void SelectedTabChanged(object sender, EventArgs e)
        {
            ThemePalette theme = ThemePalette.Create(IsLightModeEnabled);
            Color sidepanelline = theme.Accent;
            Color selectedColor = theme.NavSelected;
            Color defaultColor = theme.NavBack;

            int index = mainTabControl.SelectedIndex;

            ApplyNavSelectionColors(index, selectedColor, defaultColor);
            ApplyTabSideIndicators(index, sidepanelline);
        }

        private void ApplyNavSelectionColors(int index, Color selectedColor, Color defaultColor)
        {
            homeBtn.BackColor = (index == 0) ? selectedColor : defaultColor;
            settingsBtn.BackColor = (index == 1) ? selectedColor : defaultColor;
            aboutBtn.BackColor = (index == 2) ? selectedColor : defaultColor;
            homePanel.BackColor = homeBtn.BackColor;
            settingsPanel.BackColor = settingsBtn.BackColor;
            aboutPanel.BackColor = aboutBtn.BackColor;
        }

        private void ApplyTabSideIndicators(int index, Color sidepanelline)
        {
            // HOME
            sidepanelHome.Visible = (index == 0);
            if (index == 0) sidepanelHome.BackColor = sidepanelline;

            // SETTINGS
            sidepanelSettings.Visible = (index == 1);
            if (index == 1) sidepanelSettings.BackColor = sidepanelline;

            // ABOUT
            sidepanelAbout.Visible = (index == 2);
            if (index == 2) sidepanelAbout.BackColor = sidepanelline;
        }

        private void ExitBtn_Click(object sender, EventArgs e)
        {
            ConfirmExit();
        }

        private void MinimizeBtn_Click(object sender, EventArgs e)
        {
            HideToTray();
        }

        private void DonatePic_Click(object sender, EventArgs e)
        {
            OpenUrl("https://revolut.me/nmd113");
        }

        private void GithubLink_Click(object sender, EventArgs e)
        {
            OpenUrl("https://github.com/nmd-113/Tray-Temps");
        }

        private void ShowForm_Click(object sender, EventArgs e)
        {
            ShowWindow();
        }

        private void OpenSettingsTray_Click(object sender, EventArgs e)
        {
            ShowWindow();
            SetTab(1);
        }

        private async void CheckUpdates_Click(object sender, EventArgs e)
        {
            if (!UpdateCheckHelper.TryParseVersion(Application.ProductVersion, out Version currentVersion))
            {
                MessageBox.Show(this, "The installed app version could not be read.", "Check for Updates", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string originalText = checkUpdates.Text;
            checkUpdates.Enabled = false;
            checkUpdates.Text = "Checking...";

            try
            {
                string tagsJson = await UpdateCheckHelper.GetGitHubTagsAsync();
                if (IsDisposed || Disposing)
                    return;

                if (!UpdateCheckHelper.TryGetLatestGitHubTag(tagsJson, out Version latestVersion, out string latestTag))
                    throw new InvalidDataException("No version tags were found in the repository.");

                if (latestVersion <= currentVersion)
                {
                    MessageBox.Show(
                        this,
                        $"TrayTemps is up to date.\n\nInstalled version: v{currentVersion}",
                        "Check for Updates",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                    return;
                }

                DialogResult result = MessageBox.Show(
                    this,
                    $"A newer version is available.\n\nInstalled: v{currentVersion}\nLatest: {latestTag}\n\nOpen the update page?",
                    "Update Available",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Information);

                if (result == DialogResult.Yes)
                    OpenUrl(UpdateCheckHelper.GetReleaseUrl(latestTag));
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException || ex is InvalidDataException || ex is System.Text.Json.JsonException)
            {
                if (_isShutdownInitiated || IsDisposed || Disposing)
                    return;

                MessageBox.Show(
                    this,
                    "Unable to check for updates. Check your internet connection and try again.\n\n" + ex.Message,
                    "Check for Updates",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
            finally
            {
                if (!IsDisposed)
                {
                    checkUpdates.Text = originalText;
                    checkUpdates.Enabled = true;
                }
            }
        }

        private void ContextMenuStrip_Opening(object sender, System.ComponentModel.CancelEventArgs e)
        {
            SyncTrayMenuState();
        }

        private void SyncTrayMenuState()
        {
            trayCpuEnabledMenu.Checked = enableCpuTray.Checked;
            trayCpuEnabledMenu.Enabled = enableCpuTray.Enabled;
            trayGpuEnabledMenu.Checked = enableGpuTray.Checked;
            trayGpuEnabledMenu.Enabled = enableGpuTray.Enabled;

            bool canCombine = enableCpuTray.Checked && enableGpuTray.Checked && singleIconTray.Enabled;
            trayCombinedMenu.Checked = singleIconTray.Checked;
            trayCombinedMenu.Enabled = canCombine;

            trayFahrenheitMenu.Checked = tempsFahrenheit.Checked;
            trayFahrenheitMenu.Enabled = tempsFahrenheit.Enabled;
            trayTemperatureColorsMenu.Checked = colortempsEnable.Checked;
            trayTemperatureColorsMenu.Enabled = colortempsEnable.Enabled;
            trayConfigureColorsMenu.Enabled = colortempsEnable.Checked && colortempsConfig.Enabled;
        }

        private void TrayCpuEnabledMenu_Click(object sender, EventArgs e)
        {
            if (enableCpuTray.Enabled)
                enableCpuTray.Checked = !enableCpuTray.Checked;
        }

        private void TrayGpuEnabledMenu_Click(object sender, EventArgs e)
        {
            if (enableGpuTray.Enabled)
                enableGpuTray.Checked = !enableGpuTray.Checked;
        }

        private void TrayCombinedMenu_Click(object sender, EventArgs e)
        {
            if (singleIconTray.Enabled)
                singleIconTray.Checked = !singleIconTray.Checked;
        }

        private void TrayFahrenheitMenu_Click(object sender, EventArgs e)
        {
            tempsFahrenheit.Checked = !tempsFahrenheit.Checked;
        }

        private void TrayTemperatureColorsMenu_Click(object sender, EventArgs e)
        {
            if (colortempsEnable.Enabled)
                colortempsEnable.Checked = !colortempsEnable.Checked;
        }

        private void TrayConfigureColorsMenu_Click(object sender, EventArgs e)
        {
            if (!colortempsEnable.Checked || !colortempsConfig.Enabled)
                return;

            ColortempsConfig_Click(colortempsConfig, EventArgs.Empty);
        }

        private void ExitForm_Click(object sender, EventArgs e)
        {
            this.Close();
        }

        private void NotifyIcon_MouseDoubleClick(object sender, MouseEventArgs e)
        {
            ShowWindow();
        }

        private void OpenUrl(string url)
        {
            try
            {
                using (Process process = Process.Start(new ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true
                }))
                {
                    // The browser runs independently of the local Process handle.
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Opening link failed: " + ex);
                MessageBox.Show(this, "Could not open the link.\n\n" + ex.Message,
                    "Open Link", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void HideToTray()
        {
            RememberNormalWindowBounds();
            _restoreLastWindowBoundsWhenShown = _lastNormalWindowBounds.HasValue;
            Hide();
            UpdateTrayIcons();
        }

        private void HideToTrayAfterStartup()
        {
            if (_isShutdownInitiated || _resourcesDisposed || IsDisposed ||
                _explicitShowPending || !_initialWindowDisplaySuppressed)
                return;

            HideToTray();
            UpdateOsd(GetCurrentKnownTemperature(_cpuTempSensor), GetCurrentKnownTemperature(_gpuTempSensor));
        }

        private void ConfirmExit()
        {
            DialogResult result = MessageBox.Show(
                this,
                "Are you sure you want to exit TrayTemps?",
                "Exit Confirmation",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);

            if (result == DialogResult.Yes)
                Close();
        }

        #endregion

        #region [ Theme / UI State ]

        private async void ClearSettings_Click(object sender, EventArgs e)
        {
            DialogResult result = MessageBox.Show(
                "Reset in-app settings to their default values?",
                "Reset Settings",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);

            if (result != DialogResult.Yes)
                return;

            if (!await PrepareFpsLimiterForRestartAsync())
                return;

            try
            {
                bool settingsWereLoaded = _settingsLoaded;
                _settingsLoaded = false;
                _isInternalCheckChange = true;

                try
                {
                    SetDefaultControlValues();
                }
                finally
                {
                    _isInternalCheckChange = false;
                    _settingsLoaded = settingsWereLoaded;
                }

                ApplyPostLoadUiSync();
                SaveSettings();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error resetting settings: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                ResumeFpsLimiterAfterCancelledRestart();
            }
        }

        private void Setting_CheckedChanged(object sender, EventArgs e)
        {
            if (_isInternalCheckChange)
                return;

            if (sender is CheckBox chk)
            {
                if (chk.Name == nameof(enableCpuTray))
                    _desiredEnableCpuTray = enableCpuTray.Checked;
                else if (chk.Name == nameof(enableGpuTray))
                    _desiredEnableGpuTray = enableGpuTray.Checked;

                if (HandleTemperatureUnitCheckboxChanged(chk))
                    return;

                UpdateTrayIcons();
                HandleTrayVisibilityCheckboxChanged(chk);
            }
        }

        private void MinimizeOnStart_CheckedChanged(object sender, EventArgs e)
        {
            if (!_settingsLoaded || _isInternalCheckChange)
                return;

            if (!minimizeOnStart.Checked)
            {
                UpdateMinimizeOnStartLabel();
                SaveSettings();
                return;
            }

            DialogResult result = MessageBox.Show(
                this,
                "Choose how TrayTemps should start when hidden to the tray.\n\n" +
                "Yes: Start with administrator rights for complete low-level hardware access.\n\n" +
                "No: Start without administrator rights. Some hardware information may be unavailable or incomplete.\n\n" +
                "This choice applies the next time TrayTemps starts.",
                "Start Minimized to Tray",
                MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Question);

            if (result == DialogResult.Cancel)
            {
                _isInternalCheckChange = true;
                minimizeOnStart.Checked = false;
                _isInternalCheckChange = false;
                UpdateMinimizeOnStartLabel();
                return;
            }

            _startMinimizedWithAdminRights = result == DialogResult.Yes;
            UpdateMinimizeOnStartLabel();
            SaveSettings();
        }

        private void UpdateMinimizeOnStartLabel()
        {
            if (!minimizeOnStart.Checked)
            {
                minimizeOnStart.Text = "Start minimized to tray";
                return;
            }

            minimizeOnStart.Text = _startMinimizedWithAdminRights
                ? "Start minimized to tray (Elevated)"
                : "Start minimized to tray (Normal)";
        }

        private bool HandleTemperatureUnitCheckboxChanged(CheckBox chk)
        {
            if (chk.Name != nameof(tempsFahrenheit))
                return false;

            RefreshTemperatureDisplayFromCurrentValues();
            return true;
        }

        private void HandleTrayVisibilityCheckboxChanged(CheckBox chk)
        {
            if (chk.Name == nameof(enableCpuTray) || chk.Name == nameof(enableGpuTray))
            {
                if (_settingsLoaded)
                {
                    UpdateCombinedTrayCheckboxAvailability();
                    UpdateTemperatureColorsCheckboxAvailability();
                }

                ResetTrayCache();

                if (_settingsLoaded)
                    TempTimer_Tick(this, EventArgs.Empty);
            }
        }

        private void UpdateCombinedTrayCheckboxAvailability()
        {
            bool canUseCombinedTray = enableCpuTray.Checked && enableGpuTray.Checked;

            if (!canUseCombinedTray && singleIconTray.Checked)
            {
                _isInternalCheckChange = true;
                singleIconTray.Checked = false;
                _isInternalCheckChange = false;
            }
            else if (canUseCombinedTray && !singleIconTray.Checked && _desiredSingleIconTray)
            {
                _isInternalCheckChange = true;
                singleIconTray.Checked = true;
                _isInternalCheckChange = false;
            }

            singleIconTray.Enabled = canUseCombinedTray;
            UpdateTrayAppearanceControlAvailability();
        }

        private void UpdateTemperatureColorsCheckboxAvailability()
        {
            bool canUseTemperatureColors = enableCpuTray.Checked || enableGpuTray.Checked;

            if (!canUseTemperatureColors && colortempsEnable.Checked)
            {
                _isInternalCheckChange = true;
                colortempsEnable.Checked = false;
                _isInternalCheckChange = false;
            }
            else if (canUseTemperatureColors && !colortempsEnable.Checked && _desiredColorTempsEnabled)
            {
                _isInternalCheckChange = true;
                colortempsEnable.Checked = true;
                _isInternalCheckChange = false;
            }

            colortempsEnable.Enabled = canUseTemperatureColors;
        }

        private void UpdateTemperatureTrayCheckboxAvailability()
        {
            UpdateCpuTrayCheckboxAvailability();
            UpdateGpuTrayCheckboxAvailability();
            UpdateCombinedTrayCheckboxAvailability();
            UpdateTemperatureColorsCheckboxAvailability();
            UpdateTrayIcons();
        }

        private void UpdateCpuTrayCheckboxAvailability()
        {
            bool hasUsableCpuTemperature = IsUsableTemperatureSensor(_cpuTempSensor);

            if (hasUsableCpuTemperature)
            {
                if (!enableCpuTray.Checked && _desiredEnableCpuTray)
                {
                    _isInternalCheckChange = true;
                    enableCpuTray.Checked = true;
                    _isInternalCheckChange = false;
                }

                enableCpuTray.Enabled = true;
                return;
            }

            if (enableCpuTray.Checked)
            {
                _isInternalCheckChange = true;
                enableCpuTray.Checked = false;
                _isInternalCheckChange = false;
            }

            enableCpuTray.Enabled = false;
        }

        private void UpdateGpuTrayCheckboxAvailability()
        {
            bool hasUsableGpuTemperature = IsUsableTemperatureSensor(_gpuTempSensor);

            if (hasUsableGpuTemperature)
            {
                if (!enableGpuTray.Checked && _desiredEnableGpuTray)
                {
                    _isInternalCheckChange = true;
                    enableGpuTray.Checked = true;
                    _isInternalCheckChange = false;
                }

                enableGpuTray.Enabled = true;
                return;
            }

            if (enableGpuTray.Checked)
            {
                _isInternalCheckChange = true;
                enableGpuTray.Checked = false;
                _isInternalCheckChange = false;
            }

            enableGpuTray.Enabled = false;
        }

        private void Setting_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (sender is ComboBox)
            {
                RefreshDisplaySettingPreview(resetCpuTrayCacheText: true, resetGpuTrayCacheText: true);
            }
        }

        private void LightModeSwitch_CheckedChanged(object sender, EventArgs e)
        {
            ApplyTheme();
            HardwareDialogStateHelper.ApplyThemeToOpenHardwareDialogs(_openHardwareDialogs, IsLightModeEnabled);
            ThemeChanged?.Invoke(this, EventArgs.Empty);
        }

        private void ColortempsEnable_CheckedChanged(object sender, EventArgs e)
        {
            if (_isInternalCheckChange)
                return;

            _desiredColorTempsEnabled = colortempsEnable.Checked;

            bool useTempColors = colortempsEnable.Checked;

            UpdateTrayColorLabels();

            colortempsConfig.Enabled = useTempColors;

            if (_settingsLoaded)
            {
                RefreshDisplaySettingPreview(resetCpuTrayCacheText: true, resetGpuTrayCacheText: true);
            }
        }

        private void UpdateTrayColorLabels()
        {
            if (cpuColorLabel == null || gpuColorLabel == null)
                return;

            bool useIdentityLines = ShowDeviceIdentityMarkers;
            cpuColorLabel.Text = useIdentityLines ? "CPU Line:" : "CPU Color:";
            gpuColorLabel.Text = useIdentityLines ? "GPU Line:" : "GPU Color:";
        }

        private void SingleIconTray_CheckedChanged(object sender, EventArgs e)
        {
            if (_isInternalCheckChange)
                return;

            _desiredSingleIconTray = singleIconTray.Checked;

            ApplySingleIconTrayControlState();
            ApplyGpuTrayVisibilityForMultiIconMode();

            ResetTrayCache();
            UpdateTrayIcons();

            if (_settingsLoaded)
                TempTimer_Tick(this, EventArgs.Empty);
        }

        private void ApplySingleIconTrayControlState()
        {
            UpdateTrayAppearanceControlAvailability();
        }

        private void UpdateTrayAppearanceControlAvailability()
        {
            bool cpuEnabled = enableCpuTray.Checked;
            bool gpuEnabled = enableGpuTray.Checked;
            bool anyTrayEnabled = cpuEnabled || gpuEnabled;

            cpuColorValue.Enabled = cpuEnabled;
            gpuColorValue.Enabled = gpuEnabled;
            fontFamilyValue.Enabled = anyTrayEnabled;
            iconsizeValue.Enabled = anyTrayEnabled && !singleIconTray.Checked;
        }

        private void ApplyGpuTrayVisibilityForMultiIconMode()
        {
            if (!singleIconTray.Checked && enableGpuTray.Checked)
            {
                gpuTrayIcon.Visible = true;
            }
        }

        private void ColortempsConfig_Click(object sender, EventArgs e)
        {
            ColorTempsConfig cfg = new ColorTempsConfig(this);
            cfg.Show();
        }

        private void RefreshValue_ValueChanged(object sender, EventArgs e)
        {
            if (refreshValue.SelectedIndex >= 0)
                UpdateTimerInterval();
        }

        private void IconsizeValue_ValueChanged(object sender, EventArgs e)
        {
            if (iconsizeValue.SelectedIndex >= 0)
                RefreshDisplaySettingPreview(resetCpuTrayCacheText: true, resetGpuTrayCacheText: true);
        }

        private void SelectRefreshInterval(decimal value)
        {
            decimal clamped = ValueHelper.ClampDecimal(value, MinimumRefreshIntervalSeconds, MaximumRefreshIntervalSeconds);
            decimal snapped = Math.Round(clamped * 4M, MidpointRounding.AwayFromZero) / 4M;
            SelectComboBoxText(refreshValue, snapped.ToString("0.##", CultureInfo.InvariantCulture));
        }

        private void SelectIconSize(int value)
        {
            int clamped = Math.Max(MinimumIconSizePercent, Math.Min(MaximumIconSizePercent, value));
            int snapped = Math.Max(MinimumIconSizePercent, Math.Min(MaximumIconSizePercent, ((int)Math.Round(clamped / 5d, MidpointRounding.AwayFromZero)) * 5));
            SelectComboBoxText(iconsizeValue, snapped.ToString(CultureInfo.InvariantCulture));
        }

        private decimal GetSelectedRefreshInterval()
        {
            if (TryGetComboBoxDecimalValue(refreshValue, out decimal value))
                return value;

            return DefaultRefreshIntervalSeconds;
        }

        private int GetSelectedIconSize()
        {
            if (TryGetComboBoxIntValue(iconsizeValue, out int value))
                return value;

            return DefaultIconSizePercent;
        }

        private static bool TryGetComboBoxDecimalValue(ComboBox comboBox, out decimal value)
        {
            string text = comboBox?.Text?.Trim();

            if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out value))
                return true;

            return decimal.TryParse(text, NumberStyles.Number, CultureInfo.CurrentCulture, out value);
        }

        private static bool TryGetComboBoxIntValue(ComboBox comboBox, out int value)
        {
            string text = comboBox?.Text?.Trim();
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ||
                   int.TryParse(text, NumberStyles.Integer, CultureInfo.CurrentCulture, out value);
        }

        private static void SelectComboBoxText(ComboBox comboBox, string text)
        {
            if (comboBox == null)
                return;

            int index = comboBox.FindStringExact(text);
            if (index >= 0)
            {
                comboBox.SelectedIndex = index;
            }
            else if (comboBox.Items.Count > 0)
            {
                comboBox.SelectedIndex = 0;
            }
        }

        private void RefreshDisplaySettingPreview(bool resetCpuTrayCacheText, bool resetGpuTrayCacheText)
        {
            CacheDisplaySettings();

            if (resetCpuTrayCacheText)
                _lastCpuTempText = null;

            if (resetGpuTrayCacheText)
                _lastGpuTempText = null;

            TempTimer_Tick(this, EventArgs.Empty);
        }

        public void RefreshTemperatureDisplayFromCurrentValues()
        {
            float? cpuTemp = GetCurrentKnownTemperature(_cpuTempSensor);
            float? gpuTemp = GetCurrentKnownTemperature(_gpuTempSensor);

            UpdateTemperatures(cpuTemp, gpuTemp);
            RefreshTrayIconsFromCurrentValues(cpuTemp, gpuTemp);
            UpdateOsd(cpuTemp, gpuTemp);
        }

        private void OsdEnable_CheckedChanged(object sender, EventArgs e)
        {
            osdSettings.Enabled = osdEnable.Checked;
            _osdConfiguration.Enabled = osdEnable.Checked;
            UpdateTrayIcons();

            if (!_settingsLoaded)
            {
                if (!osdEnable.Checked)
                    CloseOsdOverlay();
                return;
            }

            if (osdEnable.Checked)
                UpdateOsd(GetCurrentKnownTemperature(_cpuTempSensor), GetCurrentKnownTemperature(_gpuTempSensor));
            else
                CloseOsdOverlay();

            SaveSettings();
        }

        private void OsdSettings_Click(object sender, EventArgs e)
        {
            using (var dialog = new OsdSettingsDialog(this, CaptureOsdConfiguration()))
            {
                _osdSettingsDialog = dialog;
                dialog.PreviewConfigurationChanged += PreviewOsdConfiguration;
                try
                {
                    if (dialog.ShowDialog(this) == DialogResult.OK && dialog.SelectedConfiguration != null)
                    {
                        bool enabled = osdEnable.Checked;
                        var configuration = NormalizeOsdConfiguration(dialog.SelectedConfiguration);
                        if (!string.Equals(_osdConfiguration.ExcludedProcesses, configuration.ExcludedProcesses, StringComparison.Ordinal))
                            _osdGameInspectionExclusions = null;
                        _osdConfiguration = configuration;
                        _osdConfiguration.Enabled = enabled;
                        if (!ApplyOsdHotkeyRegistration(showError: true))
                            _osdConfiguration.HotkeyEnabled = false;
                        SaveSettings();
                    }
                }
                finally
                {
                    _osdSettingsDialog = null;
                    dialog.PreviewConfigurationChanged -= PreviewOsdConfiguration;
                    _osdPreviewConfiguration = null;
                    UpdateOsd(GetCurrentKnownTemperature(_cpuTempSensor), GetCurrentKnownTemperature(_gpuTempSensor));
                }
            }
        }

        private void PreviewOsdConfiguration(OsdConfiguration configuration)
        {
            if (configuration == null || _isShutdownInitiated || _resourcesDisposed)
                return;

            _osdPreviewConfiguration = configuration.Clone();
            UpdateOsd(GetCurrentKnownTemperature(_cpuTempSensor), GetCurrentKnownTemperature(_gpuTempSensor));
        }

        private OsdConfiguration CaptureOsdConfiguration()
        {
            OsdConfiguration configuration = NormalizeOsdConfiguration(_osdConfiguration);
            configuration.Enabled = osdEnable != null && osdEnable.Checked;
            if (!configuration.FpsRefreshIntervalSeconds.HasValue)
                configuration.FpsRefreshIntervalSeconds = GetEffectiveFpsRefreshIntervalSeconds(configuration);
            return configuration;
        }

        internal OsdConfiguration NormalizeOsdConfiguration(OsdConfiguration configuration)
        {
            OsdConfiguration result = configuration?.Clone() ?? OsdConfiguration.CreateAppDefault();
            result.Position = (OsdPosition)ValueHelper.ClampInt((int)result.Position, 0, 8);
            result.LabelMode = result.LabelMode == OsdLabelMode.Custom
                ? OsdLabelMode.Custom
                : OsdLabelMode.Short;
            if (!result.MetricGroupingMode.HasValue ||
                (int)result.MetricGroupingMode.Value < 0 ||
                (int)result.MetricGroupingMode.Value > 2)
            {
                result.MetricGroupingMode = result.CombineTemperatureAndUsage
                    ? OsdMetricGroupingMode.LoadAndTemps
                    : OsdMetricGroupingMode.Disabled;
            }
            result.CombineTemperatureAndUsage = result.MetricGroupingMode != OsdMetricGroupingMode.Disabled;
            result.FontFamily = HardwareReportFormatHelper.SanitizeSingleLineText(result.FontFamily);
            if (string.IsNullOrWhiteSpace(result.FontFamily))
                result.FontFamily = OsdFontHelper.DefaultFamily;
            result.FontSize = float.IsNaN(result.FontSize) || float.IsInfinity(result.FontSize)
                ? 16f
                : Math.Max(6f, Math.Min(48f, result.FontSize));
            result.OpacityPercent = ValueHelper.ClampInt(result.OpacityPercent, 20, 100);
            result.BackgroundOpacityPercent = result.TransparentBackground
                ? 0
                : ValueHelper.ClampInt(result.BackgroundOpacityPercent, 0, 100);
            result.BackgroundCornerRoundness = ValueHelper.ClampInt(result.BackgroundCornerRoundness, 0, 50);
            result.TransparentBackground = result.BackgroundOpacityPercent == 0;
            if (!result.BackgroundColor.HasValue)
            {
                result.BackgroundColor = OsdColorHelper
                    .GetDefaultBackground(IsLightModeEnabled)
                    .ToArgb();
            }
            result.ScreenMargin = ValueHelper.ClampInt(result.ScreenMargin, 0, 100);
            result.ExternalSpacing = ValueHelper.ClampInt(result.ExternalSpacing, 0, 100);
            result.Columns = ValueHelper.ClampInt(result.Columns, 1, OsdMetricDefinitions.Keys.Length);
            result.RowsSpacing = ValueHelper.ClampInt(result.RowsSpacing, 0, 100);
            result.ColumnsSpacing = ValueHelper.ClampInt(result.ColumnsSpacing, 0, 100);
            result.FrameTimeGraphWidth = ValueHelper.ClampInt(result.FrameTimeGraphWidth,
                OsdConfiguration.MinFrameTimeGraphWidth, OsdConfiguration.MaxFrameTimeGraphWidth);
            result.FrameTimeGraphHeight = ValueHelper.ClampInt(result.FrameTimeGraphHeight,
                OsdConfiguration.MinFrameTimeGraphHeight, OsdConfiguration.MaxFrameTimeGraphHeight);
            if (result.FpsRefreshIntervalSeconds.HasValue)
                result.FpsRefreshIntervalSeconds = GetEffectiveFpsRefreshIntervalSeconds(result);
            if (result.LabelOverrides != null) result.LabelOverrides = OsdMetricDefinitions.CreateOverrides(result);
            result.CustomCpuLabel = OsdMetricDefinitions.NormalizeLabel(result.CustomCpuLabel, "CPU Temp");
            result.CustomGpuLabel = OsdMetricDefinitions.NormalizeLabel(result.CustomGpuLabel, "GPU Temp");
            result.CustomCpuUsageLabel = OsdMetricDefinitions.NormalizeLabel(result.CustomCpuUsageLabel, "CPU Load");
            result.CustomGpuUsageLabel = OsdMetricDefinitions.NormalizeLabel(result.CustomGpuUsageLabel, "GPU Load");
            result.CustomRamLabel = OsdMetricDefinitions.NormalizeLabel(result.CustomRamLabel, "RAM Use");
            result.CustomVramLabel = OsdMetricDefinitions.NormalizeLabel(result.CustomVramLabel, "VRAM Use");
            result.CustomFpsLabel = OsdMetricDefinitions.NormalizeLabel(result.CustomFpsLabel, "FPS");
            result.CustomTimeLabel = OsdMetricDefinitions.NormalizeLabel(result.CustomTimeLabel, "Time");
            int labelValueSpacing = result.HasExplicitLabelValueSpacing
                ? result.LabelValueSpacing
                : result.CpuTemperatureSpacing ??
                  result.GpuTemperatureSpacing ??
                  result.CpuUsageSpacing ??
                  result.GpuUsageSpacing ??
                  result.RamUsageSpacing ??
                  result.VramUsageSpacing ??
                  result.FpsSpacing ?? 10;
            result.LabelValueSpacing = ValueHelper.ClampInt(labelValueSpacing, 0, 100);
            result.FpsLabelValueSpacing = ValueHelper.ClampInt(
                result.FpsLabelValueSpacing ?? result.LabelValueSpacing,
                0,
                100);
            result.CpuTemperatureSpacing = null;
            result.GpuTemperatureSpacing = null;
            result.CpuUsageSpacing = null;
            result.GpuUsageSpacing = null;
            result.RamUsageSpacing = null;
            result.VramUsageSpacing = null;
            result.FpsSpacing = null;
            result.ItemOrder = OsdItemOrderHelper.Serialize(OsdItemOrderHelper.Parse(result.ItemOrder));
            if (!result.ShowCpu && !result.ShowGpu &&
                !result.ShowCpuUsage && !result.ShowGpuUsage &&
                !result.ShowRamUsage && !result.ShowVramUsage && !OsdMetricDefinitions.NeedsFrames(result) && !result.ShowCurrentTime)
                result.ShowCpu = true;
            OsdHotkeyModifiers modifiers =
                (OsdHotkeyModifiers)result.HotkeyModifiers & OsdHotkeyHelper.AllowedModifiers;
            Keys key = (Keys)result.HotkeyKey & Keys.KeyCode;
            if (!OsdHotkeyHelper.IsValid(modifiers, key))
            {
                modifiers = OsdHotkeyHelper.DefaultModifiers;
                key = OsdHotkeyHelper.DefaultKey;
                result.HotkeyEnabled = false;
            }
            result.HotkeyModifiers = (int)modifiers;
            result.HotkeyKey = (int)key;
            OsdMetricDefinitions.Migrate(result);
            return result;
        }

        private void UpdateOsd(float? cpuTemp, float? gpuTemp)
        {
            if (!osdEnable.Checked || _isShutdownInitiated || _resourcesDisposed)
            {
                CloseOsdOverlay();
                return;
            }

            if (TelemetryPaused)
                return;

            OsdConfiguration displayConfiguration = _osdPreviewConfiguration ?? _osdConfiguration;
            bool restrictToGames = displayConfiguration.ShowOnlyInGames && _osdSettingsDialog == null;
            if (_osdGameTimer.Enabled != restrictToGames)
                _osdGameTimer.Enabled = restrictToGames;
            if (restrictToGames && !IsForegroundOsdGame())
            {
                if (_osdOverlay != null && !_osdOverlay.IsDisposed && _osdOverlay.Visible)
                {
                    _osdOverlay.Hide();
                    _lastFpsOsdRefresh = 0;
                }
                SynchronizeFrameCapture();
                return;
            }

            if (_osdOverlay == null || _osdOverlay.IsDisposed)
                _osdOverlay = new OsdOverlay();

            bool resumeGameCapture = displayConfiguration.ShowOnlyInGames && !_osdOverlay.Visible;
            if (!resumeGameCapture)
                SynchronizeFrameCapture();

            long now = Stopwatch.GetTimestamp();
            if (FrameOsdRefreshDue(displayConfiguration, now))
            {
                ReadFrameStatistics(displayConfiguration);
                BeginFrameOsdRefresh(displayConfiguration, now);
            }
            List<OsdMetric> metrics = BuildOsdMetrics(
                cpuTemp,
                gpuTemp,
                displayConfiguration);
            _lastOsdMetrics = metrics;
            Rectangle workingArea = Screen.FromControl(this).WorkingArea;
            _osdOverlay.UpdateDisplay(
                displayConfiguration,
                metrics,
                workingArea);

            if (!_osdOverlay.Visible)
                _osdOverlay.Show();

            if (resumeGameCapture)
                SynchronizeFrameCapture();
        }

        private void OsdGameTimer_Tick(object sender, EventArgs e)
        {
            if (_isShutdownInitiated || _resourcesDisposed || TelemetryPaused || !osdEnable.Checked ||
                !EffectiveOsd.ShowOnlyInGames || _osdSettingsDialog != null)
                return;

            bool visible = _osdOverlay != null && !_osdOverlay.IsDisposed && _osdOverlay.Visible;
            if (visible != IsForegroundOsdGame())
                UpdateOsd(GetCurrentKnownTemperature(_cpuTempSensor), GetCurrentKnownTemperature(_gpuTempSensor));
        }

        private bool IsForegroundOsdGame()
        {
            int pid = FpsLimiterGameDetection.GetForegroundCandidate();
            string exclusions = _osdConfiguration.ExcludedProcesses;
            bool matchesInspection = pid == _osdGameProcessId &&
                string.Equals(exclusions, _osdGameInspectionExclusions, StringComparison.Ordinal);
            if (!matchesInspection)
                _osdGameDetected = false;
            if (pid == 0)
                return false;

            long now = Stopwatch.GetTimestamp();
            if (matchesInspection && _osdGameInspection?.Status == TaskStatus.RanToCompletion)
                _osdGameDetected = _osdGameInspection.Result;

            if (_osdGameInspection == null || (_osdGameInspection.IsCompleted &&
                (!matchesInspection || now - _osdGameInspectionAt >= 5 * Stopwatch.Frequency)))
            {
                // Keep one read-only inspection in flight. A game can load its
                // engine after the first sample, so recheck a stable foreground PID.
                _osdGameProcessId = pid;
                _osdGameInspectionExclusions = exclusions;
                _osdGameInspectionAt = now;
                _osdGameInspection = Task.Run(() => FpsLimiterGameDetection.IsGameProcess(pid, exclusions));
            }

            return _osdGameProcessId == pid && _osdGameDetected;
        }

        private List<OsdMetric> BuildOsdMetrics(
            float? cpuTemp,
            float? gpuTemp,
            OsdConfiguration configuration)
        {
            if (configuration.MetricGroups == null || configuration.MetricStyles == null)
                OsdMetricDefinitions.Migrate(configuration);
            string cpuLabel = GetOsdLabel(configuration, "CpuTemperature", "CPU Temp");
            string gpuLabel = GetOsdLabel(configuration, "GpuTemperature", "GPU Temp");
            string cpuUsageLabel = GetOsdLabel(configuration, "CpuUsage", "CPU Load");
            string gpuUsageLabel = GetOsdLabel(configuration, "GpuUsage", "GPU Load");
            string ramLabel = GetOsdLabel(configuration, "RamUsage", "RAM Use");
            string vramLabel = GetOsdLabel(configuration, "VramUsage", "VRAM Use");
            bool useFahrenheit = tempsFahrenheit.Checked;
            string unit = TemperatureFormatHelper.GetUnit(useFahrenheit);
            string temperatureWidthTemplate = "###" + unit;
            string cpuTemperature = cpuTemp.HasValue
                ? $"{TemperatureFormatHelper.GetDisplayTemp(cpuTemp.Value, useFahrenheit):F0}{unit}"
                : "N/A";
            string gpuTemperature = gpuTemp.HasValue
                ? $"{TemperatureFormatHelper.GetDisplayTemp(gpuTemp.Value, useFahrenheit):F0}{unit}"
                : "N/A";
            Color cpuDisplayColor = Color.FromArgb(configuration.CpuFontColor);
            Color gpuDisplayColor = Color.FromArgb(configuration.GpuFontColor);
            var availableMetrics = new Dictionary<OsdItemKind, OsdMetric>();
            string cpuUsage = configuration.ShowCpuUsage
                ? FormatOsdPercent(GetPreferredLoadValue(_selectedCpuHardware, isCpu: true))
                : null;
            string gpuUsage = configuration.ShowGpuUsage
                ? FormatOsdPercent(GetPreferredLoadValue(_selectedGpuHardware, isCpu: false))
                : null;
            string ramWidthTemplate = null;
            string ramUsage = configuration.ShowRamUsage
                ? FormatMemoryUsage(GetCompletedMemoryHardware(), "Memory", out ramWidthTemplate)
                : null;
            string vramWidthTemplate = null;
            string vramUsage = configuration.ShowVramUsage
                ? FormatMemoryUsage(_selectedGpuHardware, "GPU Memory", out vramWidthTemplate)
                : null;
            if (configuration.ShowCpu)
                availableMetrics[OsdItemKind.CpuTemperature] = new OsdMetric(cpuLabel, cpuTemperature, cpuDisplayColor) { ValueWidthTemplate = temperatureWidthTemplate };
            if (configuration.ShowGpu)
                availableMetrics[OsdItemKind.GpuTemperature] = new OsdMetric(gpuLabel, gpuTemperature, gpuDisplayColor) { ValueWidthTemplate = temperatureWidthTemplate };
            if (cpuUsage != null)
                availableMetrics[OsdItemKind.CpuUsage] = new OsdMetric(cpuUsageLabel, cpuUsage, cpuDisplayColor) { ValueWidthTemplate = "###%" };
            if (gpuUsage != null)
                availableMetrics[OsdItemKind.GpuUsage] = new OsdMetric(gpuUsageLabel, gpuUsage, gpuDisplayColor) { ValueWidthTemplate = "###%" };
            if (configuration.ShowRamUsage)
                availableMetrics[OsdItemKind.RamUsage] = new OsdMetric(ramLabel, ramUsage) { ValueWidthTemplate = ramWidthTemplate };
            if (configuration.ShowVramUsage)
                availableMetrics[OsdItemKind.VramUsage] = new OsdMetric(vramLabel, vramUsage) { ValueWidthTemplate = vramWidthTemplate };
            if (configuration.ShowFpsOnePercentLow)
                availableMetrics[OsdItemKind.FpsOnePercentLow] = GetDisplayedFrameMetric(configuration, "FpsOnePercentLow");
            if (configuration.ShowFps)
            {
                availableMetrics[OsdItemKind.Fps] = GetDisplayedFrameMetric(configuration, "Fps");
            }

            foreach (var kind in new[] { OsdItemKind.AverageFps, OsdItemKind.FrameTime, OsdItemKind.FrameTimeGraph })
                if (OsdMetricDefinitions.IsVisible(configuration, kind.ToString()))
                    availableMetrics[kind] = GetDisplayedFrameMetric(configuration, kind.ToString());

            if (configuration.ShowCurrentTime)
                availableMetrics[OsdItemKind.CurrentTime] = OsdClockHelper.CreateMetric(
                    DateTime.Now, CultureInfo.CurrentCulture, GetOsdLabel(configuration, "CurrentTime", "Time"));

            foreach (var pair in availableMetrics)
            {
                pair.Value.Key = pair.Key.ToString();
                pair.Value.Style = configuration.MetricStyles[pair.Value.Key];
            }
            return OsdMetricDefinitions.Compose(configuration, availableMetrics.Values);
        }

        private OsdMetric CreateFpsMetric(OsdConfiguration configuration, bool low = false)
        {
            int? fps = null, onePercentLow = null;
            _fpsMonitor?.GetLatestValues(out fps, out onePercentLow);
            string key = low ? "FpsOnePercentLow" : "Fps";
            int? value = low ? onePercentLow : fps;
            return CreateFrameValueMetric(configuration, key, value?.ToString(CultureInfo.InvariantCulture));
        }
        private static string GetOsdLabel(
            OsdConfiguration configuration,
            string metricKey,
            string fallback)
        {
            return OsdMetricDefinitions.ResolveLabel(configuration, metricKey, fallback);
        }

        private static float? GetPreferredLoadValue(IHardware hardware, bool isCpu)
        {
            List<ISensor> sensors = EnumerateSensorsRecursive(hardware)
                .Where(sensor => sensor.SensorType == SensorType.Load && sensor.Value.HasValue)
                .ToList();
            if (sensors.Count == 0)
                return null;

            string[] preferredNames = isCpu
                ? new[] { "CPU Total", "Total CPU", "CPU Core Total" }
                : new[] { "GPU Core", "GPU Total", "D3D 3D" };

            foreach (string name in preferredNames)
            {
                ISensor match = sensors.FirstOrDefault(sensor =>
                    sensor.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (match != null)
                    return match.Value;
            }

            return sensors.FirstOrDefault(sensor =>
                sensor.Name.IndexOf(isCpu ? "Total" : "Core", StringComparison.OrdinalIgnoreCase) >= 0)?.Value;
        }

        private static string FormatOsdPercent(float? value)
        {
            float? percent = ClampLoadPercent(value);
            return percent.HasValue ? $"{percent.Value:F0}%" : "N/A";
        }

        private static string FormatMemoryUsage(IHardware hardware, string sensorPrefix, out string widthTemplate)
        {
            double? value = GetMemoryUsageGb(hardware, sensorPrefix, out widthTemplate);
            return value.HasValue ? $"{value.Value:0.00}GB" : "N/A";
        }

        private static double? GetMemoryUsageGb(
            IHardware hardware,
            string sensorPrefix,
            out string widthTemplate)
        {
            widthTemplate = "##.##GB";
            List<ISensor> sensors = EnumerateSensorsRecursive(hardware)
                .Where(sensor => sensor.Value.HasValue &&
                    (sensor.SensorType == SensorType.Data || sensor.SensorType == SensorType.SmallData))
                .ToList();
            ISensor used = FindMemorySensor(sensors, sensorPrefix, "Used");
            ISensor total = FindMemorySensor(sensors, sensorPrefix, "Total");
            ISensor available = FindMemorySensor(sensors, sensorPrefix, "Available") ??
                FindMemorySensor(sensors, sensorPrefix, "Free");

            if (sensorPrefix == "GPU Memory" && (used == null || total == null))
            {
                used = used ?? FindMemorySensor(sensors, "D3D Dedicated Memory", "Used");
                total = total ?? FindMemorySensor(sensors, "D3D Dedicated Memory", "Total");
                available = available ?? FindMemorySensor(sensors, "D3D Dedicated Memory", "Free");
            }

            double? usedGb = ToGigabytes(used);
            double? totalGb = ToGigabytes(total);
            double? availableGb = ToGigabytes(available);
            if (!totalGb.HasValue && usedGb.HasValue && availableGb.HasValue)
                totalGb = usedGb.Value + availableGb.Value;

            if (usedGb.HasValue && totalGb.HasValue)
            {
                widthTemplate = CreateMemoryWidthTemplate(Math.Max(usedGb.Value, totalGb.Value));
                return usedGb.Value;
            }

            if (sensorPrefix == "Memory" &&
                SystemMemoryUsageHelper.TryGetPhysicalMemoryUsage(out double systemUsedGb, out double systemTotalGb))
            {
                widthTemplate = CreateMemoryWidthTemplate(systemTotalGb);
                return systemUsedGb;
            }

            // The OSD shows used memory only. A partial but valid GPU-memory
            // reading is still useful when LHM does not expose total capacity.
            if (usedGb.HasValue)
            {
                widthTemplate = CreateMemoryWidthTemplate(usedGb.Value);
                return usedGb.Value;
            }

            return null;
        }

        private static string CreateMemoryWidthTemplate(double maximumGb)
        {
            int integerDigits = Math.Max(
                2,
                Math.Floor(Math.Max(0d, maximumGb)).ToString(CultureInfo.InvariantCulture).Length);
            return new string('#', integerDigits) + ".##GB";
        }

        private static ISensor FindMemorySensor(IEnumerable<ISensor> sensors, string prefix, string valueName)
        {
            return sensors.FirstOrDefault(sensor =>
                sensor.Name.IndexOf(prefix, StringComparison.OrdinalIgnoreCase) >= 0 &&
                sensor.Name.IndexOf(valueName, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static double? ToGigabytes(ISensor sensor)
        {
            float? value = sensor?.Value;
            if (!value.HasValue || float.IsNaN(value.Value) ||
                float.IsInfinity(value.Value) || value.Value < 0)
                return null;

            return sensor.SensorType == SensorType.SmallData
                ? value.Value / 1024d
                : value.Value;
        }

        private static IEnumerable<ISensor> EnumerateSensorsRecursive(IHardware hardware)
        {
            if (hardware == null)
                yield break;

            foreach (ISensor sensor in hardware.Sensors)
            {
                if (sensor != null)
                    yield return sensor;
            }

            foreach (IHardware subHardware in hardware.SubHardware)
            {
                foreach (ISensor sensor in EnumerateSensorsRecursive(subHardware))
                    yield return sensor;
            }
        }

        private IHardware GetCompletedMemoryHardware()
        {
            Task<IHardware> task;
            lock (_backgroundDiscoveryLock)
                task = _memoryHardwareTask;

            return task != null && task.Status == TaskStatus.RanToCompletion ? task.Result : null;
        }

        private void CloseOsdOverlay()
        {
            _osdGameTimer.Stop();
            if (HistoryRecording) MarkDisabledHistoryMetrics(EffectiveOsd);
            if (HistoryNeedsFrames) SynchronizeFrameCapture(); else StopFpsMonitoring();
            _lastOsdMetrics = null;
            _displayedFrameMetrics.Clear();
            _frameOsdConfiguration = null;
            _lastFpsOsdRefresh = 0;

            if (_osdOverlay == null)
                return;

            try
            {
                _osdOverlay.Close();
                _osdOverlay.Dispose();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Closing OSD failed: " + ex);
            }
            finally
            {
                _osdOverlay = null;
            }
        }

        private void UpdateFpsMonitoring(bool enabled, int intervalMilliseconds, bool collectOnePercentLow, bool collectTiming = false)
        {
            if (!enabled)
            {
                StopFpsMonitoring();
                return;
            }

            if (_fpsMonitor?.ConsumerExited == true)
            {
                StopFpsMonitoring();
                _nextFpsMonitoringStartAttemptUtc = DateTime.UtcNow + FpsStartRetryDelay;
            }

            if (_fpsMonitor == null && (_fpsTraceAccessDenied || _fpsMonitoringStartFailures >= MaximumFpsStartFailures))
            {
                _fpsTimer.Stop();
                return;
            }

            int safeInterval = ValueHelper.ClampInt(intervalMilliseconds, FrameGraphRefreshIntervalMilliseconds, 10000);
            if (_fpsTimer.Interval != safeInterval)
                _fpsTimer.Interval = safeInterval;
            if (!_fpsTimer.Enabled)
            {
                _fpsMonitor?.UpdateForegroundProcess();
                _fpsTimer.Start();
            }

            if (_fpsMonitor == null)
            {
                if (DateTime.UtcNow < _nextFpsMonitoringStartAttemptUtc)
                    return;

                var monitor = new ForegroundFpsMonitor();
                if (!monitor.Start())
                {
                    string failure = monitor.StartupFailure;
                    _fpsTraceAccessDenied = monitor.StartupAccessDenied;
                    monitor.Dispose();

                    if (_fpsTraceAccessDenied)
                    {
                        _fpsTimer.Stop();
                        Trace.WriteLine("FPS telemetry unavailable: " + failure +
                            " Windows requires an elevated process or a user authorized to control ETW sessions.");
                        return;
                    }

                    _fpsMonitoringStartFailures++;
                    _nextFpsMonitoringStartAttemptUtc = DateTime.UtcNow + FpsStartRetryDelay;
                    if (_fpsMonitoringStartFailures >= MaximumFpsStartFailures)
                        _fpsTimer.Stop();
                    Trace.WriteLine(_fpsMonitoringStartFailures < MaximumFpsStartFailures
                        ? "FPS monitoring start failed (" + failure + "); retry will be allowed after " +
                          FpsStartRetryDelay.TotalSeconds + " seconds."
                        : "FPS monitoring start failed (" + failure + "); retry limit reached for this OSD session.");
                    return;
                }

                monitor.SetFrameStatisticsEnabled(collectOnePercentLow, collectTiming);
                _fpsMonitor = monitor;
                _fpsMonitoringStartFailures = 0;
                _nextFpsMonitoringStartAttemptUtc = DateTime.MinValue;
                _fpsMonitor.UpdateForegroundProcess();
                _lastFpsForegroundRefresh = Stopwatch.GetTimestamp();
                _fpsMonitor.FlushIfNeeded(Math.Max(FrameGraphCaptureIntervalMilliseconds, safeInterval));
            }
            else _fpsMonitor.SetFrameStatisticsEnabled(collectOnePercentLow, collectTiming);
        }

        private void FpsTimer_Tick(object sender, EventArgs e)
        {
            if (_isShutdownInitiated || _resourcesDisposed || IsDisposed || !IsHandleCreated)
            {
                StopFpsMonitoring();
                return;
            }

            if (TelemetryPaused)
                return;

            OsdConfiguration displayConfiguration = _osdPreviewConfiguration ?? _osdConfiguration;
            SynchronizeFrameCapture();
            int intervalMilliseconds = _fpsTimer.Interval;
            if (_fpsMonitor == null) return;

            long now = Stopwatch.GetTimestamp();
            bool osdVisible = OsdNeedsFrameCapture;
            bool graphVisible = osdVisible && displayConfiguration.ShowFrameTimeGraph;
            // Smooth graph presentation does not need faster foreground polling,
            // history sampling, numeric updates or ETW flushes on every paint.
            if (!graphVisible || _lastFpsForegroundRefresh == 0 ||
                (now - _lastFpsForegroundRefresh) * 1000d / Stopwatch.Frequency >= 250)
            {
                _fpsMonitor.UpdateForegroundProcess();
                _lastFpsForegroundRefresh = now;
            }
            _fpsMonitor.FlushIfNeeded(graphVisible ? FrameGraphCaptureIntervalMilliseconds : intervalMilliseconds);
            bool refreshOsd = osdVisible && FrameOsdRefreshDue(displayConfiguration, now);
            bool recordHistory = HistoryRecording && (_lastFrameHistoryRefresh == 0 ||
                (now - _lastFrameHistoryRefresh) * 1000d / Stopwatch.Frequency >= 250);
            if (!graphVisible || refreshOsd || recordHistory || _lastFrameStatisticsRefresh == 0 ||
                (now - _lastFrameStatisticsRefresh) * 1000d / Stopwatch.Frequency >= FrameGraphCaptureIntervalMilliseconds)
                ReadFrameStatistics(displayConfiguration, graphVisible);
            // A stream reset must clear old displayed values without waiting for
            // their normal refresh interval. Capture and history keep their own rate.
            refreshOsd |= osdVisible && FrameOsdRefreshDue(displayConfiguration, now);
            if (recordHistory)
            {
                RecordFrameHistory(displayConfiguration);
                _lastFrameHistoryRefresh = now;
            }
            if (refreshOsd)
            {
                BeginFrameOsdRefresh(displayConfiguration, now);
                RefreshFpsOsdMetric(displayConfiguration);
            }
            else if (graphVisible)
            {
                _displayedFrameMetrics["FrameTimeGraph"] = CreateFrameMetric(displayConfiguration, "FrameTimeGraph");
                RefreshFpsOsdMetric(displayConfiguration, graphOnly: true);
            }
        }

        private void RefreshFpsOsdMetric(OsdConfiguration configuration, bool graphOnly = false)
        {
            if (_osdOverlay == null || _osdOverlay.IsDisposed || !_osdOverlay.Visible || _lastOsdMetrics == null) return;
            for (int row = 0; row < _lastOsdMetrics.Count; row++)
            {
                OsdMetric current = _lastOsdMetrics[row];
                if (graphOnly && current.Key != "FrameTimeGraph") continue;
                if (current.Members == null)
                {
                    if (OsdMetricDefinitions.IsFrameMetric(current.Key))
                        _lastOsdMetrics[row] = GetDisplayedFrameMetric(configuration, current.Key);
                }
                else
                {
                    if (!current.Members.Any(metric => OsdMetricDefinitions.IsFrameMetric(metric.Key))) continue;
                    var members = current.Members.Select(metric => OsdMetricDefinitions.IsFrameMetric(metric.Key)
                        ? GetDisplayedFrameMetric(configuration, metric.Key) : metric).ToList();
                    _lastOsdMetrics[row] = new OsdMetric(current.Label, "") { Key = current.Key, Style = members[0].Style, Members = members };
                }
            }
            _osdOverlay.UpdateDisplay(configuration, _lastOsdMetrics, Screen.FromControl(this).WorkingArea);
        }
        private decimal GetEffectiveFpsRefreshIntervalSeconds(OsdConfiguration configuration)
        {
            decimal interval = configuration?.FpsRefreshIntervalSeconds ?? GetSelectedRefreshInterval();
            interval = ValueHelper.ClampDecimal(
                interval,
                MinimumRefreshIntervalSeconds,
                MaximumRefreshIntervalSeconds);
            return Math.Round(interval * 4M, MidpointRounding.AwayFromZero) / 4M;
        }

        private int GetEffectiveFpsRefreshIntervalMilliseconds(OsdConfiguration configuration)
        {
            return (int)(GetEffectiveFpsRefreshIntervalSeconds(configuration) * 1000M);
        }

        private void StopFpsMonitoring()
        {
            _frameValueDigits.Clear();
            _latestFrameStatistics = default(FrameStatistics);
            _lastFrameStatisticsRefresh = _lastFpsForegroundRefresh = _lastFrameHistoryRefresh = 0;
            try
            {
                _fpsTimer.Stop();
            }
            catch (ObjectDisposedException)
            {
                // Shutdown may already own the timer.
            }

            ForegroundFpsMonitor monitor = _fpsMonitor;
            _fpsMonitor = null;
            _fpsMonitoringStartFailures = 0;
            _nextFpsMonitoringStartAttemptUtc = DateTime.MinValue;
            monitor?.Dispose();
        }

        internal bool CanRegisterOsdHotkey(OsdHotkeyModifiers modifiers, Keys key)
        {
            if (!OsdHotkeyHelper.IsValid(modifiers, key) || !IsHandleCreated || IsDisposed)
                return false;

            if (_osdHotkeyRegistered &&
                _registeredOsdHotkeyModifiers == modifiers &&
                _registeredOsdHotkeyKey == key)
                return true;

            if (_fpsLimiterHotkeyRegistered && _registeredFpsLimiterHotkeyModifiers == modifiers &&
                _registeredFpsLimiterHotkeyKey == (key & Keys.KeyCode))
                return true; // OSD takes priority only when its edited configuration is saved.

            bool registered = RegisterHotKey(
                Handle,
                OsdHotkeyTestId,
                (uint)modifiers | ModNoRepeat,
                (uint)key);

            if (registered)
                UnregisterHotKey(Handle, OsdHotkeyTestId);

            return registered;
        }

        private bool ApplyOsdHotkeyRegistration(bool showError)
        {
            UnregisterOsdHotkey();

            if (!_osdConfiguration.HotkeyEnabled || !IsHandleCreated || IsDisposed || _isShutdownInitiated)
                return true;

            OsdHotkeyModifiers modifiers = (OsdHotkeyModifiers)_osdConfiguration.HotkeyModifiers;
            Keys key = (Keys)_osdConfiguration.HotkeyKey & Keys.KeyCode;
            if (!OsdHotkeyHelper.IsValid(modifiers, key))
                return false;

            GiveOsdHotkeyPriority(modifiers, key);
            _osdHotkeyRegistered = RegisterHotKey(
                Handle,
                OsdHotkeyId,
                (uint)modifiers | ModNoRepeat,
                (uint)key);

            if (_osdHotkeyRegistered)
            {
                _registeredOsdHotkeyModifiers = modifiers;
                _registeredOsdHotkeyKey = key;
                return true;
            }

            if (showError)
            {
                MessageBox.Show(
                    this,
                    "Windows could not register the selected OSD hotkey. It may already be in use by another application.",
                    "OSD Hotkey",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }

            return false;
        }

        private void UnregisterOsdHotkey()
        {
            if (_osdHotkeyRegistered && IsHandleCreated)
                UnregisterHotKey(Handle, OsdHotkeyId);

            _osdHotkeyRegistered = false;
            _registeredOsdHotkeyModifiers = OsdHotkeyModifiers.None;
            _registeredOsdHotkeyKey = Keys.None;
        }

        private void ToggleOsdFromHotkey()
        {
            if (_isShutdownInitiated || _resourcesDisposed || osdEnable == null || osdEnable.IsDisposed)
                return;

            osdEnable.Checked = !osdEnable.Checked;
        }

        private static float? GetCurrentKnownTemperature(ISensor sensor)
        {
            return TemperatureFormatHelper.IsValidTemp(sensor?.Value)
                ? sensor.Value
                : (float?)null;
        }

        private void RefreshTrayIconsFromCurrentValues(float? cpuTemp, float? gpuTemp)
        {
            ResetTrayCache();
            UpdateAllTrayIcons(cpuTemp, gpuTemp);
        }

        private void CpuIndexSelect_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_isInitializingHardwareSelectors)
                return;

            if (!ApplySelectedCpuHardwareFromCurrentIndex(updateHardware: true))
                return;

            ResetCpuTemperatureDisplayState();

            TempTimer_Tick(this, EventArgs.Empty);
        }

        private void CpuTempSensorSelect_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_isInitializingHardwareSelectors || _isInitializingTemperatureSensorSelectors || _selectedCpuHardware == null)
                return;

            _cpuTempSensor = GetConfiguredTemperatureSensor(cpuTempSensorSelect, _selectedCpuHardware, isCpu: true);
            _savedCpuTemperatureSensorIdentifier = GetSelectedTemperatureSensorIdentifier(cpuTempSensorSelect);
            ResetCpuTemperatureDisplayState();
            TempTimer_Tick(this, EventArgs.Empty);
        }

        private void GpuIndexSelect_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_isInitializingHardwareSelectors)
                return;

            if (!ApplySelectedGpuHardwareFromCurrentIndex(updateHardware: true))
                return;

            ResetGpuTemperatureDisplayState();

            TempTimer_Tick(this, EventArgs.Empty);
        }

        private void GpuTempSensorSelect_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_isInitializingHardwareSelectors || _isInitializingTemperatureSensorSelectors || _selectedGpuHardware == null)
                return;

            _gpuTempSensor = GetConfiguredTemperatureSensor(gpuTempSensorSelect, _selectedGpuHardware, isCpu: false);
            _savedGpuTemperatureSensorIdentifier = GetSelectedTemperatureSensorIdentifier(gpuTempSensorSelect);
            ResetGpuTemperatureDisplayState();
            TempTimer_Tick(this, EventArgs.Empty);
        }

        private void CpuConfigButton_Click(object sender, EventArgs e)
        {
            using (var config = new HardwareSelectionConfig(this, isCpu: true))
                config.ShowDialog(this);
        }

        private void GpuConfigButton_Click(object sender, EventArgs e)
        {
            using (var config = new HardwareSelectionConfig(this, isCpu: false))
                config.ShowDialog(this);
        }

        internal List<string> GetHardwareSelectionNames(bool isCpu)
        {
            List<IHardware> hardwares = isCpu ? _cpuHardwares : _gpuHardwares;

            if (hardwares == null)
                return new List<string>();

            return hardwares
                .Select((hardware, index) => string.IsNullOrWhiteSpace(hardware?.Name)
                    ? $"{(isCpu ? "CPU" : "GPU")} {index}"
                    : $"{index}: {HardwareReportFormatHelper.Safe(hardware.Name)}")
                .ToList();
        }

        internal int GetSelectedHardwareIndex(bool isCpu)
        {
            return isCpu ? cpuIndexSelect.SelectedIndex : gpuIndexSelect.SelectedIndex;
        }

        internal List<TemperatureSensorOption> GetTemperatureSensorOptions(bool isCpu, int hardwareIndex)
        {
            List<IHardware> hardwares = isCpu ? _cpuHardwares : _gpuHardwares;
            var options = new List<TemperatureSensorOption> { new TemperatureSensorOption(null, "Auto") };

            if (hardwares == null || hardwareIndex < 0 || hardwareIndex >= hardwares.Count)
                return options;

            options.AddRange(GetTemperatureSensorsForSelection(hardwares[hardwareIndex])
                .Select(sensor => new TemperatureSensorOption(sensor, sensor.Name)));
            return options;
        }

        internal string GetSelectedTemperatureSensorIdentifier(bool isCpu)
        {
            return GetSelectedTemperatureSensorIdentifier(isCpu ? cpuTempSensorSelect : gpuTempSensorSelect);
        }

        internal void ApplyHardwareSelection(bool isCpu, int hardwareIndex, string sensorIdentifier)
        {
            List<IHardware> hardwares = isCpu ? _cpuHardwares : _gpuHardwares;

            if (hardwares == null || hardwareIndex < 0 || hardwareIndex >= hardwares.Count)
                return;

            _isInitializingHardwareSelectors = true;

            try
            {
                if (isCpu)
                {
                    _savedCpuTemperatureSensorIdentifier = sensorIdentifier ?? string.Empty;
                    cpuIndexSelect.SelectedIndex = hardwareIndex;

                    if (!ApplySelectedCpuHardwareFromCurrentIndex(updateHardware: true))
                        return;

                    ResetCpuTemperatureDisplayState();
                }
                else
                {
                    _savedGpuTemperatureSensorIdentifier = sensorIdentifier ?? string.Empty;
                    gpuIndexSelect.SelectedIndex = hardwareIndex;

                    if (!ApplySelectedGpuHardwareFromCurrentIndex(updateHardware: true))
                        return;

                    ResetGpuTemperatureDisplayState();
                }
            }
            finally
            {
                _isInitializingHardwareSelectors = false;
            }

            if (_settingsLoaded)
                SaveSettings();

            TempTimer_Tick(this, EventArgs.Empty);
        }

        private void ResetCpuTemperatureDisplayState()
        {
            _cpuInvalidSensorCycles = 0;
            _cpuMinTemp = float.MaxValue;
            _cpuMaxTemp = float.MinValue;
            _lastCpuTempText = null;
            _cpuHotAlertRaised = false;
            _nextTemperatureAlertUtc = DateTime.MinValue;
            UpdateTemperatureTrayCheckboxAvailability();
        }

        private void ResetGpuTemperatureDisplayState()
        {
            _gpuInvalidSensorCycles = 0;
            _gpuMinTemp = float.MaxValue;
            _gpuMaxTemp = float.MinValue;
            _lastGpuTempText = null;
            _gpuHotAlertRaised = false;
            _nextTemperatureAlertUtc = DateTime.MinValue;
            UpdateTemperatureTrayCheckboxAvailability();
        }

        private bool ApplySelectedCpuHardwareFromCurrentIndex(bool updateHardware)
        {
            if (cpuIndexSelect.SelectedIndex < 0 ||
                _cpuHardwares == null ||
                cpuIndexSelect.SelectedIndex >= _cpuHardwares.Count)
                return false;

            _selectedCpuHardware = _cpuHardwares[cpuIndexSelect.SelectedIndex];
            SetupSelectedCpuHardware(updateHardware);

            _selectedCpuIdentifier = _selectedCpuHardware.Identifier.ToString();

            return true;
        }

        private bool ApplySelectedGpuHardwareFromCurrentIndex(bool updateHardware)
        {
            if (gpuIndexSelect.SelectedIndex < 0 ||
                _gpuHardwares == null ||
                gpuIndexSelect.SelectedIndex >= _gpuHardwares.Count)
                return false;

            _selectedGpuHardware = _gpuHardwares[gpuIndexSelect.SelectedIndex];
            SetupSelectedGpuHardware(updateHardware);

            _selectedGpuIdentifier = _selectedGpuHardware.Identifier.ToString();

            return true;
        }

        private void SetupSelectedCpuHardware(bool updateHardware)
        {
            string hardwareName = HardwareReportFormatHelper.Safe(_selectedCpuHardware.Name);
            cpuName.Text = hardwareName;

            if (updateHardware)
            {
                lock (_hardwareUpdateLock)
                    UpdateHardwareRecursive(_selectedCpuHardware);
            }

            PopulateTemperatureSensorSelector(cpuTempSensorSelect, _selectedCpuHardware, _savedCpuTemperatureSensorIdentifier);
            _cpuTempSensor = GetConfiguredTemperatureSensor(cpuTempSensorSelect, _selectedCpuHardware, isCpu: true);
            _cpuInvalidSensorCycles = 0;

            if (updateHardware)
                UpdateHardwareBrandImages();
        }

        private void SetupSelectedGpuHardware(bool updateHardware)
        {
            string hardwareName = HardwareReportFormatHelper.Safe(_selectedGpuHardware.Name);
            gpuName.Text = hardwareName;

            if (updateHardware)
            {
                lock (_hardwareUpdateLock)
                    UpdateHardwareRecursive(_selectedGpuHardware);
            }

            PopulateTemperatureSensorSelector(gpuTempSensorSelect, _selectedGpuHardware, _savedGpuTemperatureSensorIdentifier);
            _gpuTempSensor = GetConfiguredTemperatureSensor(gpuTempSensorSelect, _selectedGpuHardware, isCpu: false);
            _gpuInvalidSensorCycles = 0;

            if (updateHardware)
                UpdateHardwareBrandImages();
        }

        private void PopulateTemperatureSensorSelector(ComboBox selector, IHardware hardware, string savedSensorIdentifier)
        {
            _isInitializingTemperatureSensorSelectors = true;
            selector.BeginUpdate();

            try
            {
                selector.Items.Clear();
                selector.Items.Add(new TemperatureSensorOption(null, "Auto"));

                foreach (ISensor sensor in GetTemperatureSensorsForSelection(hardware))
                    selector.Items.Add(new TemperatureSensorOption(sensor, sensor.Name));

                int selectedIndex = FindTemperatureSensorIndex(selector, savedSensorIdentifier);
                selector.SelectedIndex = selectedIndex >= 0 ? selectedIndex : 0;
                selector.Enabled = selector.Items.Count > 1;
            }
            finally
            {
                selector.EndUpdate();
                _isInitializingTemperatureSensorSelectors = false;
            }
        }

        private static List<ISensor> GetTemperatureSensorsForSelection(IHardware hardware)
        {
            if (hardware == null)
                return new List<ISensor>();

            return hardware.Sensors
                .Concat(EnumerateTemperatureSensorsRecursive(hardware.SubHardware))
                .Where(sensor => sensor != null && sensor.SensorType == SensorType.Temperature)
                .GroupBy(sensor => sensor.Identifier.ToString(), StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .OrderBy(GetTemperatureSensorPriority)
                .ThenBy(sensor => sensor.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static int GetTemperatureSensorPriority(ISensor sensor)
        {
            string name = sensor?.Name ?? string.Empty;

            if (name.IndexOf("Package", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("Tctl", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("Tdie", StringComparison.OrdinalIgnoreCase) >= 0)
                return 0;

            if (name.IndexOf("Hot Spot", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("Hotspot", StringComparison.OrdinalIgnoreCase) >= 0)
                return 1;

            if (name.IndexOf("Core", StringComparison.OrdinalIgnoreCase) >= 0)
                return 2;

            return 3;
        }

        private static int FindTemperatureSensorIndex(ComboBox selector, string sensorIdentifier)
        {
            if (string.IsNullOrWhiteSpace(sensorIdentifier))
                return 0;

            for (int i = 1; i < selector.Items.Count; i++)
            {
                if (selector.Items[i] is TemperatureSensorOption option &&
                    string.Equals(option.Identifier, sensorIdentifier, StringComparison.OrdinalIgnoreCase))
                    return i;
            }

            return 0;
        }

        private static string GetSelectedTemperatureSensorIdentifier(ComboBox selector)
        {
            return (selector?.SelectedItem as TemperatureSensorOption)?.Identifier ?? string.Empty;
        }

        private static ISensor GetConfiguredTemperatureSensor(ComboBox selector, IHardware hardware, bool isCpu)
        {
            ISensor sensor = (selector?.SelectedItem as TemperatureSensorOption)?.Sensor;
            if (sensor != null)
                return sensor;

            return isCpu
                ? SelectPreferredCpuTemperatureSensor(hardware)
                : SelectPreferredGpuTemperatureSensor(hardware);
        }

        internal sealed class TemperatureSensorOption
        {
            public TemperatureSensorOption(ISensor sensor, string displayName)
            {
                Sensor = sensor;
                Identifier = sensor?.Identifier.ToString() ?? string.Empty;
                DisplayName = displayName;
            }

            public ISensor Sensor { get; }
            public string Identifier { get; }
            public string DisplayName { get; }

            public override string ToString() => DisplayName;
        }

        private static ISensor SelectPreferredCpuTemperatureSensor(IHardware cpuHardware)
        {
            var tempSensors = cpuHardware.Sensors
                .Where(s => s.SensorType == SensorType.Temperature)
                .ToList();

            ISensor rootSensor = SelectPreferredCpuTemperatureSensorFromCandidates(tempSensors);

            if (IsUsableTemperatureSensor(rootSensor))
                return rootSensor;

            var fallbackSensors = EnumerateTemperatureSensorsRecursive(cpuHardware.SubHardware)
                .Where(IsUsableTemperatureSensor)
                .ToList();

            return SelectPreferredCpuTemperatureSensorFromCandidates(fallbackSensors);
        }

        private static ISensor SelectPreferredGpuTemperatureSensor(IHardware gpuHardware)
        {
            var tempSensors = gpuHardware.Sensors
                .Where(s => s.SensorType == SensorType.Temperature)
                .ToList();

            ISensor rootSensor = SelectPreferredGpuTemperatureSensorFromCandidates(tempSensors);

            if (IsUsableTemperatureSensor(rootSensor))
                return rootSensor;

            var fallbackSensors = EnumerateTemperatureSensorsRecursive(gpuHardware.SubHardware)
                .Where(IsUsableTemperatureSensor)
                .ToList();

            return SelectPreferredGpuTemperatureSensorFromCandidates(fallbackSensors);
        }

        private void RefreshCpuFallbackSensorHardware()
        {
            IHardware sensorHardware = _cpuTempSensor?.Hardware;

            if (sensorHardware == null || ReferenceEquals(sensorHardware, _selectedCpuHardware))
                return;

            sensorHardware.Update();
        }

        private void RefreshUnavailableTemperatureSensors()
        {
            const int RescanAfterInvalidCycles = 3;

            if (IsUsableTemperatureSensor(_cpuTempSensor))
            {
                _cpuInvalidSensorCycles = 0;
            }
            else if (++_cpuInvalidSensorCycles >= RescanAfterInvalidCycles && _selectedCpuHardware != null)
            {
                lock (_hardwareUpdateLock)
                    _cpuTempSensor = GetConfiguredTemperatureSensor(cpuTempSensorSelect, _selectedCpuHardware, isCpu: true);
                _cpuInvalidSensorCycles = 0;
            }

            if (IsUsableTemperatureSensor(_gpuTempSensor))
            {
                _gpuInvalidSensorCycles = 0;
            }
            else if (++_gpuInvalidSensorCycles >= RescanAfterInvalidCycles && _selectedGpuHardware != null)
            {
                lock (_hardwareUpdateLock)
                    _gpuTempSensor = GetConfiguredTemperatureSensor(gpuTempSensorSelect, _selectedGpuHardware, isCpu: false);
                _gpuInvalidSensorCycles = 0;
            }
        }

        private static int GetSavedHardwareIndex(List<IHardware> hardwares, string savedIdentifier, int fallbackIndex)
        {
            if (hardwares == null || hardwares.Count == 0)
                return 0;

            if (!string.IsNullOrWhiteSpace(savedIdentifier))
            {
                int identifierIndex = hardwares.FindIndex(h =>
                    h != null && string.Equals(h.Identifier.ToString(), savedIdentifier, StringComparison.OrdinalIgnoreCase));
                if (identifierIndex >= 0)
                    return identifierIndex;
            }

            return fallbackIndex >= 0 && fallbackIndex < hardwares.Count ? fallbackIndex : 0;
        }

        private static IEnumerable<ISensor> EnumerateTemperatureSensorsRecursive(IEnumerable<IHardware> hardwares)
        {
            foreach (IHardware hardware in hardwares)
            {
                if (hardware == null)
                    continue;

                foreach (ISensor sensor in hardware.Sensors)
                {
                    if (sensor.SensorType == SensorType.Temperature)
                        yield return sensor;
                }

                foreach (ISensor sensor in EnumerateTemperatureSensorsRecursive(hardware.SubHardware))
                    yield return sensor;
            }
        }

        private bool PromptForElevationAtStartupIfNeeded()
        {
            if (_sensorElevationPromptShown || IsRunningAsAdministrator() || _isShutdownInitiated || _resourcesDisposed)
                return true;

            _sensorElevationPromptShown = true;

            bool shouldConfirmConfiguredElevation =
                _requireStartupElevationConsent && IsStartMinimizedWithAdminRights;

            if (minimizeOnStart.Checked && !shouldConfirmConfiguredElevation)
                return !IsStartMinimizedWithAdminRights || !RestartElevatedAndClose();

            return PromptForElevationWithUserConsent();
        }

        private bool PromptForElevationWithUserConsent()
        {
            if (IsRunningAsAdministrator() || _isShutdownInitiated || _resourcesDisposed)
                return true;

            DialogResult result = MessageBox.Show(
                this,
                "TrayTemps can read more complete hardware sensor data when run as administrator.\n\n" +
                "If you continue without administrator rights, some temperatures, storage health data, or hardware details may be missing, partial, or less reliable.\n\n" +
                "Restart TrayTemps as administrator now?",
                "Sensor Access",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);

            if (result != DialogResult.Yes)
                return true;
                

            if (!RestartElevatedAndClose())
            {
                MessageBox.Show(
                    this,
                    "Windows did not allow the elevated restart.",
                    "Elevation Cancelled",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);

                return true;
            }
           
            return false;
        }

        private bool HandleDeferredPawnIoPrompt()
        {
            if (!_deferPawnIoPrompt || _isShutdownInitiated || _resourcesDisposed || IsDisposed)
                return true;

            _deferPawnIoPrompt = false;

            PawnIoStartupAction pawnIoAction = PawnIoSetupHelper.EnsureCompatibleInstallation();

            if (pawnIoAction == PawnIoStartupAction.ExitApplication)
            {
                Close();
                return false;
            }

            if (pawnIoAction == PawnIoStartupAction.RestartApplication)
            {
                if (RestartElevatedAndClose(preserveStartupVisibility: false))
                    return false;

                MessageBox.Show(
                    this,
                    "PawnIO was installed, but Windows did not allow TrayTemps to restart with administrator rights. " +
                    "TrayTemps will continue normally with the sensors and WMI fallbacks currently available.",
                    "TrayTemps Restart Failed",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);

                _sensorElevationPromptShown = true;
                return true;
            }

            if (pawnIoAction == PawnIoStartupAction.ContinueWithElevationConsent &&
                IsStartMinimizedWithAdminRights)
            {
                return PromptForElevationWithUserConsent();
            }

            return true;
        }

        private static bool IsUsableTemperatureSensor(ISensor sensor)
        {
            return TemperatureFormatHelper.IsValidTemp(sensor?.Value);
        }

        private CpuMonitoringStatus GetCpuMonitoringStatus()
        {
            return CpuMonitoringStatusHelper.GetStatus(
                _wmiCpuDisplayNames,
                _wmiCpuCount,
                _cpuHardwares?.Count ?? 0,
                IsUsableTemperatureSensor(_cpuTempSensor));
        }

        private static ISensor SelectPreferredCpuTemperatureSensorFromCandidates(List<ISensor> tempSensors)
        {
            return
                tempSensors.FirstOrDefault(s =>
                    s.Name.IndexOf("Package", StringComparison.OrdinalIgnoreCase) >= 0)

                ?? tempSensors.FirstOrDefault(s =>
                    s.Name.IndexOf("Tctl", StringComparison.OrdinalIgnoreCase) >= 0)

                ?? tempSensors.FirstOrDefault(s =>
                    s.Name.IndexOf("Core Max", StringComparison.OrdinalIgnoreCase) >= 0)

                ?? tempSensors
                    .OrderByDescending(s => s.Value ?? 0)
                    .FirstOrDefault();
        }

        private static ISensor SelectPreferredGpuTemperatureSensorFromCandidates(List<ISensor> tempSensors)
        {
            return
                tempSensors.FirstOrDefault(s =>
                    s.Name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase))

                ?? tempSensors.FirstOrDefault(s =>
                    s.Name.Equals("GPU", StringComparison.OrdinalIgnoreCase))

                ?? tempSensors.FirstOrDefault(s =>
                    s.Name.IndexOf("Core", StringComparison.OrdinalIgnoreCase) >= 0)

                ?? tempSensors.FirstOrDefault(s =>
                    s.Name.IndexOf("Hot Spot", StringComparison.OrdinalIgnoreCase) >= 0)

                ?? tempSensors
                    .OrderByDescending(s => s.Value ?? 0)
                    .FirstOrDefault();
        }

        private void UpdateStorageDetailsText()
        {
            List<string> storageNames = _wmiStorageDisplayNames != null && _wmiStorageDisplayNames.Count > 0
                ? _wmiStorageDisplayNames
                : ComponentDisplayNameHelper.GetLhmDisplayNames(_storageHardwares);

            storageDetails.Text = ComponentDisplayNameHelper.FormatDisplayNames(storageNames, "No Disk found");
        }

        private void UpdateCpuModelText()
        {
            cpuModel.Text = ComponentDisplayNameHelper.FormatDisplayNames(
                ComponentDisplayNameHelper.MergeComponentDisplayNames(
                    _wmiCpuDisplayNames,
                    ComponentDisplayNameHelper.GetLhmDisplayNames(_cpuHardwares),
                    isCpu: true),
                _wmiCpuCount > 0 ? "Unknown CPU" : "No CPU found");
        }

        private void UpdateGpuModelText()
        {
            gpuModel.Text = ComponentDisplayNameHelper.FormatDisplayNames(
                ComponentDisplayNameHelper.MergeComponentDisplayNames(
                    _wmiGpuDisplayNames,
                    ComponentDisplayNameHelper.GetLhmDisplayNames(_gpuHardwares),
                    isCpu: false),
                "No GPU found");
        }

        private void ApplyWmiCpuFallbackDisplay()
        {
            CpuMonitoringStatus status = GetCpuMonitoringStatus();
            UpdateCpuModelText();
            cpuName.Text = status.WmiDisplayName ?? "No CPU found";
            PopulateTemperatureSensorSelector(cpuTempSensorSelect, null, null);
            _selectedCpuHardware = null;
            _cpuTempSensor = null;
            cpuConfigButton.Enabled = status.SensorConfigurationAvailable;
            ResetCpuTemperatureDisplayState();
            RefreshTemperatureDisplayFromCurrentValues();
        }

        private void ApplyWmiGpuFallbackDisplay()
        {
            UpdateGpuModelText();
            gpuName.Text = _wmiGpuDisplayNames.Count == 1 ? _wmiGpuDisplayNames[0] : "Graphics Adapters";
            PopulateTemperatureSensorSelector(gpuTempSensorSelect, null, null);
            _selectedGpuHardware = null;
            _gpuTempSensor = null;
        }

        private void CpuColorValue_Click(object sender, EventArgs e)
        {
            HandleTrayColorSelection(cpuColorValue, resetCpuTrayCacheText: true, resetGpuTrayCacheText: false);
        }

        private void GpuColorValue_Click(object sender, EventArgs e)
        {
            HandleTrayColorSelection(gpuColorValue, resetCpuTrayCacheText: false, resetGpuTrayCacheText: true);
        }

        private void HandleTrayColorSelection(Button targetButton, bool resetCpuTrayCacheText, bool resetGpuTrayCacheText)
        {
            using (ColorDialog cd = new ColorDialog())
            {
                cd.Color = targetButton.BackColor;
                if (cd.ShowDialog() == DialogResult.OK)
                {
                    targetButton.BackColor = cd.Color;

                    RefreshDisplaySettingPreview(resetCpuTrayCacheText, resetGpuTrayCacheText);
                }
            }
        }

        #endregion

        #region [ Hardware Details Dialogs ]

        // =========================
        // UI Entry Points
        // =========================

        public async void CpuModel_Click(object sender, EventArgs e)
        {
            IHardware selectedHardware = _selectedCpuHardware;
            string FormatReport(HardwareDiscoveryResult info) => HardwareCpuInfoQueryHelper.FormatCpuDetails(
                info.Details, selectedHardware != null, selectedHardware?.Name, selectedHardware?.Identifier.ToString());
            int cpuCount = ComponentDisplayNameHelper.MergeComponentDisplayNames(
                _wmiCpuDisplayNames,
                ComponentDisplayNameHelper.GetLhmDisplayNames(_cpuHardwares),
                isCpu: true).Count;
            string dialogTitle = HardwareDialogTextHelper.GetCategoryDialogTitle(
                HardwareDialogTextHelper.GetComponentDisplayName(selectedHardware, cpuModel.Text, "CPU"),
                "Processors",
                cpuCount);

            await HardwareDialogCoordinator.ShowHardwareDialogFromClickAsync(
                this,
                "CpuModel_Click",
                dialogTitle,
                "CPU",
                BuildInitialHardwareDialogText("CPU", cpuModel.Text),
                async () => FormatReport(await GetCpuInfoTask().ConfigureAwait(false)),
                _hardwareUpdateLock,
                UpdateHardwareForDialog,
                RegisterHardwareDialog,
                UnregisterHardwareDialog,
                () => _isShutdownInitiated,
                IsLightModeEnabled,
                selectedHardware,
                refreshDetails: () => RefreshHardwareReportAsync("CPU",
                    () => StartHardwareInfoTask("CPU", () => HardwareCpuInfoQueryHelper.GetCpuInfo(QueryHardwareInventory), reportErrors: true),
                    task => _cpuInfoTask = task, ApplyCpuInventory, FormatReport));
        }

        public async void GpuModel_Click(object sender, EventArgs e)
        {
            IHardware selectedHardware = _selectedGpuHardware;
            string FormatReport(HardwareDiscoveryResult info) => HardwareGpuInfoQueryHelper.FormatGpuDetails(
                info.Details, selectedHardware?.Name, selectedHardware?.Identifier.ToString());
            async Task<string> ReadReport()
            {
                var task = GetGpuInfoTask();
                var info = await task;
                var latest = GetGpuInfoTask();
                return FormatReport(ReferenceEquals(task, latest) ? info : await latest);
            }
            int gpuCount = ComponentDisplayNameHelper.MergeComponentDisplayNames(
                _wmiGpuDisplayNames,
                ComponentDisplayNameHelper.GetLhmDisplayNames(_gpuHardwares),
                isCpu: false).Count;
            string specificName = selectedHardware?.Name ?? _wmiGpuDisplayNames.FirstOrDefault() ?? gpuModel.Text;
            string dialogTitle = HardwareDialogTextHelper.GetCategoryDialogTitle(specificName, "Graphics Adapters", gpuCount);

            HardwareDetailsDialog dialog = await HardwareDialogCoordinator.ShowHardwareDialogFromClickAsync(
                this,
                "GpuModel_Click",
                dialogTitle,
                "GPU",
                BuildInitialHardwareDialogText("GPU", gpuModel.Text),
                ReadReport,
                _hardwareUpdateLock,
                UpdateHardwareForDialog,
                RegisterHardwareDialog,
                UnregisterHardwareDialog,
                () => _isShutdownInitiated,
                IsLightModeEnabled,
                selectedHardware,
                refreshDetails: () => RefreshHardwareReportAsync("GPU",
                    () => StartHardwareInfoTask("GPU", () => HardwareGpuInfoQueryHelper.GetGpuInfo(QueryHardwareInventory), reportErrors: true),
                    task => _gpuInfoTask = task, ApplyGpuInventory, FormatReport));
            if (dialog != null && !dialog.IsDisposed)
                _gpuDisplayReports[dialog] = ReadReport;
        }

        public async void RamDetails_Click(object sender, EventArgs e)
        {
            string dialogTitle = HardwareDialogTextHelper.GetCategoryDialogTitle("System Memory", "Memory", _wmiRamModuleCount);
            Task<IHardware> memoryTask = EnsureMemoryHardwareAvailableAsync();
            IHardware memoryHardware = memoryTask.Status == TaskStatus.RanToCompletion ? memoryTask.Result : null;
            IHardware liveMemoryHardware = HasAvailableSensors(memoryHardware) ? memoryHardware : null;

            HardwareDetailsDialog dialog = await HardwareDialogCoordinator.ShowHardwareDialogFromClickAsync(
                this,
                "RamDetails_Click",
                dialogTitle,
                "RAM",
                BuildInitialHardwareDialogText("RAM", ramDetails.Text),
                async () => (await GetRamInfoTask().ConfigureAwait(false)).Details,
                _hardwareUpdateLock,
                UpdateHardwareForDialog,
                RegisterHardwareDialog,
                UnregisterHardwareDialog,
                () => _isShutdownInitiated,
                IsLightModeEnabled,
                liveMemoryHardware,
                refreshDetails: () => RefreshHardwareReportAsync("RAM",
                    () => StartHardwareInfoTask("RAM", () => HardwareInfoQueryHelper.GetRamInfo(QueryHardwareInventory), reportErrors: true),
                    task => _ramInfoTask = task, ApplyRamInventory));

            if (dialog != null && liveMemoryHardware == null)
            {
                memoryHardware = await memoryTask;

                if (!dialog.IsDisposed && HasAvailableSensors(memoryHardware))
                {
                    dialog.SetLiveTextFactory(HardwareDialogCoordinator.BuildLiveTextFactory(
                        null,
                        memoryHardware,
                        _hardwareUpdateLock,
                        UpdateHardwareForDialog,
                        () => _isShutdownInitiated));
                }
            }
        }

        public async void StorageDetails_Click(object sender, EventArgs e)
        {
            int storageCount = Math.Max(_storageHardwares?.Count ?? 0, _wmiStorageDisplayNames.Count);
            string storageName = _storageHardwares?.FirstOrDefault()?.Name ?? _wmiStorageDisplayNames.FirstOrDefault();
            string dialogTitle = HardwareDialogTextHelper.GetCategoryDialogTitle(storageName, "Storage", storageCount);

            await HardwareDialogCoordinator.ShowHardwareDialogFromClickAsync(
                this,
                "StorageDetails_Click",
                dialogTitle,
                "Storage",
                BuildInitialHardwareDialogText("Storage", storageDetails.Text),
                async () => (await GetStorageInfoTask().ConfigureAwait(false)).Details,
                _hardwareUpdateLock,
                UpdateHardwareForDialog,
                RegisterHardwareDialog,
                UnregisterHardwareDialog,
                () => _isShutdownInitiated,
                IsLightModeEnabled,
                liveTextFactory: BuildAllStorageSensorsTextAsync,
                refreshDetails: () => RefreshHardwareReportAsync("Storage",
                    () => LoadStorageInfoAsync(_componentSensorDiscoveryTask, reportErrors: true),
                    task => _storageInfoTask = task, ApplyStorageInventory));
        }

        public async void MotherboardDetails_Click(object sender, EventArgs e)
        {
            string dialogTitle = HardwareDialogTextHelper.GetCategoryDialogTitle(
                motherboardDetails.Text,
                "Motherboards / BIOS",
                _wmiMotherboardCount);

            IHardware motherboardHardware = GetLiveMotherboardHardware(updateSensors: false);
            HardwareDetailsDialog dialog = await HardwareDialogCoordinator.ShowHardwareDialogFromClickAsync(
                this,
                "MotherboardDetails_Click",
                dialogTitle,
                "Motherboard",
                BuildInitialHardwareDialogText("Motherboard", motherboardDetails.Text),
                async () => (await GetMotherboardInfoTask().ConfigureAwait(false)).Details,
                _hardwareUpdateLock,
                UpdateHardwareForDialog,
                RegisterHardwareDialog,
                UnregisterHardwareDialog,
                () => _isShutdownInitiated,
                IsLightModeEnabled,
                motherboardHardware,
                refreshDetails: () => RefreshHardwareReportAsync("Motherboard",
                    () => StartHardwareInfoTask("motherboard/BIOS", () => HardwareInfoQueryHelper.GetMotherboardInfo(QueryHardwareInventory), reportErrors: true),
                    task => _motherboardInfoTask = task, ApplyMotherboardInventory));

            if (dialog != null && motherboardHardware == null)
            {
                Task componentTask;
                StartBackgroundHardwareDiscovery();
                lock (_backgroundDiscoveryLock) { componentTask = _componentSensorDiscoveryTask; }
                await componentTask;

                if (dialog.IsDisposed || _isShutdownInitiated || _resourcesDisposed)
                    return;

                motherboardHardware = await Task.Run(() => GetLiveMotherboardHardware(updateSensors: true));

                if (motherboardHardware != null && !dialog.IsDisposed)
                {
                    dialog.SetLiveTextFactory(HardwareDialogCoordinator.BuildLiveTextFactory(
                        null,
                        motherboardHardware,
                        _hardwareUpdateLock,
                        UpdateHardwareForDialog,
                        () => _isShutdownInitiated));
                }
            }
        }

        private static string BuildInitialHardwareDialogText(string category, string availableText)
        {
            var text = new System.Text.StringBuilder();
            text.Append(HardwareReportFormatHelper.Section(category));

            if (!string.IsNullOrWhiteSpace(availableText) &&
                availableText.IndexOf("Loading hardware information", StringComparison.OrdinalIgnoreCase) < 0)
            {
                text.Append(HardwareReportFormatHelper.Label("Available", availableText));
                text.AppendLine();
            }

            text.AppendLine("  Loading detailed hardware information...");
            return text.ToString();
        }

        private void ApplyLabelHover(params Label[] labels)
        {
            foreach (Label label in labels)
            {
                label.MouseEnter += (s, e) =>
                {
                    label.ForeColor = ThemePalette.Create(IsLightModeEnabled).HardwareHoverText;
                    label.Cursor = Cursors.Hand;
                };

                label.MouseLeave += (s, e) =>
                {
                    label.ForeColor = ThemePalette.Create(IsLightModeEnabled).Text;
                    label.Cursor = Cursors.Default;
                };
            }
        }

        private IHardware GetLiveMotherboardHardware(bool updateSensors)
        {
            lock (_hardwareUpdateLock)
            {
                if (_computer == null || _isShutdownInitiated || _resourcesDisposed)
                    return null;

                foreach (IHardware hardware in _computer.Hardware.Where(hardware =>
                    hardware.HardwareType == HardwareType.Motherboard ||
                    hardware.HardwareType == HardwareType.SuperIO ||
                    hardware.HardwareType == HardwareType.EmbeddedController))
                {
                    if (updateSensors)
                    {
                        try
                        {
                            UpdateHardwareRecursive(hardware);
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine("Motherboard sensor update failed: " + ex);
                            continue;
                        }
                    }

                    if (HasAvailableSensorsRecursive(hardware))
                        return hardware;
                }
            }

            return null;
        }

        private bool HasAvailableSensors(IHardware hardware)
        {
            lock (_hardwareUpdateLock)
            {
                if (_computer == null || _isShutdownInitiated || _resourcesDisposed)
                    return false;

                return HasAvailableSensorsRecursive(hardware);
            }
        }

        private static bool HasAvailableSensorsRecursive(IHardware hardware)
        {
            return hardware != null &&
                   (hardware.Sensors.Any(sensor => sensor != null && sensor.Value.HasValue) ||
                    hardware.SubHardware.Any(HasAvailableSensorsRecursive));
        }

        private Task<IHardware> EnsureMemoryHardwareAvailableAsync()
        {
            StartBackgroundHardwareDiscovery();
            lock (_backgroundDiscoveryLock) { return _memoryHardwareTask; }
        }


        // =========================
        // Live Sensors

        private async Task<string> BuildAllStorageSensorsTextAsync()
        {
            StartBackgroundHardwareDiscovery();

            Task componentDiscoveryTask;
            lock (_backgroundDiscoveryLock)
            {
                componentDiscoveryTask = _componentSensorDiscoveryTask;
            }

            if (componentDiscoveryTask != null)
                await componentDiscoveryTask.ConfigureAwait(false);

            return await Task.Run(() =>
            {
                List<StorageLiveFallbackDevice> fallbackDevices;

                try
                {
                    fallbackDevices = StorageLiveSensorFallbackHelper.GetSnapshot();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("WMI live storage fallback failed: " + ex);
                    fallbackDevices = new List<StorageLiveFallbackDevice>();
                }

                lock (_hardwareUpdateLock)
                {
                    if (_isShutdownInitiated || _resourcesDisposed)
                        return string.Empty;

                    _storageHardwares = GetStorageHardwares(_computer);

                    return HardwareLiveSensorsTextHelper.BuildAllStorageSensorsText(
                        _storageHardwares,
                        UpdateHardwareForDialog,
                        fallbackDevices);
                }
            }).ConfigureAwait(false);
        }

        private static List<IHardware> GetStorageHardwares(Computer computer)
        {
            return computer == null
                ? new List<IHardware>()
                : computer.Hardware
                    .Where(hardware => hardware.HardwareType == HardwareType.Storage)
                    .ToList();
        }

        #endregion

        #region [ Utility Helpers ]


        public void ResetTrayCache()
        {
            _lastCpuTempText = null;
            _lastGpuTempText = null;
            _lastSharedTrayLayoutCpuText = null;
            _lastSharedTrayLayoutGpuText = null;
        }

        private void CreateShortcutOnDesktop(string targetPath)
        {
            object shell = null;
            object shortcut = null;

            try
            {
                if (string.IsNullOrWhiteSpace(targetPath) || !File.Exists(targetPath))
                    return;

                string deskPath = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                string shortcutPath = Path.Combine(deskPath, $"{AppName}.lnk");

                Type shellType = Type.GetTypeFromProgID("WScript.Shell");

                if (shellType == null)
                    return;

                shell = Activator.CreateInstance(shellType);
                shortcut = ((dynamic)shell).CreateShortcut(shortcutPath);

                ((dynamic)shortcut).TargetPath = targetPath;
                ((dynamic)shortcut).WorkingDirectory = Path.GetDirectoryName(targetPath);
                ((dynamic)shortcut).Description = "Launch TrayTemps";
                ((dynamic)shortcut).Save();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Could not create shortcut: " + ex.Message);
            }
            finally
            {
                try
                {
                    if (shortcut != null && Marshal.IsComObject(shortcut))
                        Marshal.FinalReleaseComObject(shortcut);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("Could not release shortcut COM object: " + ex.Message);
                }

                try
                {
                    if (shell != null && Marshal.IsComObject(shell))
                        Marshal.FinalReleaseComObject(shell);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("Could not release WScript.Shell COM object: " + ex.Message);
                }
            }
        }

        private bool RunProcessAndWait(string fileName, string arguments, out string error, int timeoutMs = System.Threading.Timeout.Infinite)
        {
            error = "";

            try
            {
                var psi = new ProcessStartInfo(fileName, arguments)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                using (var process = new Process())
                {
                    process.StartInfo = psi;
                    process.Start();

                    Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
                    Task<string> errorTask = process.StandardError.ReadToEndAsync();

                    bool exited = timeoutMs == System.Threading.Timeout.Infinite
                        ? process.WaitForExit(int.MaxValue)
                        : process.WaitForExit(timeoutMs);

                    if (!exited)
                    {
                        try
                        {
                            process.Kill();
                            process.WaitForExit();
                        }
                        catch
                        {
                        }

                        error = $"Process timed out after {timeoutMs} ms.";
                        return false;
                    }

                    Task.WaitAll(outputTask, errorTask);

                    string output = outputTask.Result;
                    string stdError = errorTask.Result;

                    if (process.ExitCode != 0)
                    {
                        error = string.IsNullOrWhiteSpace(stdError) ? output : stdError;
                        return false;
                    }

                    return true;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static bool IsRunningAsAdministrator()
        {
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    WindowsPrincipal principal = new WindowsPrincipal(identity);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }

        private bool PromptForElevatedSensorRestart(string reason)
        {
            if (minimizeOnStart.Checked)
                return IsStartMinimizedWithAdminRights && RestartElevatedAndClose();

            DialogResult result = MessageBox.Show(
                this,
                "TrayTemps could not initialize full hardware sensors without administrator rights.\n\n" +
                "Restart as administrator to enable low-level temperature sensors?\n\n" +
                "Reason: " + reason,
                "Sensor Access",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);

            if (result != DialogResult.Yes)
                return false;

            if (!RestartElevatedAndClose())
            {
                MessageBox.Show(
                    this,
                    "Windows did not allow the elevated restart.",
                    "Elevation Cancelled",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);

                return false;
            }

            return true;
        }

        private void PromptForElevationIfCriticalSensorsAreMissing(
            bool storageFallbackDiscoveryCompleted = false,
            bool storageFallbackAvailable = true)
        {
            if (_sensorElevationPromptShown || IsRunningAsAdministrator() || _isShutdownInitiated || _resourcesDisposed)
                return;

            CpuMonitoringStatus cpuStatus = GetCpuMonitoringStatus();
            bool missingCpuTemperature = cpuStatus.ElevationMayImproveSensorAccess;
            bool missingStorage = storageFallbackDiscoveryCompleted && !storageFallbackAvailable;

            if (!missingCpuTemperature && !missingStorage)
                return;

            _sensorElevationPromptShown = true;

            var reasons = new List<string>();
            if (missingCpuTemperature)
                reasons.Add("CPU temperature sensor is unavailable");
            if (missingStorage)
                reasons.Add("storage sensors are unavailable");

            PromptForElevatedSensorRestart(string.Join("; ", reasons));
        }

        private bool TryRestartElevated(bool preserveStartupVisibility = false)
        {
            return Program.RequestElevatedRestart(
                preserveStartupVisibility && _startHiddenFromCommandLine,
                preserveStartupVisibility && _forceVisibleOnStartup);
        }

        private bool RestartElevatedAndClose(bool preserveStartupVisibility = true)
        {
            if (_fpsLimiterService != null)
            {
                if (!_fpsLimiterRestartPending)
                    _ = RestartElevatedWithFpsLimiterAsync(preserveStartupVisibility);
                return true;
            }

            if (!TryRestartElevated(preserveStartupVisibility))
                return false;

            ExecuteShutdownSequence();
            Close();
            return true;
        }

        private void PopulateHardwareSelector(ComboBox selector, List<IHardware> hardwareList, int savedIndex, Label nameLabel, string hardwareType)
        {
            selector.Items.Clear();
            if (hardwareList != null && hardwareList.Any())
            {
                for (int i = 0; i < hardwareList.Count; i++)
                    selector.Items.Add(i);

                if (savedIndex >= 0 && savedIndex < hardwareList.Count)
                {
                    selector.SelectedIndex = savedIndex;
                }
                else
                {
                    selector.SelectedIndex = 0;
                }

                selector.Enabled = hardwareList.Count > 1;
            }
            else
            {
                nameLabel.Text = $"No {hardwareType} found";
                selector.Enabled = false;
            }
        }

        #endregion

        #region [ Install / Autostart / Elevation ]

        private void ExecuteShutdownSequence()
        {
            if (_isShutdownInitiated)
                return;

            _isShutdownInitiated = true;
            _resourcesDisposed = true;
            if (_sessionEventsSubscribed)
            {
                SystemEvents.SessionSwitch -= SystemEvents_SessionSwitch;
                _sessionEventsSubscribed = false;
            }
            _historyDialog?.Close();
            _history.Clear();
            ShutdownFpsLimiter();
            _osdPreviewConfiguration = null;
            _backgroundExpansionReady.TrySetResult(false);

            UnregisterOsdHotkey();
            StopTemperatureTimerForShutdown();
            CloseHardwareDialogsForShutdown();
            CloseHardwareMonitorForShutdown();

            DisposeTrayIconsForShutdown();
            DisposeUiResourcesForShutdown();
            DisposeTimerForShutdown();
        }

        private void StopTemperatureTimerForShutdown()
        {
            try
            {
                _tempTimer.Stop();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("ExecuteShutdownSequence: failed to stop timer: " + ex);
            }

            try
            {
                _fpsTimer.Stop();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("ExecuteShutdownSequence: failed to stop FPS timer: " + ex);
            }
        }

        private void CloseHardwareDialogsForShutdown()
        {
            CloseOsdOverlay();
            HardwareDialogStateHelper.CloseOpenHardwareDialogs(
                _openHardwareDialogs,
                bounds => _savedHardwareDialogBounds = bounds);
        }

        private void CloseHardwareMonitorForShutdown()
        {
            try
            {
                Computer computerToClose;

                lock (_hardwareUpdateLock)
                {
                    computerToClose = _computer;
                    _computer = null;
                    _selectedCpuHardware = null;
                    _selectedGpuHardware = null;
                    _cpuTempSensor = null;
                    _gpuTempSensor = null;
                    _cpuHardwares = new List<IHardware>();
                    _gpuHardwares = new List<IHardware>();
                    _storageHardwares = new List<IHardware>();
                    _hardwareSampleTimes.Clear();
                }

                if (computerToClose == null)
                    return;

                // Every active LHM update uses _hardwareUpdateLock. Once the lock above
                // has cleared the shared reference, queued updates observe shutdown and
                // no current update can still be using this Computer instance.
                CloseComputerSafely(computerToClose);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("ExecuteShutdownSequence: error while clearing hardware refs: " + ex);
            }
        }

        private static void CloseComputerSafely(Computer computer)
        {
            try
            {
                computer?.Close();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("ExecuteShutdownSequence: _computer.Close failed: " + ex);
            }
        }

        private void DisposeTrayIconsForShutdown()
        {
            DisposeTrayIcon(cpuTrayIcon);
            cpuTrayIcon = null;
            DisposeTrayIcon(gpuTrayIcon);
            gpuTrayIcon = null;
            DisposeTrayIcon(NotifyIcon);
            NotifyIcon = null;
        }

        private void DisposeUiResourcesForShutdown()
        {
            try
            {
                _trayFont?.Dispose();
                _cpuBrush?.Dispose();
                _gpuBrush?.Dispose();

                _trayFont = null;
                _cpuBrush = null;
                _gpuBrush = null;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("ExecuteShutdownSequence: error disposing brushes: " + ex);
            }
        }

        private void DisposeTimerForShutdown()
        {
            try
            {
                _tempTimer.Dispose();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("ExecuteShutdownSequence: failed disposing timer: " + ex);
            }

            try
            {
                _fpsTimer.Tick -= FpsTimer_Tick;
                _fpsTimer.Dispose();
                _osdGameTimer.Tick -= OsdGameTimer_Tick;
                _osdGameTimer.Dispose();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("ExecuteShutdownSequence: failed disposing FPS timer: " + ex);
            }
        }

        private static void DisposeTrayIcon(NotifyIcon trayIcon)
        {
            if (trayIcon == null)
                return;

            Icon icon = trayIcon.Icon;
            try
            {
                trayIcon.Visible = false;
                trayIcon.Icon = null;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("DisposeTrayIcon failed: " + ex);
            }
            finally
            {
                try { trayIcon.Dispose(); }
                catch (Exception ex) { Debug.WriteLine("Releasing NotifyIcon failed: " + ex); }
                icon?.Dispose();
            }
        }

        private async void AutostartInstall_CheckedChanged(object sender, EventArgs e)
        {
            if (!_settingsLoaded || _isInternalCheckChange) return;

            var control = (CheckBox)sender;
            control.Enabled = false;

            try
            {
                if (control.Checked)
                    await HandleAutostartEnable();
                else
                    await HandleAutostartDisable();
            }
            catch (Exception ex)
            {
                if (_isShutdownInitiated || IsDisposed || Disposing)
                    return;

                MessageBox.Show(this, ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                RevertCheckbox(control, !control.Checked);
            }
            finally
            {
                if (control.IsHandleCreated)
                    control.Enabled = true;

                if (!IsDisposed)
                    UpdateAutostartCheckboxStateAndText();
            }
        }

        private async Task HandleAutostartEnable()
        {
            var result = MessageBox.Show(
                this,
                "Add app to run silently at Windows startup?",
                "Startup",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);

            if (result != DialogResult.Yes)
            {
                RevertCheckbox(autostartInstall, false);
                return;
            }

            if (!IsRunningAsAdministrator())
            {
                HandleAutostartAdminRequired(
                    "Windows startup installation needs administrator rights.\n\nTrayTemps will restart elevated; then enable Autostart again.",
                    false);
                return;
            }

            bool installed = await InstallAndRestartAsync();

            if (!installed)
                RevertCheckbox(autostartInstall, false);
        }

        private async Task HandleAutostartDisable()
        {
            if (IsInstalledAppPresent() && !IsStartupEntryPresent())
            {
                var installedOnlyResult = MessageBox.Show(
                    this,
                    "The startup entry is already removed.\n\nYes = Re-add startup entry\nNo = Remove app\nCancel = Keep installed",
                    "Confirm Remove",
                    MessageBoxButtons.YesNoCancel,
                    MessageBoxIcon.Warning);

                switch (installedOnlyResult)
                {
                    case DialogResult.Yes:
                        if (!IsRunningAsAdministrator())
                        {
                            HandleAutostartAdminRequired(
                                "Adding the startup task needs administrator rights.\n\nTrayTemps will restart elevated; then choose Re-add startup entry again.",
                                true);
                            break;
                        }

                        await AddStartupTaskAsync();
                        SaveSettings();
                        MessageBox.Show(
                            this,
                            "Startup entry added.",
                            "Startup",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Information);
                        break;

                    case DialogResult.No:
                        await HandleAutostartDisableYes();
                        break;

                    case DialogResult.Cancel:
                        HandleAutostartDisableCancel();
                        break;
                }

                return;
            }

            var result = MessageBox.Show(
                this,
                "Choose what to remove:\n\n" +
                "Yes = Remove all (TrayTemps, startup task, and settings/user data)\n" +
                "No = Remove startup task only\n" +
                "Cancel = Make no changes",
                "Confirm Remove",
                MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Warning);

            switch (result)
            {
                case DialogResult.Yes:
                    await HandleAutostartDisableYes();
                    break;

                case DialogResult.No:
                    await HandleAutostartDisableNo();
                    break;

                case DialogResult.Cancel:
                    HandleAutostartDisableCancel();
                    break;
            }
        }

        private async Task HandleAutostartDisableYes()
        {
            if (!IsRunningAsAdministrator())
            {
                HandleAutostartAdminRequired(
                    "Full uninstall needs administrator rights.\n\nTrayTemps will restart elevated; then disable Autostart again.",
                    true);
                return;
            }

            SaveSettings();
            if (!await PrepareFpsLimiterForRestartAsync())
                return;

            try { UninstallAndExit(); }
            finally
            {
                if (!_isShutdownInitiated && !_fpsLimiterClosePending && !IsDisposed)
                    ResumeFpsLimiterAfterCancelledRestart();
            }
        }

        private async Task HandleAutostartDisableNo()
        {
            if (!IsStartupEntryPresent())
            {
                SaveSettings();
                MessageBox.Show(
                    this,
                    "The startup task is already removed. TrayTemps and its settings were not changed.",
                    "Info",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            if (!IsRunningAsAdministrator())
            {
                HandleAutostartAdminRequired(
                    "Removing the startup task needs administrator rights.\n\nTrayTemps will restart elevated; then disable Autostart again.",
                    true);
                return;
            }

            string error = await RemoveStartupTaskAsync();
            if (!string.IsNullOrWhiteSpace(error))
                throw new Exception("Could not remove startup task:\n" + error);

            SaveSettings();

            MessageBox.Show(
                this,
                "Startup entry removed.",
                "Info",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }

        private void HandleAutostartDisableCancel()
        {
            RevertCheckbox(autostartInstall, true);
        }

        private void HandleAutostartAdminRequired(string message, bool revertValue)
        {
            MessageBox.Show(
                this,
                message,
                "Administrator Required",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);

            RevertCheckbox(autostartInstall, revertValue);

            RestartElevatedAndClose(preserveStartupVisibility: false);
        }

        private void RevertCheckbox(CheckBox chk, bool state)
        {
            _isInternalCheckChange = true;
            chk.Checked = state;
            _isInternalCheckChange = false;
        }

        private string GetInstalledExePath()
        {
            if (string.IsNullOrWhiteSpace(InstallPath))
                return string.Empty;

            return Path.Combine(InstallPath, $"{AppName}.exe");
        }

        private bool IsInstalledAppPresent()
        {
            string installedExePath = GetInstalledExePath();
            return !string.IsNullOrWhiteSpace(installedExePath) && File.Exists(installedExePath);
        }

        private bool IsRunningFromInstalledPath()
        {
            string installedExePath = GetInstalledExePath();

            if (string.IsNullOrWhiteSpace(installedExePath))
                return false;

            try
            {
                string currentExePath = Path.GetFullPath(Application.ExecutablePath.Trim());
                string installedFullPath = Path.GetFullPath(installedExePath.Trim());
                return string.Equals(currentExePath, installedFullPath, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return string.Equals(Application.ExecutablePath, installedExePath, StringComparison.OrdinalIgnoreCase);
            }
        }

        private bool IsStartupEntryPresent()
        {
            bool result = RunProcessAndWait(
                "schtasks.exe",
                $"/Query /TN \"{AppName}\"",
                out string error,
                StartupTaskQueryTimeoutMs);

            if (!result && !string.IsNullOrWhiteSpace(error))
                Debug.WriteLine("IsStartupEntryPresent failed: " + error);

            return result;
        }

        private void UpdateAutostartCheckboxStateAndText()
        {
            bool isInstalled = IsInstalledAppPresent();
            bool hasStartupEntry = isInstalled && IsStartupEntryPresent();

            RevertCheckbox(autostartInstall, isInstalled);

            if (!isInstalled)
            {
                autostartInstall.Text = "Install and start with Windows";
            }
            else if (hasStartupEntry)
            {
                autostartInstall.Text = "Installed — startup task enabled";
            }
            else
            {
                autostartInstall.Text = "Installed — startup task disabled";
            }
        }

        private async Task<bool> InstallAndRestartAsync()
        {
            using (var fbd = new FolderBrowserDialog())
            {
                fbd.Description = "Select installation folder for TrayTemps\n(Example: Program Files)";
                fbd.ShowNewFolderButton = true;

                string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

                if (Directory.Exists(programFiles))
                    fbd.SelectedPath = programFiles;

                if (fbd.ShowDialog(this) != DialogResult.OK || string.IsNullOrWhiteSpace(fbd.SelectedPath))
                    return false;

                InstallPath = Path.Combine(fbd.SelectedPath, AppName);

                try
                {
                    Directory.CreateDirectory(InstallPath);

                    InstallationFileHelper.CheckWriteAccess(InstallPath);
                }
                catch
                {
                    MessageBox.Show(
                        this,
                        "Cannot write to selected folder. Choose another folder or run as administrator.",
                        "Access Denied",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);

                    return false;
                }
            }

            string currentExePath = Application.ExecutablePath;
            string destExe = Path.Combine(InstallPath, $"{AppName}.exe");

            try
            {
                await Task.Run(() =>
                {
                    Directory.CreateDirectory(InstallPath);

                    File.Copy(currentExePath, destExe, true);

                    if (!CreateStartupTask(destExe, out string error))
                        throw new Exception("Could not create startup task:\n" + error);

                    CreateShortcutOnDesktop(destExe);
                });
            }
            catch (Exception ex)
            {
                if (IsHandleCreated && !IsDisposed)
                {
                    MessageBox.Show(
                        this,
                        ex.Message,
                        "Installation Error",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                }

                return false;
            }

            if (!IsHandleCreated || IsDisposed)
                return true;

            SaveSettings();

            MessageBox.Show(
                this,
                "TrayTemps has been installed successfully.\nIt will now restart from the installed location.",
                "Installation Complete",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);

            if (!await PrepareFpsLimiterForRestartAsync())
                return false;

            if (RestartFromInstalledPath(destExe, out string restartError))
            {
                ExecuteShutdownSequence();
                Close();
            }
            else
            {
                ResumeFpsLimiterAfterCancelledRestart();
                MessageBox.Show(
                    this,
                    "TrayTemps was installed, but the installed copy could not be started.\n\n" + restartError,
                    "Installation Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }

            return true;
        }

        private bool RestartFromInstalledPath(string installedExePath, out string error)
        {
            error = string.Empty;

            try
            {
                if (string.IsNullOrWhiteSpace(installedExePath) || !File.Exists(installedExePath))
                {
                    error = "Installed executable was not found.";
                    return false;
                }

                var startInfo = new ProcessStartInfo(installedExePath)
                {
                    UseShellExecute = true,
                    WorkingDirectory = Path.GetDirectoryName(installedExePath),
                    Arguments = "-elevated-restart"
                };

                using (Process process = Process.Start(startInfo))
                    return process != null;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private void UninstallAndExit()
        {
            MessageBox.Show(
                this,
                "TrayTemps will now uninstall and exit.\n\nIf TrayTemps is running from the installed location, it will be removed after exit.",
                "Uninstall",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);

            if (!TryGetOwnedInstallDirectory(out string installDirectory))
            {
                MessageBox.Show(
                    this,
                    "The TrayTemps installation folder could not be verified.",
                    "Uninstall Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);

                return;
            }

            bool shouldCloseCurrentApp = IsRunningFromInstalledPath();

            string shortcutPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                $"{AppName}.lnk");
            string settingsFolder = Path.GetDirectoryName(SettingsFilePath);

            try { InstallationFileHelper.ValidateSettingsDirectory(settingsFolder); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                MessageBox.Show(this, error.Message, "Uninstall Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            // The limiter is stopped before uninstall reaches this method. Remove
            // all engine versions in both uninstall paths, without touching other app data.
            try
            {
                FpsLimiterPayloads.DeleteCache(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    this,
                    "The FPS limiter cache could not be removed. Close games using the limiter and retry uninstall.\n\n" + ex.Message,
                    "Uninstall Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return;
            }

            if (!TryRemoveStartupTask(out string taskError))
            {
                MessageBox.Show(
                    this,
                    "The TrayTemps startup task could not be removed.\n\n" + taskError,
                    "Uninstall Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return;
            }

            if (!shouldCloseCurrentApp)
            {
                if (TryDirectUninstallInstalledCopy(installDirectory, shortcutPath, settingsFolder, out string error))
                {
                    _settingsLoaded = false;
                    InstallPath = string.Empty;
                    ExecuteShutdownSequence();
                    Close();
                }
                else
                {
                    MessageBox.Show(
                        this,
                        error,
                        "Uninstall Error",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                }

                return;
            }

            string scriptPath = Path.Combine(Path.GetTempPath(), $"DeleteTrayTemps_{Guid.NewGuid():N}.ps1");
            try
            {
                string script = InstallationFileHelper.BuildDeferredUninstallScript(installDirectory, settingsFolder, shortcutPath, showErrors: true);
                File.WriteAllText(scriptPath, script, new System.Text.UTF8Encoding(true));
                using (Process process = Process.Start(new ProcessStartInfo
                {
                    FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe"),
                    Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + scriptPath + "\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                }))
                {
                    if (process == null) throw new IOException("Uninstall could not start.");
                }
            }
            catch (Exception error)
            {
                try { File.Delete(scriptPath); }
                catch (IOException cleanupError) { Debug.WriteLine(cleanupError); }
                catch (UnauthorizedAccessException cleanupError) { Debug.WriteLine(cleanupError); }
                MessageBox.Show(this, error.Message, "Uninstall Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            _settingsLoaded = false;
            ExecuteShutdownSequence();
            Close();
        }

        private bool TryGetOwnedInstallDirectory(out string installDirectory) =>
            InstallationFileHelper.TryGetInstallDirectory(InstallPath, out installDirectory);

        private bool TryDirectUninstallInstalledCopy(
            string installDirectory,
            string shortcutPath,
            string settingsFolder,
            out string error)
        {
            error = string.Empty;

            try
            {
                InstallationFileHelper.ValidateSettingsDirectory(settingsFolder);
                InstallationFileHelper.RemoveInstalledFiles(installDirectory);

                if (File.Exists(shortcutPath))
                    File.Delete(shortcutPath);

                InstallationFileHelper.RemoveSettingsFiles(settingsFolder);

                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private bool TryRemoveStartupTask(out string error)
        {
            error = string.Empty;

            if (!IsStartupEntryPresent())
                return true;

            return RunProcessAndWait(
                "schtasks.exe",
                $"/Delete /TN \"{AppName}\" /F",
                out error);
        }

        private Task AddStartupTaskAsync()
        {
            string installedExePath = GetInstalledExePath();

            return Task.Run(() =>
            {
                if (string.IsNullOrWhiteSpace(installedExePath) || !File.Exists(installedExePath))
                    throw new FileNotFoundException("Installed executable was not found.", installedExePath);

                if (!CreateStartupTask(installedExePath, out string error))
                    throw new Exception("Could not create startup task:\n" + error);
            });
        }

        private bool CreateStartupTask(string executablePath, out string error)
        {
            string createTaskArgs =
                $"/Create /F /RL HIGHEST /SC ONLOGON /TN \"{AppName}\" /TR \"\\\"{executablePath}\\\" -silent\"";

            if (!RunProcessAndWait("schtasks.exe", createTaskArgs, out error))
                return false;

            string powerShellArgs =
                $"-NoProfile -Command \"Set-ScheduledTask -TaskName '{AppName}' -Settings (New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries)\"";

            RunProcessAndWait("powershell.exe", powerShellArgs, out string _);
            return true;
        }

        private Task<string> RemoveStartupTaskAsync()
        {
            return Task.Run(() =>
            {
                if (RunProcessAndWait("schtasks.exe", $"/Delete /TN \"{AppName}\" /F", out string error))
                    return null;

                return string.IsNullOrWhiteSpace(error)
                    ? "schtasks.exe did not complete successfully."
                    : error;
            });
        }

        #endregion
    }
}
