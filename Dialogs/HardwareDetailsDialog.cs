using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using TrayTemps;

public partial class HardwareDetailsDialog : Form
{
    private Func<Task<string>> _liveTextFactory;
    private Func<Task<string>> _detailsTextFactory;
    private readonly Func<bool> _shouldStopLiveUpdates;
    private bool _hasSensors;
    private bool _showingSensors;
    private bool _liveUpdateBusy;
    private bool _detailsUpdateBusy;
    private bool _initialDetailsPending;
    private bool _detailsRefreshSucceeded;
    private TaskCompletionSource<bool> _liveUpdateFinished;
    private string _lastLiveText;

    private Color _menuBg = Color.FromArgb(30, 30, 30);
    private Color _selected = Color.FromArgb(50, 50, 50);
    private Color _menuText = Color.WhiteSmoke;
    private Color _disabledText = Color.FromArgb(100, 100, 100);
    private const int CsDropShadow = 0x00020000;

    // API for Drag & Drop
    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();
    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref Point lParam);
    private const int WM_NCLBUTTONDOWN = 0xA1;
    private const int HTCAPTION = 0x2;

    // API for Anti-Flicker
    private const int WM_SETREDRAW = 0x000B;
    private const int EM_GETSCROLLPOS = 0x04DD;
    private const int EM_SETSCROLLPOS = 0x04DE;

    public HardwareDetailsDialog()
    {
        InitializeComponent();
        if (TrayTemps.EmbeddedFonts.IsDesignTime(this))
            return;

        TrayTemps.EmbeddedFonts.ApplyTo(this);
        ConfigureReportBoxBehavior();
        _closeBtn.Click += closeTopBtn_Click;
        ApplyTheme(false);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams createParams = base.CreateParams;
            if (!TrayTemps.EmbeddedFonts.IsDesignTime(this))
                createParams.ClassStyle |= CsDropShadow;
            return createParams;
        }
    }

    private void ConfigureReportBoxBehavior()
    {
        _detailsBox.ScrollBars = RichTextBoxScrollBars.Both;
        _liveBox.ScrollBars = RichTextBoxScrollBars.Both;
    }

    public HardwareDetailsDialog(
        string componentName,
        string categoryName,
        string detailsText,
        Func<Task<string>> liveTextFactory = null,
        Func<bool> shouldStopLiveUpdates = null,
        bool lightTheme = false) : this()
    {
        _liveTextFactory = liveTextFactory;
        _shouldStopLiveUpdates = shouldStopLiveUpdates;
        _hasSensors = liveTextFactory != null;
        ApplyTheme(lightTheme);

        Text = componentName;
        titleLabel.Text = componentName;
        menuTitle.Text = categoryName.ToUpper();
        iconLabel.Text = GetDetailsIcon(categoryName + " " + componentName);

        _detailsBox.Text = string.IsNullOrWhiteSpace(detailsText)
            ? "No information available."
            : detailsText;

        _liveBox.Text = _hasSensors ? "Loading sensors..." : "Live sensors not available.";

        _sensorsMenuBtn.Enabled = _hasSensors;
        _sensorsMenuBtn.ForeColor = _hasSensors ? _menuText : _disabledText;

        AttachDragEvents();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!TrayTemps.EmbeddedFonts.IsDesignTime(this))
        {
            TrayTemps.WindowCornerHelper.ApplyRoundedCorners(Handle);
            resizeGrip?.UpdateDpiSize();
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (!TrayTemps.EmbeddedFonts.IsDesignTime(this))
            resizeGrip?.UpdateDpiSize();
        UpdateLiveTimer();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        UpdateLiveTimer();
    }

    private void HardwareDetailsDialog_Shown(object sender, EventArgs e)
    {
        ClearSelection(_detailsBox);
        ClearSelection(_liveBox);
        ShowPage(false);

        UpdateLiveTimer();
    }

    private async Task RunInitialLiveSensorUpdateAsync()
    {
        try
        {
            await UpdateLiveSensorsAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine("HardwareDetailsDialog initial live sensor update failed: " + ex);
        }
    }

    private void HardwareDetailsDialog_FormClosed(object sender, FormClosedEventArgs e)
    {
        try
        {
            _liveTimer.Stop();
            _liveTimer.Dispose();
        }
        catch (Exception ex)
        {
            Debug.WriteLine("HardwareDetailsDialog_FormClosed: " + ex);
        }
    }

    private void HardwareDetailsDialog_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
            Close();
    }

    private async void _liveTimer_Tick(object sender, EventArgs e)
    {
        try
        {
            // Stop timer to prevent race conditions if reading takes > 1s
            _liveTimer.Stop();
            await UpdateLiveSensorsAsync();

            UpdateLiveTimer(immediate: false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine("HardwareDetailsDialog._liveTimer_Tick: " + ex);
        }
    }

    private void _sensorsMenuBtn_Click(object sender, EventArgs e) => ShowPage(true);
    private void _detailsMenuBtn_Click(object sender, EventArgs e) => ShowPage(false);
    private void closeTopBtn_Click(object sender, EventArgs e) => Close();
    private void minimizeBtn_Click(object sender, EventArgs e) => WindowState = FormWindowState.Minimized;

    private async void copyAllBtn_Click(object sender, EventArgs e)
    {
        if (_hasSensors && !_showingSensors)
            await UpdateLiveSensorsAsync(force: true);

        if (IsDisposed || !IsHandleCreated)
            return;

        var sb = new System.Text.StringBuilder();

        if (!string.IsNullOrWhiteSpace(_detailsBox.Text))
            sb.Append(_detailsBox.Text);

        if (_hasSensors && !string.IsNullOrWhiteSpace(_liveBox.Text))
        {
            if (sb.Length > 0)
                sb.AppendLine().AppendLine();
            sb.Append(_liveBox.Text);
        }

        CopyToClipboard(FilterDeviceIdentifiers(sb.ToString()));
    }

    private void _copyBtn_Click(object sender, EventArgs e)
    {
        CopyToClipboard(FilterDeviceIdentifiers(_showingSensors ? _liveBox.Text : _detailsBox.Text));
    }

    private void ShowPage(bool sensors)
    {
        if (sensors && !_hasSensors) return;

        _showingSensors = sensors;

        cardDetails.Visible = !sensors;
        cardSensors.Visible = sensors;

        _detailsMenuBtn.BackColor = sensors ? _menuBg : _selected;
        _sensorsMenuBtn.BackColor = sensors ? _selected : _menuBg;
        _detailsMenuBtn.ForeColor = _menuText;
        _sensorsMenuBtn.ForeColor = _hasSensors ? _menuText : _disabledText;

        _subtitleLabel.Text = sensors ? "Real-time sensor monitoring" : "Static hardware specifications";
        _copyBtn.Text = sensors ? "Copy Sensors" : "Copy Details";
        contentHeaderLabel.Text = sensors ? "Hardware Sensors" : "System Information";

        ClearSelection(sensors ? _liveBox : _detailsBox);
        _closeBtn.Focus();
        UpdateLiveTimer();
    }

    private void ApplyTheme(bool light)
    {
        ThemePalette theme = ThemePalette.Create(light);

        _menuBg = theme.NavBack;
        _selected = theme.NavSelected;
        _menuText = theme.TitleText;
        _disabledText = theme.DisabledText;

        if (resizeGrip != null && !resizeGrip.IsDisposed)
        {
            resizeGrip.LightTheme = light;
            resizeGrip.BackColor = theme.BarBack;
        }

        BackColor = theme.WindowBack;
        outerBorder.BackColor = theme.Border;
        mainPanel.BackColor = theme.PageBack;
        contentArea.BackColor = theme.PageBack;
        leftMenu.BackColor = _menuBg;
        titleBar.BackColor = theme.BarBack;
        bottomBar.BackColor = theme.BarBack;
        headerPanel.BackColor = theme.PageBack;
        accentLine.BackColor = theme.Accent;

        cardDetails.BackColor = theme.SurfaceBack;
        cardSensors.BackColor = theme.SecondarySurface;
        _detailsBox.BackColor = theme.SurfaceBack;
        _detailsBox.ForeColor = theme.BodyText;
        _liveBox.BackColor = theme.SecondarySurface;
        _liveBox.ForeColor = light ? theme.Accent : Color.FromArgb(120, 210, 255);
        includeDeviceIdsCheckBox.BackColor = theme.BarBack;
        includeDeviceIdsCheckBox.ForeColor = theme.MutedText;
        _detailsStatusLabel.ForeColor = theme.MutedText;

        titleLabel.ForeColor = theme.TitleText;
        _subtitleLabel.ForeColor = theme.MutedText;
        contentHeaderLabel.ForeColor = theme.MutedText;
        menuTitle.ForeColor = theme.MutedText;
        iconLabel.ForeColor = theme.TitleText;

        ApplyDialogButtonTheme(_closeBtn, theme.ButtonBack, theme.TitleText, theme.Border, theme.ButtonHover, theme.ButtonDown);
        ApplyDialogButtonTheme(copyAllBtn, theme.ButtonBack, theme.TitleText, theme.Border, theme.ButtonHover, theme.ButtonDown);
        ApplyDialogButtonTheme(_copyBtn, theme.ButtonBack, theme.TitleText, theme.Border, theme.ButtonHover, theme.ButtonDown);
        ApplyDialogButtonTheme(_refreshDetailsBtn, theme.ButtonBack, theme.TitleText, theme.Border, theme.ButtonHover, theme.ButtonDown);
        ApplyMenuButtonTheme(_detailsMenuBtn, theme.TitleText, theme.ButtonHover, theme.ButtonDown);
        ApplyMenuButtonTheme(_sensorsMenuBtn, theme.TitleText, theme.ButtonHover, theme.ButtonDown);
        ApplyMenuButtonTheme(minimizeBtn, theme.TitleText, theme.ButtonHover, theme.ButtonDown);
        ApplyMenuButtonTheme(closeTopBtn, theme.TitleText, Color.FromArgb(220, 38, 38), Color.DarkRed);

        ShowPage(_showingSensors);
    }

    private bool CanPollLiveSensors => _hasSensors && _showingSensors && Visible &&
        WindowState != FormWindowState.Minimized &&
        (_shouldStopLiveUpdates == null || !_shouldStopLiveUpdates());

    private void UpdateLiveTimer(bool immediate = true)
    {
        if (_liveTimer == null || IsDisposed || !IsHandleCreated)
            return;

        if (CanPollLiveSensors)
        {
            if (!_liveTimer.Enabled)
            {
                if (immediate)
                    _ = RunInitialLiveSensorUpdateAsync();
                _liveTimer.Start();
            }
        }
        else
        {
            _liveTimer.Stop();
        }
    }

    private async void _refreshDetailsBtn_Click(object sender, EventArgs e)
    {
        await RefreshDetailsAsync();
    }

    internal async Task RefreshDetailsAsync()
    {
        await RefreshDetailsAsync(_detailsTextFactory);
    }

    internal async Task RefreshDetailsAsync(Func<Task<string>> detailsTextFactory)
    {
        if (_detailsUpdateBusy || detailsTextFactory == null || IsDisposed || !Visible ||
            WindowState == FormWindowState.Minimized)
            return;

        _detailsUpdateBusy = true;
        _refreshDetailsBtn.Enabled = false;
        _detailsStatusLabel.Text = "Refreshing…";
        try
        {
            string refreshed = await detailsTextFactory();
            if (IsDisposed || !_detailsBox.IsHandleCreated)
                return;
            if (refreshed == null)
            {
                _initialDetailsPending = false;
                _detailsStatusLabel.Text = "Refresh unavailable; showing previous report.";
                return;
            }
            _detailsBox.Text = string.IsNullOrWhiteSpace(refreshed) ? "No information available." : refreshed;
            ClearSelection(_detailsBox);
            _detailsRefreshSucceeded = true;
            _initialDetailsPending = false;
            _detailsStatusLabel.Text = "Updated";
        }
        catch (Exception ex)
        {
            Debug.WriteLine("HardwareDetailsDialog details refresh failed: " + ex);
            if (!IsDisposed)
            {
                _initialDetailsPending = false;
                _detailsStatusLabel.Text = "Refresh failed; showing previous report.";
            }
        }
        finally
        {
            _detailsUpdateBusy = false;
            if (!IsDisposed)
                _refreshDetailsBtn.Enabled = _detailsTextFactory != null && !_initialDetailsPending;
        }
    }

    private static void ApplyDialogButtonTheme(Button button, Color back, Color text, Color border, Color hover, Color down)
    {
        button.BackColor = back;
        button.ForeColor = text;
        button.FlatAppearance.BorderColor = border;
        button.FlatAppearance.MouseOverBackColor = hover;
        button.FlatAppearance.MouseDownBackColor = down;
    }

    private static void ApplyMenuButtonTheme(Button button, Color text, Color hover, Color down)
    {
        button.ForeColor = text;
        button.FlatAppearance.MouseOverBackColor = hover;
        button.FlatAppearance.MouseDownBackColor = down;
    }

    public void SetLightTheme(bool light)
    {
        ApplyTheme(light);
    }

    public void SetDetailsText(string detailsText)
    {
        if (IsDisposed)
            return;

        if (InvokeRequired)
        {
            try
            {
                BeginInvoke((Action<string>)SetDetailsText, detailsText);
            }
            catch (InvalidOperationException)
            {
                // The dialog closed after the initial disposal check.
            }
            return;
        }

        if (_detailsRefreshSucceeded)
            return;

        _detailsBox.Text = string.IsNullOrWhiteSpace(detailsText)
            ? "No information available."
            : detailsText;
        ClearSelection(_detailsBox);
        _initialDetailsPending = false;
        _detailsRefreshSucceeded = false;
        _refreshDetailsBtn.Enabled = _detailsTextFactory != null && !_detailsUpdateBusy;
        _detailsStatusLabel.Text = string.Empty;
    }

    public void SetDetailsTextFactory(Func<Task<string>> detailsTextFactory)
    {
        if (IsDisposed)
            return;
        if (InvokeRequired)
        {
            try { BeginInvoke((Action<Func<Task<string>>>)SetDetailsTextFactory, detailsTextFactory); }
            catch (InvalidOperationException) { }
            return;
        }
        _detailsTextFactory = detailsTextFactory;
        _initialDetailsPending = detailsTextFactory != null;
        _detailsRefreshSucceeded = false;
        _refreshDetailsBtn.Visible = detailsTextFactory != null;
        _refreshDetailsBtn.Enabled = detailsTextFactory != null && !_initialDetailsPending;
        _detailsStatusLabel.Text = _initialDetailsPending ? "Loading details…" : string.Empty;
    }

    public void SetLiveTextFactory(Func<Task<string>> liveTextFactory)
    {
        if (liveTextFactory == null || IsDisposed)
            return;

        if (InvokeRequired)
        {
            try
            {
                BeginInvoke((Action<Func<Task<string>>>)SetLiveTextFactory, liveTextFactory);
            }
            catch (InvalidOperationException)
            {
                // The dialog closed after the initial disposal check.
            }
            return;
        }

        _liveTextFactory = liveTextFactory;
        _hasSensors = true;
        _lastLiveText = null;
        _liveBox.Text = "Loading sensors...";
        _sensorsMenuBtn.Enabled = true;
        _sensorsMenuBtn.ForeColor = _menuText;

        UpdateLiveTimer();
    }

    private async Task UpdateLiveSensorsAsync(bool force = false)
    {
        // Guard against re-entrancy, missing sensors, or disposed dialog.
        if (_liveUpdateBusy)
        {
            if (force && _liveUpdateFinished != null)
            {
                await _liveUpdateFinished.Task;
                await UpdateLiveSensorsAsync(force: true);
            }
            return;
        }

        if (!_hasSensors || IsDisposed || !Visible ||
            WindowState == FormWindowState.Minimized ||
            (!force && !_showingSensors) ||
            (_shouldStopLiveUpdates != null && _shouldStopLiveUpdates())) return;
        _liveUpdateBusy = true;
        var updateFinished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _liveUpdateFinished = updateFinished;

        bool redrawDisabled = false;
        try
        {
            // Retrieve the live sensor text.
            string text = await _liveTextFactory();

            // If the dialog has been disposed or the control handle is not created,
            // skip updating to avoid cross-thread or invalid handle issues.
            if (IsDisposed || !_liveBox.IsHandleCreated ||
                (_shouldStopLiveUpdates != null && _shouldStopLiveUpdates())) return;

            string displayText = string.IsNullOrWhiteSpace(text) ? "No sensors detected." : text;
            // RichTextBox normalizes CRLF to LF; compare the source text instead
            // of fetching and comparing a different native representation.
            if (_lastLiveText == displayText) return;

            // Anti-Flicker: Disable redraw before updating the text.
            SendMessage(_liveBox.Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
            redrawDisabled = true;

            int oldSelectionStart = _liveBox.SelectionStart;
            int oldSelectionLength = _liveBox.SelectionLength;
            Point oldScrollPosition = Point.Empty;
            SendMessage(_liveBox.Handle, EM_GETSCROLLPOS, IntPtr.Zero, ref oldScrollPosition);

            _liveBox.Text = displayText;
            _lastLiveText = displayText;

            _liveBox.SelectionStart = Math.Min(oldSelectionStart, _liveBox.TextLength);
            _liveBox.SelectionLength = Math.Min(oldSelectionLength, _liveBox.TextLength - _liveBox.SelectionStart);
            SendMessage(_liveBox.Handle, EM_SETSCROLLPOS, IntPtr.Zero, ref oldScrollPosition);
        }
        catch
        {
            _lastLiveText = null;
            // Preserve original error handling behavior.
            if (!IsDisposed && _liveBox.IsHandleCreated)
                _liveBox.Text = "Error reading sensors.";
        }
        finally
        {
            // Ensure redraw is always re-enabled if it was disabled.
            if (redrawDisabled && !IsDisposed && _liveBox.IsHandleCreated)
            {
                SendMessage(_liveBox.Handle, WM_SETREDRAW, new IntPtr(1), IntPtr.Zero);
                _liveBox.Invalidate();
            }

            _liveUpdateBusy = false;
            _liveUpdateFinished = null;
            updateFinished.TrySetResult(true);
        }
    }

    private string FilterDeviceIdentifiers(string text)
    {
        if (includeDeviceIdsCheckBox.Checked || string.IsNullOrEmpty(text))
            return text;

        var filtered = new System.Text.StringBuilder();
        using (var reader = new System.IO.StringReader(text))
        {
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                string key = line.TrimStart();
                int separator = key.IndexOf(':');
                if (separator >= 0)
                    key = key.Substring(0, separator).Trim();
                if (key.Equals("Serial", StringComparison.OrdinalIgnoreCase) ||
                    key.Equals("Processor ID", StringComparison.OrdinalIgnoreCase) ||
                    key.Equals("PNP ID", StringComparison.OrdinalIgnoreCase) ||
                    key.Equals("PNP Device ID", StringComparison.OrdinalIgnoreCase) ||
                    key.Equals("Identifier", StringComparison.OrdinalIgnoreCase) ||
                    key.Equals("Device ID", StringComparison.OrdinalIgnoreCase) ||
                    key.Equals("Instance", StringComparison.OrdinalIgnoreCase))
                    continue;
                filtered.AppendLine(line);
            }
        }
        return filtered.ToString().TrimEnd('\r', '\n');
    }

    private void AttachDragEvents()
    {
        Control[] dragControls = { leftMenu, iconLabel, menuTitle, titleBar, titleLabel, _subtitleLabel };
        foreach (var ctrl in dragControls)
        {
            ctrl.MouseDown += (s, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                ReleaseCapture();
                SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
            };
        }
    }

    private static void ClearSelection(RichTextBox box)
    {
        if (box == null) return;
        box.SelectionStart = 0;
        box.SelectionLength = 0;
    }

    private static void CopyToClipboard(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        try { Clipboard.SetText(text); } catch (Exception ex) { Debug.WriteLine("CopyToClipboard failed: " + ex); }
    }

    private static string GetDetailsIcon(string title)
    {
        string t = title.ToLowerInvariant();
        if (t.Contains("cpu")) return "🧠";
        if (t.Contains("gpu") || t.Contains("video")) return "🎮";
        if (t.Contains("ram") || t.Contains("memory")) return "💾";
        if (t.Contains("storage") || t.Contains("disk")) return "🗄️";
        if (t.Contains("motherboard") || t.Contains("board")) return "🔌";
        return "ℹ️";
    }

    protected override void WndProc(ref Message m)
    {
        const int WM_NCHITTEST = 0x84;
        const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13;
        const int HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;
        int resizeAreaSize = Math.Max(6, (int)Math.Round(8d * DeviceDpi / 96d));

        base.WndProc(ref m);

        if (TrayTemps.EmbeddedFonts.IsDesignTime(this) || m.Msg != WM_NCHITTEST) return;

        long lParam = m.LParam.ToInt64();
        int x = (short)(lParam & 0xFFFF);
        int y = (short)((lParam >> 16) & 0xFFFF);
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
