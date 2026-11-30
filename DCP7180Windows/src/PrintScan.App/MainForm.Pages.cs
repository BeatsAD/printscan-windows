using System.Diagnostics;
using PrintScan.Core;
using QRCoder;

namespace PrintScan.App;
internal sealed partial class MainForm
{
    UtilityPage CreatePage(int index) => index switch { 0 => DevicePage(), 1 => PrintPage(), 2 => ScanPage(), 3 => PhonePage(), 4 => PanelPage(), 5 => HistoryPage(), _ => SettingsPage() };
    void Help(UtilityPage page, string title, string text)
    { var button = ActionButton(title, () => { ShowDetails(title, text); return Task.CompletedTask; }, quiet: true); button.LeadingIcon = "help"; page.HeaderActions.Controls.Add(button); }
    static string FolderName(string path) => Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } name ? name : path;
    FormRow SaveFolderRow(UtilityPage page)
    {
        var label = Ui.Field(FolderName(settings.OutputFolder), "folder"); hints.SetToolTip(label, settings.OutputFolder);
        page.Updates.Add(() => { label.Text = FolderName(settings.OutputFolder); hints.SetToolTip(label, settings.OutputFolder); });
        return new FormRow("保存到", label, ActionButton("更改…", ChooseOutputFolder, quiet: true));
    }
    void AddScanOptions(UtilityPage page, GroupPanel group, Func<ScanParameters> get, Action<ScanParameters> set, bool format = true, Func<string>? paper = null, Action? sourceChanged = null)
    {
        var initial = get(); var source = Ui.Combo(["平板玻璃", "自动进稿器"], initial.Source == "feeder" ? 1 : 0);
        var color = Ui.Combo(["彩色", "灰度"], initial.Color == "gray" ? 1 : 0); var dpi = Ui.Combo(["150 dpi", "300 dpi", "600 dpi"], Array.IndexOf(new[] { 150, 300, 600 }, initial.Resolution));
        var type = Ui.Combo(["PDF", "JPEG"], initial.Format == "jpeg" ? 1 : 0);
        group.AddRow(new FormRow("来源", source)); group.AddRow(new FormRow("颜色", color)); group.AddRow(new FormRow("分辨率", dpi));
        if (format) group.AddRow(new FormRow("格式", type));
        if (paper != null)
        {
            var paperSize = Ui.Field(paper());
            group.AddRow(new FormRow("纸张", paperSize));
            page.Updates.Add(() => paperSize.Text = paper());
        }
        void SaveOptions(object? sender, EventArgs e)
        {
            try
            {
                var previous = get();
                var value = new ScanParameters(source.SelectedIndex == 1 ? "feeder" : "flatbed", color.SelectedIndex == 1 ? "gray" : "color", new[] { 150, 300, 600 }[dpi.SelectedIndex], format ? type.SelectedIndex == 1 ? "jpeg" : "pdf" : previous.Format);
                value.Validate(); set(value);
                if (value.Source != previous.Source) sourceChanged?.Invoke();
                Save(); page.RefreshView();
            }
            catch (Exception ex) { ShowOperationFailure("保存扫描设置", ex); }
        }
        foreach (var control in new[] { source, color, dpi, type }) control.SelectedIndexChanged += SaveOptions;
        page.Updates.Add(() => { foreach (var c in new[] { source, color, dpi, type }) c.Enabled = !scans.Busy; });
    }
    UtilityPage DevicePage()
    {
        var page = new UtilityPage("设备"); var refresh = ActionButton("检测连接", () => RefreshPrinter(false), quiet: true); refresh.LeadingIcon = "refresh"; page.HeaderActions.Controls.Add(refresh);
        var identity = new IdentityCard(); page.Add(identity);
        var connection = page.Section("连接"); var address = Ui.Label(settings.PrinterIp); var queue = Ui.Label(""); var scanner = Ui.Label("");
        connection.AddRow(new FormRow("地址", address)); connection.AddRow(new FormRow("打印队列", queue)); connection.AddRow(new FormRow("扫描仪", scanner));
        var state = page.Section("状态"); var toner = new TonerGauge(); var jobs = Ui.Label(""); state.AddRow(new FormRow("墨粉余量", toner)); state.AddRow(new FormRow("排队任务", jobs));
        page.FooterLeading(ActionButton("设备管理", () => { Processes.Open("http://" + Settings.ValidateIp(settings.PrinterIp)); return Task.CompletedTask; }, quiet: true));
        page.Footer(ActionButton("扫描文稿", () => { navigation.SelectedIndex = 2; return Task.CompletedTask; }), ActionButton("打印文件…", () => { navigation.SelectedIndex = 1; return ChoosePrintFile(); }, true));
        page.Updates.Add(() =>
        {
            address.Text = HasPrinterAddress ? settings.PrinterIp : "尚未配置"; queue.Text = HasPrintQueue ? settings.PrinterQueue : "未选择"; scanner.Text = DesktopScannerSelected ? settings.SelectedDesktopScannerName : "未选择";
            identity.Set(!deviceChecked ? "正在检查…" : printerStatus?.State ?? connectionError ?? "未连接", warning: deviceChecked && printerStatus == null, active: !deviceChecked);
            hints.SetToolTip(identity, connectionError); toner.Amount = printerStatus?.Toner; jobs.Text = printerStatus == null ? "—" : printerStatus.QueuedJobs + " 个";
        }); return page;
    }
    UtilityPage ScanPage()
    {
        var page = new UtilityPage("扫描"); Help(page, "帮助", "放好原稿后开始扫描。平板单页，自动进稿器连续收页；PDF 合并本次页面，JPEG 逐页保存。取消或异常时尽可能保留已收页面。");
        var status = new StatusLine { AccessibleName = "扫描状态" };
        var scannerCard = new GroupPanel();
        var scannerName = Ui.Field("");
        var chooseScanner = ActionButton("选择扫描仪…", () => ChooseScanner(requireDcp7180Dn: false), quiet: true);
        scannerCard.AddRow(new FormRow("扫描仪", scannerName, chooseScanner));
        scannerCard.AddRow(status); page.Add(scannerCard);
        var changeFolder = ActionButton("更改保存位置…", ChooseOutputFolder, quiet: true);
        var diagnose = ActionButton("查看诊断", () => { OpenDiagnostic(); return Task.CompletedTask; }, quiet: true);
        status.Actions.Controls.AddRange([changeFolder, diagnose]);
        AddScanOptions(page, page.Section("扫描设置"), () => settings.Scan, v => settings.Scan = v, format: false, paper: () => settings.DesktopScan.PaperSize == "A4" ? "A4" : "驱动默认范围",
            sourceChanged: () =>
            {
                var last = scanRecords.LastOrDefault(r => r.Origin == "local"); settings.ScanDismissedResultId = last?.Id ?? "";
                if (last != null && notice.Text == last.Message) SetNotice("");
            });
        var save = page.Section("保存"); var type = Ui.Combo(["PDF", "JPEG"], settings.Scan.Format == "jpeg" ? 1 : 0);
        type.SelectedIndexChanged += (_, _) => { settings.Scan = settings.Scan with { Format = type.SelectedIndex == 1 ? "jpeg" : "pdf" }; try { Save(); } catch (Exception ex) { ShowOperationFailure("保存扫描格式", ex); } };
        save.AddRow(new FormRow("格式", type)); save.AddRow(SaveFolderRow(page));
        var resultGroup = page.Section("最近结果");
        ScanRecord? result = null;
        var open = ActionButton("打开位置", () => { Reveal(result!.Files.First(File.Exists)); return Task.CompletedTask; }, quiet: true);
        UtilityButton show = null!;
        show = ActionButton("预览", () => { PreviewScanFiles(result!.Files, show); return Task.CompletedTask; }, quiet: true);
        var resultCard = new FileCard("document", show, open); var resultName = resultCard.NameLabel; resultGroup.AddRow(resultCard);
        var start = ActionButton("开始扫描", async () =>
        {
            if (scans.Busy) return;
            await scans.StartAsync("local-" + Guid.NewGuid().ToString("N"), "local", settings.DesktopScan, settings.OutputFolder, ValidateDesktopScanner);
        }, true);
        var cancel = Ui.Button("取消扫描"); cancel.Click += (_, _) => { scans.Cancel(); SetNotice("正在取消，已收到的页面会继续保存。"); };
        page.Footer(cancel, start);
        page.Updates.Add(() =>
        {
            result = scanRecords.LastOrDefault(r => r.Files.Count > 0); resultName.Text = result == null ? "暂无扫描结果" : Path.GetFileName(result.Files[0]); resultCard.MetadataLabel.Text = result == null ? "扫描完成后显示文件" : $"{result.Pages} 页" + (result.Files.Count > 1 ? $" · {result.Files.Count} 个文件" : "") + $" · {Path.GetExtension(result.Files[0]).TrimStart('.').ToUpperInvariant()}";
            resultName.AccessibleDescription = result?.Message; bool hasFile = result?.Files.Any(File.Exists) == true; open.Enabled = hasFile; show.Enabled = hasFile || result?.Files.Count > 1; show.Text = result?.Files.Count > 1 ? "查看文件…" : "预览";
            resultCard.PerformLayout();
            open.Text = result?.FailureCode == ScanFailureCode.OutputSaveFailed ? "打开保留文件的位置" : "打开位置";
            var last = scanRecords.LastOrDefault(r => r.Origin == "local");
            bool relevant = last != null && last.Id != settings.ScanDismissedResultId && last.Parameters.Source == settings.Scan.Source;
            bool canConfigure = !scans.Busy && panelOpening == null && !panelStopping && !remote.IsStarting && !printingNow;
            scannerName.Text = DesktopScannerSelected ? settings.SelectedDesktopScannerName : "未选择";
            hints.SetToolTip(scannerName, settings.SelectedDesktopScannerId);
            chooseScanner.Enabled = canConfigure;
            changeFolder.Visible = activeRecord == null && relevant && last!.FailureCode is ScanFailureCode.OutputUnavailable or ScanFailureCode.OutputSaveFailed;
            changeFolder.Text = last?.FailureCode == ScanFailureCode.OutputSaveFailed ? "更改后续保存位置…" : "更改保存位置…";
            changeFolder.Enabled = canConfigure;
            diagnose.Visible = activeRecord == null && relevant && last!.Status is "failed" or "partial" or "interrupted" && !changeFolder.Visible && last.FailureCode != ScanFailureCode.ScannerBinding;
            start.Visible = !scans.Busy; cancel.Visible = scans.Busy; start.Enabled = DesktopScannerSelected && panelOpening == null; type.Enabled = !scans.Busy;
            if (activeRecord != null) status.Set(activeRecord.Message, active: true);
            else if (!DesktopScannerSelected) status.Set("请选择 Windows WIA 扫描仪", warning: true);
            else if (relevant) status.Set(last!.Message, warning: last.Status is "failed" or "partial" or "interrupted");
            else status.Set("已选择" + WiaSourceSelection.Name(settings.Scan.Source) + " · 扫描仪已选择");
            hints.SetToolTip(status, relevant ? last!.Message : null);
        }); return page;
    }
    static void Reveal(string path)
    { var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = true }; start.ArgumentList.Add("/select," + Path.GetFullPath(path)); Process.Start(start); }
    static void PreviewScanFiles(IReadOnlyList<string> files, Control anchor)
    {
        if (files.Count == 1) { Processes.Open(files[0]); return; }
        var menu = anchor.Tag as ContextMenuStrip;
        if (menu == null)
        {
            menu = new ContextMenuStrip { ShowImageMargin = false }; anchor.Tag = menu;
            anchor.Disposed += (_, _) => menu.Dispose();
        }
        menu.Items.Clear();
        for (int i = 0; i < files.Count; i++)
        {
            string path = files[i]; bool exists = File.Exists(path);
            var item = new ToolStripMenuItem($"{i + 1}. {Path.GetFileName(path)}" + (exists ? "" : "（文件不存在）")) { Enabled = exists, Tag = path };
            item.Click += (_, _) => Processes.Open(path); menu.Items.Add(item);
        }
        menu.Show(anchor, new Point(0, anchor.Height));
    }

    UtilityPage PanelPage()
    {
        var page = new UtilityPage("面板扫描"); Help(page, "如何使用", "在打印机选择“扫描到文件 → 电脑名称”，然后开始。文件保存到本机所选文件夹。关闭接收不取消已经开始的扫描。");
        var reception = page.Section("接收"); var toggle = new ToggleSwitch("允许面板扫描"); var name = Ui.Input(settings.PanelName); name.MaxLength = 15;
        reception.AddRow(new FormRow("允许面板扫描", toggle)); reception.AddRow(new FormRow("电脑名称", name));
        var state = new StatusLine(); reception.AddRow(state);
        var registrationError = Ui.Label("");
        registrationError.ForeColor = Theme.Warning;
        reception.AddRow(registrationError);
        var cancel = Ui.Button("取消", quiet: true); cancel.Click += (_, _) => { panelOpening?.Cancel(); RefreshViews(); };
        var retry = ActionButton("重试", () =>
        {
            if (!panel.Enabled) return StartPanel();
            panel.Refresh(); return Task.CompletedTask;
        }, true);
        var permission = ActionButton("配置并开启…", ConfigurePanelPermission, quiet: true);
        var details = ActionButton("查看详情", () => { ShowDetails("面板接收详情", PanelDetails()); return Task.CompletedTask; }, quiet: true);
        state.Actions.Controls.AddRange([cancel, retry, permission, details]);
        toggle.Click += async (_, _) => { if (panel.Enabled || settings.PanelEnabled) await Run(StopPanel, toggle); else await Run(() => StartPanel(name.Text), toggle); };
        name.Validated += (_, _) =>
        {
            if (panel.Enabled || panelOpening != null || name.Text == settings.PanelName) return;
            try { PanelProtocol.Registration(name.Text.Trim(), "192.0.2.1"); settings.PanelName = name.Text.Trim(); Save(); panelError = null; }
            catch (Exception ex) { panelError = ex.Message; }
            RefreshViews();
        };
        AddScanOptions(page, page.Section("扫描设置"), () => settings.PanelScan, v => settings.PanelScan = v);
        page.Section("保存").AddRow(SaveFolderRow(page));
        var connectionDetails = new GroupPanel { Visible = false }; var detailText = Ui.Label(""); detailText.AutoEllipsis = false; Ui.LogicalHeight(detailText, 176); connectionDetails.AddRow(detailText);
        page.Disclosure("连接详情", (_, _) => { connectionDetails.Visible = !connectionDetails.Visible; detailText.Text = PanelDetails(); page.FitContent(); }); page.Add(connectionDetails);
        page.Updates.Add(() =>
        {
            var display = PanelDisplay(); toggle.Checked = previewPanelState != null ? display is "starting" or "on" : panel.Enabled || panelOpening != null || settings.PanelEnabled; toggle.Pending = display is "starting" or "stopping"; toggle.Enabled = panelOpening == null && !panelStopping;
            name.ReadOnly = panel.Enabled || display is "starting" or "on";
            cancel.Visible = display == "starting"; retry.Visible = display == "error" && !panelNeedsPermission; permission.Visible = panelNeedsPermission; details.Visible = display == "error";
            bool autoRetry = panel.Enabled && !panel.Registered && !panelNeedsPermission && panelError == null && !panelStopping;
            retry.Text = autoRetry ? "立即重试" : "重试";
            string text = display switch { "starting" => panelOpening?.IsCancellationRequested == true ? "正在取消开启…" : autoRetry && panelOpening == null ? "接收已开启，正在重新连接…" : "正在添加到打印机…", "stopping" => "正在关闭接收…", "on" => "已登记，等待扫描", "error" => panelNeedsPermission ? "首次开启需要配置网络权限" : autoRetry ? "接收已开启，暂未连接，将自动重试" : "未能添加到打印机", _ => "未开启" };
            registrationError.Text = display == "error" && !panelNeedsPermission ? panelError ?? panel.LastError ?? "" : "";
            registrationError.Visible = registrationError.Text.Length > 0;
            if (activeRecord?.Origin == "panel") text = activeRecord.Message;
            state.Set(text, warning: display == "error", active: display is "starting" or "stopping", muted: display == "off"); hints.SetToolTip(state, panelError ?? panel.LastError); if (connectionDetails.Visible) detailText.Text = PanelDetails();
        }); return page;
    }
    string PanelDisplay() => previewPanelState ?? (panelOpening != null ? "starting" : panelStopping ? "stopping" : panelError != null || panelNeedsPermission || panel.Enabled && !panel.Registered && !panel.Registering ? "error" : panel.Registered ? "on" : panel.Enabled ? "starting" : "off");
    string PanelDetails() => $"电脑名称：{settings.PanelName}\n登记状态：{(panel.Registered ? "已收到确认" : "尚未确认")}\n接收地址：{panel.LocalAddress ?? "—"}:{PanelProtocol.Port}\n最近通知：{panel.LastNotification?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "暂无"}\n\n{panelError ?? panel.LastError ?? panel.Message}\n\n网络权限仅开放指定打印机的 UDP 54925、专用/域网络。";
    async Task StartPanel(string? name = null)
    {
        if (panelOpening != null || panelStopping) return;
        try
        {
            if (scans.Busy) throw new UserOperationException("请等待当前扫描完成。");
            PanelProtocol.Registration(name?.Trim() ?? settings.PanelName, "192.0.2.1");
            if (name != null) { settings.PanelName = name.Trim(); Save(); }
            if (!settings.BrotherScannerBound) throw new UserOperationException("请先在设置的 Brother 扫描连接中绑定 DCP-7180DN 扫描仪。");
            if (!FirewallRules.AllowsPanel(settings.PrinterIp)) { panelNeedsPermission = true; return; }
            panelNeedsPermission = false; panelError = null; var source = panelOpening = new(); var completion = panelOperationDone = new(TaskCreationOptions.RunContinuationsAsynchronously); RefreshViews();
            try
            {
                if (panel.Enabled) await panel.StopAsync();
                await panel.StartAsync(); source.Token.ThrowIfCancellationRequested();
                settings.PanelEnabled = true; Save();
                // Keep the receiver and preference on; its existing renewal loop retries offline failures.
                try { await panel.WaitForRegistrationAsync(source.Token); }
                catch (TimeoutException) { /* Registration may still be in flight. */ }
                source.Token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) { await panel.StopAsync(); settings.PanelEnabled = false; Save(); }
            catch { await panel.StopAsync(); settings.PanelEnabled = false; Save(); throw; }
            finally { panelOpening = null; source.Dispose(); completion.TrySetResult(); panelOperationDone = null; }
        }
        catch (Exception ex) { CrashHandling.Record(ex, "panel-start"); panelError = ex is IOException { InnerException: System.Net.Sockets.SocketException } or UserOperationException ? ex.Message : "未能开启面板接收。请核对电脑名称与扫描仪绑定，或查看诊断。"; }
        finally { RefreshViews(); }
    }
    async Task StopPanel()
    {
        if (panelStopping) return; panelStopping = true; RefreshViews();
        try { await panel.StopAsync(); settings.PanelEnabled = false; Save(); panelError = null; panelNeedsPermission = false; }
        finally { panelStopping = false; RefreshViews(); }
    }
    async Task ConfigurePanelPermission()
    {
        var ip = Settings.ValidateIp(settings.PrinterIp);
        using var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas", Arguments = "--firewall " + ip }) ?? throw new UserOperationException("无法打开网络权限配置。");
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new UserOperationException("网络权限未配置，请允许 Windows 管理员授权后重试。");
        settings.PanelFirewallIp = ip; settings.PanelFirewallProgram = Environment.ProcessPath!; Save();
        if (!FirewallRules.AllowsPanel(ip)) throw new UserOperationException("当前网络权限未生效。若为公用网络，请在 Windows 中确认网络类型，或联系管理员。");
        await StartPanel();
    }

    UtilityPage PhonePage()
    {
        var page = new UtilityPage("手机扫描"); Help(page, "帮助", "电脑联网并运行本程序时，手机可扫码配对。扫码后需要在电脑允许。保留本机连接身份和原网址时，重启后有效绑定继续使用。");
        var service = page.Section("网页"); var toggle = new ToggleSwitch("允许手机扫描"); service.AddRow(new FormRow("允许手机扫描", toggle));
        var accountStatus = Ui.Field("");
        var login = ActionButton("登录", SignInTailscale, quiet: true);
        var logout = ActionButton("退出登录…", SignOutTailscale, quiet: true);
        var cancelLogin = Ui.Button("取消登录", quiet: true);
        cancelLogin.Click += (_, _) => remote.CancelAccountOperation();
        var accountActions = Ui.Actions(login, logout, cancelLogin);
        var accountRow = new FormRow("Tailscale 账号", accountStatus, accountActions);
        service.AddRow(accountRow);
        (string Text, bool Login, bool Logout, bool Cancel) lastAccountActions = ("", false, false, false);
        var state = new StatusLine(); var cancel = ActionButton("取消", StopPhoneService, quiet: true);
        var connect = ActionButton("启用固定网址", () =>
        {
            if (remote.ConnectionUrl is { } url) OpenTailscaleLogin(url);
            return Task.CompletedTask;
        }, quiet: true);
        var restart = ActionButton("重新开启", StartPhoneService, quiet: true);
        var phoneDetails = Ui.Button("详情", quiet: true);
        phoneDetails.Click += (_, _) => ShowDetails("手机网页连接", remote.LastError ?? remote.Message);
        state.Actions.Controls.AddRange([connect, cancel, restart, phoneDetails]); service.AddRow(state);
        toggle.Click += async (_, _) => await Run(async () =>
        {
            if (settings.PhoneEnabled) await StopPhoneService();
            else
            {
                if (MessageBox.Show(this, "首次使用需在电脑登录 Tailscale 个人账号并启用固定网址。手机只需浏览器；文件在手机与本机之间加密传输，中转服务器不解密内容。有效绑定可跨重启保留。开启手机扫描？", "手机扫描", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
                await StartPhoneService();
            }
        }, toggle);
        var refreshCode = ActionButton("刷新二维码", remote.NewCodeAsync, quiet: true);
        var copyLink = ActionButton("复制链接", () => { if (remote.PublicUrl is { } link) Clipboard.SetText(link); return Task.CompletedTask; }, quiet: true);
        var pairing = page.Section("配对"); var pairContent = new PairingCard(refreshCode, copyLink);
        var qr = pairContent.Qr; var title = pairContent.Title; var expiry = pairContent.Expiry; var pairHint = pairContent.Hint; pairing.AddRow(pairContent);
        var requests = page.Section("待确认手机"); var phones = page.Section("已配对手机"); string? lastCode = null;
        var requestRows = new Dictionary<string, Control>();
        var phoneRows = new Dictionary<string, Control>();
        var revokeAll = new FormRow("访问管理", Ui.Label(""), ActionButton("撤销全部…", async () =>
        {
            if (MessageBox.Show(this, "撤销后，已配对手机需重新扫码。", "撤销手机访问", MessageBoxButtons.OKCancel) == DialogResult.OK)
                await remote.RevokeAsync();
        }, quiet: true));
        phones.AddRow(revokeAll);
        void UpdateCountdown()
        {
            if (previewPhoneReady) expiry.Text = previewPairingCode ? "02:00 后过期" : "配对完成，可刷新二维码添加手机";
            else if (!remote.LinkHealthy) expiry.Text = "";
            else if (remote.PairingExpires is { } until)
            {
                int remaining = (int)Math.Ceiling((until - DateTimeOffset.Now).TotalSeconds);
                expiry.Text = remaining > 0 ? $"{remaining} 秒后过期" : "二维码已过期，请刷新";
            }
            else expiry.Text = "";
        }
        updatePhoneCountdown = UpdateCountdown;
        var transmission = ActionButton("传输说明", () => { ShowDetails("传输说明", "手机通过固定的 Tailscale HTTPS 网址访问本机。TLS 在本机终止，中转服务器只转发密文；平台仍可处理连接所需的设备与网络信息。扫描文件保存在电脑，只有经电脑批准的手机可访问自己的任务。\n\n保留本机应用数据和同一账号时，重启应用后网址和有效绑定可恢复。绑定最长 30 天；主动撤销、清除浏览器数据、换浏览器或变更网址后需要重新配对。\n\n手机收藏配对后的网址即可再次打开。电脑需联网并运行应用；如需登录 Windows 后自动恢复，请在设置中开启“登录时启动”。Tailscale 免费个人套餐仅限非商业用途。"); return Task.CompletedTask; }, quiet: true); transmission.LeadingIcon = "help"; page.FooterLeading(transmission);
        page.Updates.Add(() =>
        {
            bool running = previewPhoneReady || remote.Running; bool starting = previewConnectionStage != null || remote.IsStarting;
            bool enabled = previewPhoneReady || starting || settings.PhoneEnabled;
            var account = previewPhoneReady || previewConnectionStage == "funnel" ? new TailscaleAccount("signedIn", "example@tailscale.test") : remote.Account;
            bool loginPending = remote.AccountAction == "login";
            bool logoutPending = remote.AccountAction == "logout";
            accountStatus.Text = remote.AccountAction switch
            {
                "login" => remote.AccountLoginUrl != null ? "请在电脑浏览器中完成登录" : "正在准备登录…",
                "logout" => "正在退出登录…",
                "status" => "正在检查账号…",
                _ => account.Display
            };
            hints.SetToolTip(accountStatus, accountStatus.Text);
            login.Text = loginPending ? "打开登录页" : account.CanLogout ? "重新登录…" : "登录";
            login.Visible = !logoutPending;
            login.Enabled = remote.AccountAction == null || loginPending && remote.AccountLoginUrl != null;
            logout.Visible = account.CanLogout && !loginPending && !logoutPending;
            logout.Enabled = remote.AccountAction == null;
            cancelLogin.Visible = loginPending;
            var actions = (login.Text, login.Visible, logout.Visible, cancelLogin.Visible);
            if (actions != lastAccountActions)
            {
                lastAccountActions = actions;
                accountRow.PerformLayout();
                accountActions.PerformLayout();
            }
            toggle.Checked = enabled; toggle.Pending = starting; toggle.Enabled = !starting && !loginPending && !logoutPending; cancel.Visible = starting && !loginPending && !logoutPending;
            connect.Visible = starting && (previewConnectionStage == "funnel" || remote.ConnectionUrl != null && remote.ConnectionAction == "启用固定网址");
            restart.Visible = phoneDetails.Visible = enabled && !running && !starting && remote.LastError != null;
            bool healthy = previewPhoneReady || remote.LinkHealthy;
            string status = starting && (previewConnectionStage != null || remote.ConnectionUrl != null) ? "请在电脑完成账号连接"
                : enabled && (loginPending || logoutPending) ? "账号操作期间手机网页暂停"
                : enabled && settings.PhoneAccountPaused ? "请先登录 Tailscale 以恢复手机网页"
                : enabled && !running && !starting && !remote.NeedsUserAction ? "等待网络，正在自动恢复…"
                : enabled ? remote.Message : "未开启";
            state.Set(status, warning: remote.NeedsUserAction || running && !healthy && remote.Message == RemoteAgent.LinkWarning, active: starting || enabled && !running && !settings.PhoneAccountPaused && !remote.NeedsUserAction, muted: !enabled || settings.PhoneAccountPaused);
            hints.SetToolTip(state, remote.LastError ?? status);
            string? code = previewPhoneReady ? previewPairingCode ? "https://example.invalid/design-preview" : null : remote.PairingUrl;
            pairing.Visible = enabled;
            pairContent.ShowQr = healthy && code != null;
            refreshCode.Enabled = healthy;
            copyLink.Enabled = previewPhoneReady || remote.PublicUrl != null;
            title.Text = pairContent.ShowQr ? "手机相机扫码配对" : !healthy ? "等待固定网址恢复" : remote.Phones.Count > 0 || previewPhoneReady ? "已完成配对" : "准备配对二维码";
            pairHint.Text = pairContent.ShowQr ? "扫码后在电脑确认" : !healthy ? "固定网址可用后即可配对" : "刷新二维码可添加手机";
            if (lastCode != code)
            {
                Bitmap? nextImage = null;
                if (code != null)
                {
                    using var generator = new QRCodeGenerator();
                    using var data = generator.CreateQrCode(code, QRCodeGenerator.ECCLevel.M);
                    using var png = new PngByteQRCode(data);
                    using var stream = new MemoryStream(png.GetGraphic(6));
                    using var image = Image.FromStream(stream);
                    nextImage = new Bitmap(image);
                }
                var old = qr.Image;
                qr.Image = nextImage;
                old?.Dispose();
                lastCode = code;
            }
            UpdateCountdown();
            SyncPhoneRows(requests, requestRows, remote.Pending, p => p.Id, p =>
                new FormRow(p.Name, Ui.Label("请求配对"), Ui.Actions(ActionButton("拒绝", () => remote.ApproveAsync(p.Id, false), quiet: true), ActionButton("允许配对", () => remote.ApproveAsync(p.Id, true), true))));
            requests.Visible = running && requestRows.Count > 0;
            List<Phone> list = previewPhoneReady ? [new("preview", "我的手机")] : remote.Phones;
            SyncPhoneRows(phones, phoneRows, list, p => p.Id, p =>
            {
                var remove = ActionButton("解除配对…", async () =>
                {
                    if (MessageBox.Show(this, $"解除「{p.Name}」的配对？这部手机需要重新扫码。", "解除手机配对", MessageBoxButtons.OKCancel) == DialogResult.OK)
                        await remote.RevokePhoneAsync(p.Id);
                }, quiet: true);
                var card = new FileCard("phone", remove);
                card.NameLabel.Text = p.Name; card.MetadataLabel.Text = "已配对";
                return card;
            }, revokeAll);
            phones.Visible = running && phoneRows.Count > 0;
        }); return page;
    }
    static void OpenTailscaleLogin(string url)
    {
        try { Processes.Open(url); }
        catch { throw new UserOperationException("无法打开默认浏览器，请检查 Windows 默认浏览器设置后重试。"); }
    }

    async Task SignInTailscale()
    {
        if (remote.AccountLoginUrl is { } pending)
        {
            OpenTailscaleLogin(pending);
            return;
        }
        if (remote.ConnectionAction == "登录账号" && remote.ConnectionUrl is { } existing)
        {
            OpenTailscaleLogin(existing);
            return;
        }
        if (remote.Account.CanLogout && MessageBox.Show(this,
            "重新登录期间手机网页会暂时中断。换账号可能改变固定网址，已配对手机可能需要重新扫码。",
            "重新登录 Tailscale", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
        if (await remote.SignInAsync(OpenTailscaleLogin))
        {
            settings.PhoneAccountPaused = false;
            Save();
            _ = RestorePhoneReception(manual: true);
        }
    }

    async Task SignOutTailscale()
    {
        if (MessageBox.Show(this,
            "退出后，手机网页会暂停，直到你重新登录。再次登录时，固定网址可能变化，手机可能需要重新扫码。",
            "退出 Tailscale 登录", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
        settings.PhoneAccountPaused = true;
        Save();
        await remote.SignOutAsync();
    }

    static void SyncPhoneRows<T>(GroupPanel group, Dictionary<string, Control> rows, IReadOnlyList<T> items, Func<T, string> id, Func<T, Control> build, Control? footer = null)
    {
        if (rows.Count == items.Count && items.All(item => rows.ContainsKey(id(item)))) return;
        var visible = items.Select(id).ToHashSet(StringComparer.Ordinal);
        group.SuspendLayout();
        try
        {
            foreach (string key in rows.Keys.Where(key => !visible.Contains(key)).ToArray())
            {
                rows[key].Dispose(); rows.Remove(key);
            }
            foreach (var item in items)
            {
                string key = id(item);
                if (rows.ContainsKey(key)) continue;
                var row = build(item);
                rows.Add(key, row); group.AddRow(row);
            }
            if (footer != null) group.Controls.SetChildIndex(footer, group.Controls.Count - 1);
        }
        finally { group.ResumeLayout(); }
    }
    async Task StartPhoneService()
    {
        settings.PhoneEnabled = true; Save();
        await RestorePhoneReception(manual: true);
    }
    async Task StopPhoneService()
    {
        settings.PhoneEnabled = false; Save();
        await remote.StopAsync();
    }

    UtilityPage HistoryPage()
    {
        var page = new UtilityPage("任务记录"); bool printTab = false; long revision = -1;
        var grid = new HistoryGrid { Height = 254, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false, RowHeadersVisible = false, MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BackgroundColor = Theme.Card, BorderStyle = BorderStyle.None, EnableHeadersVisualStyles = false, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal, GridColor = Theme.Border };
        grid.ColumnHeadersDefaultCellStyle.BackColor = Theme.Sidebar; grid.ColumnHeadersDefaultCellStyle.ForeColor = Theme.Text; grid.DefaultCellStyle.BackColor = Theme.Card; grid.DefaultCellStyle.ForeColor = Theme.Text; grid.DefaultCellStyle.SelectionBackColor = Theme.Selection; grid.DefaultCellStyle.SelectionForeColor = Theme.Text; grid.RowTemplate.Height = 36; grid.ColumnHeadersHeight = 32;
        grid.Columns.Add("file", "文件"); grid.Columns.Add("source", "来源"); grid.Columns.Add("time", "时间"); grid.Columns.Add("state", "状态"); grid.Columns[0].FillWeight = 180; grid.Columns[2].FillWeight = 65;
        var scanTab = Ui.Button("扫描"); var printButton = Ui.Button("打印"); var tabs = Ui.Actions(scanTab, printButton); Ui.LogicalHeight(tabs, 44); page.Add(tabs); var gridCard = new GroupPanel(); Ui.LogicalHeight(grid, 254); gridCard.AddRow(grid); page.Add(gridCard);
        var summary = page.FooterSummary;
        var open = ActionButton("打开位置", () => { var path = SelectedPath(); if (path != null) Reveal(path); return Task.CompletedTask; });
        UtilityButton show = null!;
        show = ActionButton("预览", () => { PreviewScanFiles(SelectedFiles(), show); return Task.CompletedTask; }, true);
        var cancel = ActionButton("取消打印", () => { if (grid.SelectedRows.Count > 0 && grid.SelectedRows[0].Tag is PrintRecord p) { printing.Cancel(p); recordsRevision++; } return Task.CompletedTask; });
        var detail = ActionButton("详情", () => { if (grid.SelectedRows.Count > 0) ShowDetails("任务详情", grid.SelectedRows[0].Tag switch { ScanRecord r => r.Message, PrintRecord p => p.Status, _ => "暂无详情" }); return Task.CompletedTask; }, quiet: true);
        var queue = ActionButton("查看打印队列", () =>
        {
            if (grid.SelectedRows.Count > 0 && grid.SelectedRows[0].Tag is PrintRecord record) OpenPrintQueue(record.Queue);
            return Task.CompletedTask;
        }, quiet: true);
        page.Footer(detail, queue, cancel, open, show); summary.AutoEllipsis = true;
        IReadOnlyList<string> SelectedFiles() => grid.SelectedRows.Count == 0 ? [] : grid.SelectedRows[0].Tag switch { ScanRecord r => r.Files, PrintRecord p => [File.Exists(p.PreparedFile) ? p.PreparedFile : p.File], _ => [] };
        string? SelectedPath() => SelectedFiles().FirstOrDefault(File.Exists);
        void Selection()
        {
            var files = SelectedFiles(); open.Enabled = files.Any(File.Exists);
            bool recovered = grid.SelectedRows.Count > 0 && grid.SelectedRows[0].Tag is ScanRecord { FailureCode: ScanFailureCode.OutputSaveFailed };
            open.Text = recovered ? "打开保留文件的位置" : "打开位置";
            show.Enabled = open.Enabled || files.Count > 1; show.Text = files.Count > 1 ? "查看文件…" : "预览";
            queue.Visible = cancel.Visible = printTab; queue.Enabled = cancel.Enabled = printTab && grid.SelectedRows.Count > 0;
            summary.Text = files.Count == 0 ? "请选择有结果的任务" : Path.GetFileName(files[0]) + (files.Count > 1 ? $" · {files.Count} 个文件" : "");
        }
        grid.SelectionChanged += (_, _) => Selection();
        void Fill()
        {
            if (revision == recordsRevision) { Selection(); return; } revision = recordsRevision;
            var previous = grid.SelectedRows.Count > 0 ? grid.SelectedRows[0].Cells[0].Value?.ToString() : null;
            grid.SuspendLayout(); grid.Rows.Clear();
            if (printTab) foreach (var p in printing.Records.OrderByDescending(x => x.Date).Take(200)) { int i = grid.Rows.Add(Path.GetFileName(p.File), "打印", p.Date.ToLocalTime().ToString("MM-dd HH:mm"), p.Status.StartsWith("已提交") ? "已提交" : p.Status.StartsWith("已向") ? "已请求取消" : p.Status.StartsWith("未能提交") ? "未能提交" : "需核对"); grid.Rows[i].Tag = p; }
            else foreach (var r in scanRecords.OrderByDescending(x => x.CreatedAt).Take(200)) { int i = grid.Rows.Add(r.Files.Count > 0 ? Path.GetFileName(r.Files[0]) : "扫描任务", (r.Origin switch { "phone" => "手机", "panel" => "面板", _ => "电脑" }) + $" · {r.Pages}页", r.CreatedAt.ToLocalTime().ToString("MM-dd HH:mm"), ShortStatus(r.Status)); grid.Rows[i].Tag = r; }
            if (previous != null) foreach (DataGridViewRow row in grid.Rows) if (Equals(row.Cells[0].Value?.ToString(), previous)) { row.Selected = true; break; }
            grid.ResumeLayout(); Selection();
        }
        scanTab.Click += (_, _) => { printTab = false; revision = -1; page.RefreshView(); }; printButton.Click += (_, _) => { printTab = true; revision = -1; page.RefreshView(); };
        page.HeaderActions.Controls.Add(ActionButton("刷新", () => { revision = -1; Fill(); return Task.CompletedTask; }, quiet: true));
        page.Updates.Add(() => { grid.RowTemplate.Height = Theme.Px(grid, 38); grid.ColumnHeadersHeight = Theme.Px(grid, 36); foreach (DataGridViewRow row in grid.Rows) row.Height = Theme.Px(grid, 38); grid.Columns[1].MinimumWidth = Theme.Px(grid, 88); grid.Columns[2].MinimumWidth = Theme.Px(grid, 106); grid.Columns[3].MinimumWidth = Theme.Px(grid, 100); scanTab.BackColor = !printTab ? Theme.Selection : Theme.Card; printButton.BackColor = printTab ? Theme.Selection : Theme.Card; Fill(); }); return page;
    }
    static string ShortStatus(string status) => status switch { "succeeded" => "已完成", "partial" => "部分完成", "failed" => "未完成", "cancelled" => "已取消", "interrupted" => "已中断", "accepted" or "preparing" => "准备中", "scanning" => "扫描中", _ => status };

    UtilityPage SettingsPage()
    {
        var page = new UtilityPage("设置"); Help(page, "关于", AppName + "\n版本 " + Application.ProductVersion.Split('+')[0] + "\nWindows 10/11 x64");
        var print = page.Section("打印"); var queue = Ui.Field("");
        var chooseQueue = ActionButton("选择…", ChooseQueue, quiet: true);
        print.AddRow(new FormRow("Windows 打印队列", queue, chooseQueue));
        var devices = page.Section("电脑扫描"); var scanner = Ui.Field("");
        devices.AddRow(new FormRow("WIA 扫描仪", scanner, ActionButton("选择…", () => ChooseScanner(requireDcp7180Dn: false), quiet: true)));
        devices.AddRow(SaveFolderRow(page));
        var connection = page.Section("Brother 扫描连接"); var ip = Ui.Input(settings.PrinterIp);
        var brotherScanner = Ui.Field("");
        connection.AddRow(new FormRow("打印机地址", ip, ActionButton("检测连接", () => ApplyAddress(ip), quiet: true)));
        connection.AddRow(new FormRow("DCP-7180DN", brotherScanner, ActionButton("绑定…", () => ChooseScanner(requireDcp7180Dn: true), quiet: true)));
        var background = page.Section("后台"); var login = new ToggleSwitch("登录时启动"); var awake = new ToggleSwitch("接收时保持唤醒");
        background.AddRow(new FormRow("登录时启动", login)); background.AddRow(new FormRow("接收时保持唤醒", awake));
        login.Click += async (_, _) => await Run(() => { Program.LoginStartup(!settings.StartAtLogin); settings.StartAtLogin = !settings.StartAtLogin; Save(); return Task.CompletedTask; }, login);
        awake.Click += async (_, _) => await Run(() => { settings.KeepAwake = !settings.KeepAwake; Save(); return Task.CompletedTask; }, awake);
        var extra = new GroupPanel { Visible = false };
        page.Disclosure("驱动与诊断", (_, _) => { extra.Visible = !extra.Visible; page.FitContent(); }); page.Add(extra);
        extra.AddRow(new FormRow("官方驱动", Ui.Label("Brother DCP-7180DN", true), ActionButton("下载安装…", () => { Processes.Open(Program.DriverUrl); return Task.CompletedTask; }, quiet: true)));
        extra.AddRow(new FormRow("系统打印机", Ui.Label(""), ActionButton("打开设置", () => { Processes.Open("ms-settings:printers"); return Task.CompletedTask; }, quiet: true)));
        extra.AddRow(new FormRow("诊断与数据", Ui.Label(""), ActionButton("打开目录", () => { Processes.Open(directory); return Task.CompletedTask; }, quiet: true)));
        extra.AddRow(new FormRow("崩溃日志", Ui.Label(""), ActionButton("打开日志", () => { Directory.CreateDirectory(CrashHandling.LogDirectory); Processes.Open(CrashHandling.LogDirectory); return Task.CompletedTask; }, quiet: true)));
        extra.AddRow(new FormRow("使用帮助", Ui.Label(""), ActionButton("查看说明", () => { Processes.Open(Processes.Component("使用说明.txt")); return Task.CompletedTask; }, quiet: true)));
        page.Updates.Add(() =>
        {
            scanner.Text = DesktopScannerSelected ? settings.SelectedDesktopScannerName : "未选择";
            brotherScanner.Text = settings.BrotherScannerBound ? settings.ScannerName : "未绑定";
            queue.Text = HasPrintQueue ? settings.PrinterQueue : "未选择";
            chooseQueue.Enabled = !printingNow;
            hints.SetToolTip(scanner, settings.SelectedDesktopScannerId);
            hints.SetToolTip(brotherScanner, settings.ScannerId);
            login.Checked = settings.StartAtLogin; awake.Checked = settings.KeepAwake;
        });
        return page;
    }
    async Task ApplyAddress(InputField input)
    {
        EnsureCanConfigure();
        string next;
        try { next = Settings.ValidateIp(input.Text.Trim()); }
        catch (ArgumentException ex) { throw new UserOperationException(ex.Message, ex); }
        var status = await Ipp.StatusAsync(next); EnsureCanConfigure();
        if (next != settings.PrinterIp)
        {
            if (HasPrinterAddress && MessageBox.Show(this, "更换 Brother 地址会关闭手机和面板接收，需要重新绑定 Brother 扫描仪。", "更换打印机地址", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            await StopPanel(); await remote.StopAsync(); EnsureCanConfigure(); settings.PrinterIp = next; Save();
        }
        input.Text = settings.PrinterIp; printerStatus = status; deviceChecked = true; connectionError = null;
    }
    Task ChooseScanner(bool requireDcp7180Dn)
    {
        EnsureCanConfigure();
        if (requireDcp7180Dn && !HasPrinterAddress) throw new UserOperationException("请先填写并检测 Brother 打印机地址。");

        using var dialog = new Form
        {
            Text = requireDcp7180Dn ? "绑定 DCP-7180DN 扫描仪" : "选择扫描仪",
            Font = Font, AutoScaleMode = AutoScaleMode.None, ClientSize = new Size(Theme.Px(this, 590), Theme.Px(this, 210)),
            StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false, BackColor = Theme.Surface
        };
        var select = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = nameof(ScannerInfo.Name), AccessibleName = "WIA 扫描仪" };
        var info = Ui.Label(requireDcp7180Dn ? "查找当前电脑已安装的 DCP-7180DN 扫描仪" : "查找 Windows 已识别的 WIA 扫描仪", true);
        info.AutoEllipsis = false;
        var search = Ui.Button("查找");
        var bind = Ui.Button(requireDcp7180Dn ? "绑定" : "使用此扫描仪", true);
        var detail = Ui.Button("详情", quiet: true);
        var driver = Ui.Button(requireDcp7180Dn ? "安装官方驱动…" : "Windows 设备设置", quiet: true);
        driver.Click += (_, _) => Processes.Open(requireDcp7180Dn ? Program.DriverUrl : "ms-settings:printers");
        var actions = Ui.Actions(driver, detail, search, bind);
        dialog.Controls.AddRange([select, info, actions]);
        dialog.AcceptButton = bind;
        void UpdateSelection() => bind.Enabled = detail.Enabled = select.Enabled && select.SelectedItem is ScannerInfo;
        void ArrangeDialog()
        {
            int pad = Theme.Px(dialog, 22);
            select.SetBounds(pad, pad, dialog.ClientSize.Width - pad * 2, select.PreferredHeight);
            info.SetBounds(pad, select.Bottom + Theme.Px(dialog, 16), dialog.ClientSize.Width - pad * 2, Theme.Px(dialog, 62));
            var size = actions.GetPreferredSize(Size.Empty);
            actions.SetBounds(dialog.ClientSize.Width - pad - size.Width, dialog.ClientSize.Height - pad - size.Height, size.Width, size.Height);
        }
        dialog.Layout += (_, _) => ArrangeDialog();
        dialog.DpiChanged += (_, _) => ArrangeDialog();
        select.SelectedIndexChanged += (_, _) => UpdateSelection();
        UpdateSelection();
        detail.Click += (_, _) =>
        {
            if (select.SelectedItem is ScannerInfo scanner) ShowDetails("扫描仪详情", $"WIA ID：{scanner.Id}\n\n{scanner.Details}");
        };
        search.Click += async (_, _) =>
        {
            search.Enabled = select.Enabled = false;
            select.Items.Clear(); UpdateSelection();
            info.Text = "正在查找…";
            try
            {
                var list = await WiaBackend.DiscoverAsync(directory);
                if (dialog.IsDisposed) return;
                var choices = list.Where(scanner => !requireDcp7180Dn || scanner.IsDcp7180Dn).ToArray();
                select.Items.AddRange(choices);
                string previousId = requireDcp7180Dn ? settings.ScannerId : settings.SelectedDesktopScannerId;
                select.SelectedIndex = Array.FindIndex(choices, scanner => scanner.Id == previousId);
                info.Text = requireDcp7180Dn
                    ? choices.Length == 0 ? "未发现 DCP-7180DN 扫描仪，请先安装 Brother 官方驱动。" : $"请选择驱动中指向 {settings.PrinterIp} 的 DCP-7180DN。"
                    : choices.Length == 0 ? "未发现 WIA 扫描仪。请检查设备连接和 WIA 驱动，再查找。" : "请选择用于电脑扫描的设备。";
            }
            catch (Exception ex)
            {
                CrashHandling.Record(ex, "discover-scanner");
                if (!dialog.IsDisposed) info.Text = ex is ScanFailureException ? ex.Message : "无法查找扫描仪。请检查 WIA 驱动，再点击“查找”。";
            }
            finally
            {
                if (!dialog.IsDisposed) { search.Enabled = select.Enabled = true; UpdateSelection(); }
            }
        };
        bind.Click += async (_, _) =>
        {
            if (select.SelectedItem is not ScannerInfo scanner) return;
            search.Enabled = select.Enabled = false; UpdateSelection();
            try
            {
                EnsureCanConfigure();
                if (requireDcp7180Dn)
                {
                    await Ipp.StatusAsync(settings.PrinterIp);
                    if (dialog.IsDisposed) return;
                    EnsureCanConfigure();
                    if (MessageBox.Show(dialog, $"确认“{scanner.Name}”在 Brother 驱动中指向 {settings.PrinterIp}？\n重新绑定将关闭手机与面板接收。", "绑定扫描仪", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
                    await StopPanel(); await remote.StopAsync(); EnsureCanConfigure();
                    settings.ScannerId = scanner.Id; settings.ScannerName = scanner.Name; settings.ScannerBoundIp = settings.PrinterIp;
                    Save();
                }
                else
                {
                    var previous = (settings.DesktopScannerId, settings.DesktopScannerName, settings.ScanDismissedResultId);
                    settings.DesktopScannerId = scanner.Id;
                    settings.DesktopScannerName = scanner.Name;
                    settings.ScanDismissedResultId = scanRecords.LastOrDefault(r => r.Origin == "local")?.Id ?? "";
                    try { Save(); }
                    catch { (settings.DesktopScannerId, settings.DesktopScannerName, settings.ScanDismissedResultId) = previous; throw; }
                }
                if (!dialog.IsDisposed) dialog.DialogResult = DialogResult.OK;
            }
            catch (Exception ex)
            {
                CrashHandling.Record(ex, "bind-scanner");
                if (!dialog.IsDisposed) info.Text = ex is PrinterConnectionException or UserOperationException ? ex.Message : "无法保存扫描仪选择。请在电脑上查看诊断后重试。";
            }
            finally
            {
                if (!dialog.IsDisposed) { search.Enabled = select.Enabled = true; UpdateSelection(); }
            }
        };
        dialog.ShowDialog(this);
        return Task.CompletedTask;
    }
    Task ChooseQueue()
    {
        if (printingNow) throw new UserOperationException("请等待当前批次提交结束，再更换打印队列。");
        string[] queues = printing.Queues();
        if (queues.Length == 0)
        {
            var settingsButton = new TaskDialogButton("打开 Windows 打印设置");
            if (ShowRecovery("选择打印队列", "Windows 中还没有打印队列", "请在 Windows 的打印机和扫描仪设置中添加设备，再返回选择。", settingsButton) == settingsButton)
                Processes.Open("ms-settings:printers");
            return Task.CompletedTask;
        }

        using var dialog = new Form
        {
            Text = "选择 Windows 打印队列", ClientSize = new(Theme.Px(this, 540), Theme.Px(this, 145)),
            AutoScaleMode = AutoScaleMode.None, Font = Theme.Font(), StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, BackColor = Theme.Surface
        };
        var select = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Windows 打印队列" };
        select.Items.AddRange(queues);
        select.SelectedIndex = Array.FindIndex(queues, name => string.Equals(name, settings.PrinterQueue, StringComparison.OrdinalIgnoreCase));
        var apply = Ui.Button("使用此队列", true);
        apply.DialogResult = DialogResult.OK;
        apply.Enabled = select.SelectedIndex >= 0;
        select.SelectedIndexChanged += (_, _) => apply.Enabled = select.SelectedIndex >= 0;
        dialog.Controls.AddRange([select, apply]);
        dialog.AcceptButton = apply;
        void ArrangeDialog()
        {
            int pad = Theme.Px(dialog, 22);
            select.SetBounds(pad, pad, dialog.ClientSize.Width - pad * 2, select.PreferredHeight);
            var size = apply.GetPreferredSize(Size.Empty);
            apply.SetBounds(dialog.ClientSize.Width - pad - size.Width, dialog.ClientSize.Height - pad - size.Height, size.Width, size.Height);
        }
        dialog.Layout += (_, _) => ArrangeDialog();
        dialog.DpiChanged += (_, _) => ArrangeDialog();
        if (dialog.ShowDialog(this) != DialogResult.OK || select.SelectedItem is not string queue) return Task.CompletedTask;

        printing.ValidateQueue(queue);
        string previous = settings.PrinterQueue;
        settings.PrinterQueue = queue;
        try { Save(); }
        catch { settings.PrinterQueue = previous; throw; }
        printBatch.ClearDeviceFailure();
        return Task.CompletedTask;
    }
}
