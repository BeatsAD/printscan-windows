using System.Diagnostics;
using PrintScan.Core;

namespace PrintScan.App;
internal sealed class UserOperationException(string message, Exception? inner = null) : IOException(message, inner);

internal sealed partial class MainForm : Form
{
    const string AppName = "打印与扫描";
    static readonly string[] PageNames = ["设备", "打印", "扫描", "手机扫描", "面板扫描", "任务记录", "设置"];
    static readonly string[] PageIcons = ["device", "print", "scan", "phone", "panel", "history", "settings"];
    readonly string directory, settingsPath;
    readonly bool preview;
    readonly Settings settings;
    readonly ScanCoordinator scans;
    readonly PanelService panel;
    readonly RemoteAgent remote;
    readonly Printing printing;
    readonly PrintBatch printBatch = new();
    readonly NavigationList navigation = new();
    readonly Label deviceSummary = new SidebarSummary { Text = "DCP-7180DN\n未检查" };
    readonly Panel pageHost = new() { Dock = DockStyle.Fill, Margin = new Padding(0) };
    readonly Label notice = Ui.Label("");
    readonly Label activeTask = Ui.Label("");
    readonly Panel workspace = new() { Margin = Padding.Empty };
    readonly Panel sidebar = new() { Margin = Padding.Empty };
    readonly Panel brand = new() { Margin = Padding.Empty };
    readonly PictureBox brandIcon = UiIcons.View("print", 22);
    readonly Label brandName = Ui.Label(AppName);
    readonly Dictionary<int, UtilityPage> pages = [];
    readonly NotifyIcon tray;
    readonly System.Windows.Forms.Timer ticker = new() { Interval = 1000 };
    readonly ToolTip hints = new() { AutoPopDelay = 12000, InitialDelay = 450, ShowAlways = true };
    List<ScanRecord> scanRecords = [];
    ScanRecord? activeRecord;
    PrinterStatus? printerStatus;
    string? connectionError;
    string? noticeLog;
    Action? updatePhoneCountdown;
    bool deviceChecked, exiting, quitting, firstClose = true;
    bool printingNow => printBatch.IsRunning;
    CancellationTokenSource? panelOpening;
    TaskCompletionSource? panelOperationDone;
    string? panelError;
    bool panelNeedsPermission, panelStopping;
    long recordsRevision;
    string selectedFile = "";
    int selectedCopies = 1, selectedSides;

    public MainForm(bool background, string? previewDirectory = null)
    {
        preview = previewDirectory != null; directory = previewDirectory ?? Program.DataDirectory; Directory.CreateDirectory(directory);
        settingsPath = Path.Combine(directory, "settings.json"); settings = File.Exists(settingsPath) ? Json.Read<Settings>(settingsPath) : new();
        if (preview) { settings.PrinterIp = "192.0.2.10"; settings.ScannerId = "preview"; settings.ScannerName = "Brother DCP-7180DN"; settings.ScannerBoundIp = settings.PrinterIp; settings.PrinterQueue = "示例 Windows 打印队列"; }
        Text = AppName; AutoScaleMode = AutoScaleMode.None; Font = Theme.Font();
        ClientSize = new Size(920, 588); MinimumSize = new Size(800, 520); StartPosition = FormStartPosition.CenterScreen; BackColor = Theme.Surface;
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        scans = new(Path.Combine(directory, "scan-job-ledger.json"),
            new WiaBackend(() => (settings.ScannerId, true), directory),
            (id, ex) => CrashHandling.Record(ex, "scan:" + id),
            desktopBackend: new WiaBackend(() => (settings.SelectedDesktopScannerId, settings.DesktopScannerId == null), directory));
        panel = new(scans, () => settings, ValidateBrotherScanner) { ReportFailure = (stage, ex) => CrashHandling.Record(ex, stage) };
        remote = new(scans, () => settings, ValidateBrotherScanner, Path.Combine(directory, "RemoteAccess")); printing = new(directory);
        var documents = new DocumentPreparation(directory); PreparePrintDocument = (path, token) => documents.PrepareAsync(path, token);
        scanRecords = scans.Records;
        sidebar.BackColor = Theme.Sidebar; navigation.Dock = DockStyle.None;
        navigation.BackColor = Theme.Sidebar; navigation.ForeColor = Theme.Text; navigation.ItemHeight = 40; navigation.AccessibleName = "页面导航"; navigation.Items.AddRange(PageNames);
        brandName.Font = Theme.Font(10, FontStyle.Bold); brandName.TextAlign = ContentAlignment.MiddleLeft;
        brand.Controls.Add(brandIcon); brand.Controls.Add(brandName);
        deviceSummary.BackColor = Theme.Sidebar; deviceSummary.TextAlign = ContentAlignment.TopLeft;
        sidebar.Controls.Add(navigation); sidebar.Controls.Add(brand); sidebar.Controls.Add(deviceSummary);
        navigation.DrawItem += DrawNavigation; navigation.SelectedIndexChanged += (_, _) => Navigate(navigation.SelectedIndex);
        notice.Padding = new Padding(24, 5, 12, 0); notice.ForeColor = Theme.Warning; notice.AutoEllipsis = true; notice.Cursor = Cursors.Hand;
        notice.Click += (_, _) =>
        {
            if (noticeLog == null) ShowDetails("操作详情", notice.Text);
            else
            {
                string log = noticeLog;
                var diagnose = new TaskDialogButton("查看诊断");
                if (ShowRecovery("操作详情", "操作未完成", notice.Text, diagnose) == diagnose) OpenDiagnostic(log);
            }
            SetNotice("");
        };
        activeTask.Padding = new Padding(24, 4, 12, 0); activeTask.BackColor = Theme.Selection; activeTask.AutoEllipsis = true; activeTask.Cursor = Cursors.Hand;
        activeTask.Click += (_, _) => navigation.SelectedIndex = activeRecord != null ? 2 : 1;
        pageHost.Dock = DockStyle.None; workspace.Controls.Add(notice); workspace.Controls.Add(pageHost); workspace.Controls.Add(activeTask); Controls.Add(workspace); Controls.Add(sidebar);
        sidebar.Paint += (_, e) => { using var pen = new Pen(Theme.Border); e.Graphics.DrawLine(pen, sidebar.Width - 1, 0, sidebar.Width - 1, sidebar.Height); };
        deviceSummary.Paint += (_, e) => { using var pen = new Pen(Theme.Border); e.Graphics.DrawLine(pen, 0, 0, deviceSummary.Width, 0); };
        Layout += (_, _) => LayoutShell();
        tray = new NotifyIcon { Icon = Icon, Text = AppName, Visible = !preview };
        var menu = new ContextMenuStrip(); menu.Items.Add("打开" + AppName, null, (_, _) => Restore()); menu.Items.Add("退出", null, async (_, _) => await Quit()); tray.ContextMenuStrip = menu; tray.DoubleClick += (_, _) => Restore();
        FormClosing += async (_, e) =>
        {
            if (exiting) return; e.Cancel = true;
            if (e.CloseReason == CloseReason.UserClosing) { Hide(); if (firstClose) { firstClose = false; tray.ShowBalloonTip(1800, AppName, "已在通知区域待命。右键图标可退出。", ToolTipIcon.Info); } }
            else await Quit();
        };
        scans.Changed += OnScanChanged; panel.Changed += OnServiceChanged; remote.Changed += OnServiceChanged;
        printBatch.Changed += () => Post(() => { recordsRevision++; RefreshViews(); });
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPower; System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += OnNetwork;
        ticker.Tick += (_, _) =>
        {
            _ = RestorePhoneReception();
            if (navigation.SelectedIndex == 3) updatePhoneCountdown?.Invoke();
            else RefreshViews();
        };
        ticker.Start();
        DpiChanged += (_, _) => BeginInvoke(() => { ConstrainToWorkArea(); LayoutShell(); foreach (var p in pages.Values) { p.PerformLayout(); p.FitContent(); } Invalidate(true); });
        navigation.SelectedIndex = HasPrinterAddress ? 0 : 1;
        Shown += async (_, _) =>
        {
            FitWindow();
            if (preview) { await ExportPreview(previewDirectory!); return; }
            if (background) Hide();
            _ = RestorePhoneReception();
            await RefreshPrinter(false);
            if (settings.PanelEnabled) await StartPanel();
        };
    }
    void LayoutShell()
    {
        int navWidth = Math.Max(Theme.Px(this, 196), PageNames.Max(name => TextRenderer.MeasureText(name, Font).Width) + Theme.Px(this, 72));
        sidebar.SetBounds(0, 0, navWidth, ClientSize.Height); workspace.SetBounds(navWidth, 0, Math.Max(1, ClientSize.Width - navWidth), ClientSize.Height);
        bool compact = ClientSize.Height < Theme.Px(this, 460); int summaryHeight = compact ? 64 : 78;
        int pad = Theme.Px(this, 12); brand.SetBounds(0, 0, navWidth, Theme.Px(this, compact ? 56 : 68));
        brandIcon.SetBounds(Theme.Px(this, 24), Theme.Px(this, compact ? 16 : 24), Theme.Px(this, 22), Theme.Px(this, 22));
        brandName.SetBounds(Theme.Px(this, 58), Theme.Px(this, compact ? 11 : 19), Math.Max(1, navWidth - Theme.Px(this, 68)), Theme.Px(this, 32));
        int navTop = brand.Bottom + Theme.Px(this, 4), available = Math.Max(1, ClientSize.Height - navTop - Theme.Px(this, summaryHeight + 8));
        navigation.ItemHeight = Math.Min(Theme.Px(this, 40), Math.Max(Theme.Px(this, 28), available / PageNames.Length)); navigation.SetBounds(pad, navTop, navWidth - pad * 2, Math.Min(available, navigation.ItemHeight * PageNames.Length));
        deviceSummary.Padding = new Padding(0, Theme.Px(this, 14), 0, 0); deviceSummary.SetBounds(Theme.Px(this, 24), ClientSize.Height - Theme.Px(this, summaryHeight), navWidth - Theme.Px(this, 38), Theme.Px(this, compact ? 64 : 68));
        int noticeHeight = notice.Text.Length > 0 ? Theme.Px(this, 34) : 0, taskHeight = activeTask.Text.Length > 0 ? Theme.Px(this, 30) : 0;
        notice.Visible = noticeHeight > 0; activeTask.Visible = taskHeight > 0;
        notice.SetBounds(0, 0, workspace.Width, noticeHeight); pageHost.SetBounds(0, noticeHeight, workspace.Width, Math.Max(1, workspace.Height - noticeHeight - taskHeight)); activeTask.SetBounds(0, workspace.Height - taskHeight, workspace.Width, taskHeight);
    }
    void FitWindow()
    {
        var work = Screen.FromHandle(Handle).WorkingArea; int pad = Theme.Px(this, 12);
        int width = Math.Max(320, Math.Min(Theme.Px(this, 920), work.Width - pad * 2)); int height = Math.Max(300, Math.Min(Theme.Px(this, 620), work.Height - pad * 2));
        MinimumSize = new Size(Math.Min(Theme.Px(this, 800), width), Math.Min(Theme.Px(this, 520), height)); Size = new Size(width, height);
        Location = new Point(work.Left + (work.Width - Width) / 2, work.Top + (work.Height - Height) / 2);
    }
    void ConstrainToWorkArea()
    {
        if (WindowState != FormWindowState.Normal) return;
        var work = Screen.FromHandle(Handle).WorkingArea; int pad = Theme.Px(this, 12);
        int width = Math.Min(Width, Math.Max(320, work.Width - pad * 2)), height = Math.Min(Height, Math.Max(300, work.Height - pad * 2));
        MinimumSize = new Size(Math.Min(Theme.Px(this, 800), width), Math.Min(Theme.Px(this, 520), height));
        Bounds = new Rectangle(Math.Clamp(Left, work.Left, Math.Max(work.Left, work.Right - width)), Math.Clamp(Top, work.Top, Math.Max(work.Top, work.Bottom - height)), width, height);
    }
    void DrawNavigation(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return; bool selected = e.State.HasFlag(DrawItemState.Selected); var bounds = e.Bounds; bounds.Inflate(-3, -2);
        using var background = new SolidBrush(Theme.Sidebar); e.Graphics.FillRectangle(background, e.Bounds);
        using var brush = new SolidBrush(selected ? Theme.Selection : Theme.Sidebar); using var path = Theme.Rounded(bounds, Theme.Px(navigation, 5)); e.Graphics.FillPath(brush, path);
        var image = UiIcons.Get(PageIcons[e.Index], selected); int iconSize = Theme.Px(navigation, 17);
        if (image != null) e.Graphics.DrawImage(image, bounds.Left + Theme.Px(navigation, 11), bounds.Top + (bounds.Height - iconSize) / 2, iconSize, iconSize);
        var text = new Rectangle(bounds.Left + Theme.Px(navigation, 38), bounds.Top, bounds.Width - Theme.Px(navigation, 40), bounds.Height);
        TextRenderer.DrawText(e.Graphics, PageNames[e.Index], Font, text, selected && SystemInformation.HighContrast ? SystemColors.HighlightText : selected ? Theme.Accent : Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        if (e.State.HasFlag(DrawItemState.Focus) && navigation.Focused) ControlPaint.DrawFocusRectangle(e.Graphics, bounds);
    }
    void Navigate(int index)
    {
        if (index < 0) return;
        CrashHandling.SetContext("page:" + PageNames[index]);
        if (!pages.TryGetValue(index, out var page)) { page = CreatePage(index); pages.Add(index, page); pageHost.Controls.Add(page); }
        foreach (var pair in pages) pair.Value.Visible = pair.Key == index;
        page.BringToFront(); page.RefreshView();
        if (index == 3 && !preview) _ = remote.RefreshAccountAsync();
    }
    void Post(Action action)
    { if (IsDisposed || !IsHandleCreated) return; if (InvokeRequired) { try { BeginInvoke(action); } catch (InvalidOperationException) { } } else action(); }
    void OnScanChanged() => Post(() => { scanRecords = scans.Records; activeRecord = scans.ActiveRecord; recordsRevision++; RefreshViews(); if (!scans.Busy && !panel.Enabled) RefreshPanelReception(); });
    void OnServiceChanged() => Post(RefreshViews);
    void OnPower(object sender, Microsoft.Win32.PowerModeChangedEventArgs e) { if (e.Mode == Microsoft.Win32.PowerModes.Resume && !preview) Post(() => { RefreshReception(); _ = RefreshPrinter(false); }); }
    void OnNetwork(object? sender, EventArgs e) { if (!preview) Post(RefreshReception); }
    void RefreshReception()
    {
        RefreshPanelReception();
        _ = RestorePhoneReception(wake: true);
    }
    Task RestorePhoneReception(bool wake = false, bool manual = false) =>
        !preview && !quitting && !exiting && settings.PhoneEnabled && !settings.PhoneAccountPaused ? remote.RestoreAsync(wake, manual) : Task.CompletedTask;
    void RefreshPanelReception()
    {
        if (preview || quitting || exiting) return;
        if (panel.Enabled) panel.Refresh();
        else if (settings.PanelEnabled && !scans.Busy) _ = StartPanel();
    }
    void RefreshViews()
    {
        if (IsDisposed || exiting) return;
        deviceSummary.Text = "DCP-7180DN\n" + (!deviceChecked ? "未检查" : printerStatus == null ? "未连接" : "已连接");
        deviceSummary.ForeColor = printerStatus == null ? Theme.Muted : Theme.Text;
        var running = activeRecord;
        activeTask.Text = running != null ? $"扫描中 · 已收到 {running.Pages} 页  ·  查看任务" : printingNow && navigation.SelectedIndex != 1 ? printBatch.Message : "";
        LayoutShell();
        if (pages.TryGetValue(navigation.SelectedIndex, out var page)) page.RefreshView();
        if (!preview) Awake.Set(settings.KeepAwake && (remote.Running || panel.Enabled || scans.Busy));
    }
    void SetNotice(string message, string? log = null) { notice.Text = message; noticeLog = log; LayoutShell(); }
    void ShowOperationFailure(string operation, Exception ex)
    {
        var log = CrashHandling.Record(ex, "operation:" + operation);
        string detail = ex is UserOperationException or ScanFailureException or PrintFailureException or PrinterConnectionException ? ex.Message
            : "请点击此提示查看诊断。";
        SetNotice($"未能完成“{operation}”。{detail}", log);
    }
    static void ShowDetails(string title, string detail) => MessageBox.Show(detail, title, MessageBoxButtons.OK, MessageBoxIcon.Information);
    static void OpenDiagnostic(string? log = null)
    {
        if (log != null && File.Exists(log)) { Reveal(log); return; }
        Directory.CreateDirectory(CrashHandling.LogDirectory);
        Processes.Open(CrashHandling.LogDirectory);
    }
    UtilityButton ActionButton(string text, Func<Task> action, bool primary = false, bool quiet = false)
    {
        var button = Ui.Button(text, primary, quiet); button.Click += async (_, _) => await Run(action, button); return button;
    }
    async Task Run(Func<Task> action, Control? source = null)
    {
        if (preview) { SetNotice("离线界面预览，不执行设备操作。"); return; }
        if (source != null) source.Enabled = false;
        try { SetNotice(""); await action(); }
        catch (Exception ex) { ShowOperationFailure(string.IsNullOrWhiteSpace(source?.Text) ? "当前操作" : source.Text.TrimEnd('…'), ex); }
        finally { if (source is { IsDisposed: false }) source.Enabled = true; RefreshViews(); }
    }
    void Save() => Json.Save(settingsPath, settings);
    void EnsureCanConfigure()
    { if (scans.Busy || panelOpening != null || panelStopping || remote.IsStarting || printingNow) throw new UserOperationException("请先完成当前任务，再修改连接。"); }
    async Task RefreshPrinter(bool report = true)
    {
        if (!HasPrinterAddress)
        {
            printerStatus = null;
            connectionError = "请在设置中填写打印机的 IPv4 地址。";
            deviceChecked = true;
            RefreshViews();
            return;
        }
        try { printerStatus = await Ipp.StatusAsync(settings.PrinterIp); connectionError = null; }
        catch (Exception ex)
        {
            printerStatus = null;
            connectionError = ex is PrinterConnectionException ? ex.Message : "无法检测打印机。请核对设置中的打印机地址，再检测连接。";
            var log = CrashHandling.Record(ex, "printer-connection");
            if (report) SetNotice(connectionError, log);
        }
        deviceChecked = true; RefreshViews();
    }
    bool HasPrinterAddress => !string.IsNullOrWhiteSpace(settings.PrinterIp);
    bool DesktopScannerSelected => !string.IsNullOrWhiteSpace(settings.SelectedDesktopScannerId);
    bool HasPrintQueue => !string.IsNullOrWhiteSpace(settings.PrinterQueue);
    Task ValidateDesktopScanner()
    {
        if (!DesktopScannerSelected) throw new ScanFailureException(ScanFailureCode.ScannerBinding, "请先选择 Windows WIA 扫描仪。");
        WiaBackend.CheckOutputFolder(settings.OutputFolder);
        return Task.CompletedTask;
    }
    async Task ValidateBrotherScanner()
    {
        if (!settings.BrotherScannerBound) throw new ScanFailureException(ScanFailureCode.ScannerBinding, "请在 Brother 扫描连接中绑定 DCP-7180DN 扫描仪。");
        printerStatus = await Ipp.StatusAsync(settings.PrinterIp); deviceChecked = true;
        WiaBackend.CheckOutputFolder(settings.OutputFolder);
    }
    async Task ChooseOutputFolder()
    {
        EnsureCanConfigure(); using var dialog = new FolderBrowserDialog { Description = "扫描保存位置", UseDescriptionForTitle = true, SelectedPath = settings.OutputFolder };
        if (dialog.ShowDialog(this) == DialogResult.OK) { settings.OutputFolder = dialog.SelectedPath; Save(); } await Task.CompletedTask;
    }
    FormRow FolderRow() => new("保存到", Ui.Label(Path.GetFileName(Path.TrimEndingDirectorySeparator(settings.OutputFolder))), ActionButton("更改…", ChooseOutputFolder, quiet: true));
    void Restore() { Show(); WindowState = FormWindowState.Normal; Activate(); }
    async Task Quit()
    {
        if (quitting) return; if (scans.Busy || printingNow) { Restore(); SetNotice("请等待任务完成，或取消当前扫描后退出。"); return; }
        quitting = true;
        try
        {
            panelOpening?.Cancel(); remote.CancelStart(); remote.CancelAccountOperation();
            foreach (var cancellation in printPreparations.Values.ToArray()) cancellation.Cancel();
            if (panelOperationDone is { } pending) await pending.Task;
            await remote.StopAsync(); await panel.StopAsync(); ticker.Stop(); if (!preview) Awake.Set(false);
            scans.Changed -= OnScanChanged; panel.Changed -= OnServiceChanged; remote.Changed -= OnServiceChanged;
            Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPower; System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged -= OnNetwork;
            tray.Visible = false; tray.Dispose(); hints.Dispose(); exiting = true; Close();
        }
        finally { quitting = false; }
    }
}
