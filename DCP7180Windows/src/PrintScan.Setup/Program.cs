using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PrintScan.Setup;
internal static class Program
{
    [STAThread] static void Main()
    {
        ApplicationConfiguration.Initialize();
        if (!Environment.Is64BitOperatingSystem || Environment.OSVersion.Version < new Version(10, 0, 17763))
        { MessageBox.Show("需要 Windows 10/11 64 位。推荐 Windows 10 22H2 或 Windows 11。", "系统不兼容"); return; }
        Application.Run(new SetupForm());
    }
}
internal sealed class SetupForm : Form
{
    const string AppName = "打印与扫描";
    const string InstallKey = @"Software\PrintScan";
    readonly string previousTarget;
    string target = "";
    readonly TextBox location = new() { Dock = DockStyle.Fill, AccessibleName = "安装位置" };
    readonly Button browse = new() { Text = "浏览…", AutoSize = true, MinimumSize = new Size(80, 32), Margin = new Padding(10, 0, 0, 0) };
    readonly Button primary = new() { Text = "安装", AutoSize = true, MinimumSize = new Size(96, 34), Margin = new Padding(0) };
    readonly Button cancel = new() { Text = "取消", AutoSize = true, MinimumSize = new Size(96, 34), Margin = new Padding(10, 0, 0, 0) };
    readonly Label error = new() { AutoSize = true, MaximumSize = new Size(554, 0), ForeColor = SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(164, 38, 44), Visible = false, Margin = new Padding(0, 16, 0, 0) };
    readonly Label status = new() { Text = "正在准备安装…", AutoSize = true, Margin = new Padding(0, 0, 0, 14) };
    readonly ProgressBar progress = new() { Dock = DockStyle.Top, Height = 18, Maximum = 100, Margin = new Padding(0) };
    readonly CheckBox start = new() { Checked = true, Text = "打开打印与扫描", AutoSize = true, Margin = new Padding(0, 22, 0, 0) };
    readonly Label completedMessage = new() { Text = "可以开始使用了。", AutoSize = true, MaximumSize = new Size(554, 0), Margin = new Padding(0) };
    readonly TableLayoutPanel locationPage, progressPage, completedPage;
    bool installing, installed;
    public SetupForm()
    {
        Text = AppName + " 安装程序"; ClientSize = new Size(620, 380);
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen; Font = new Font("Microsoft YaHei UI", 10);
        AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        previousTarget = LoadInstallDirectory(); location.Text = previousTarget;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1, Margin = new Padding(0) };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 82));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 66));
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(28, 22, 28, 16), BackColor = SystemColors.Window, Margin = new Padding(0) };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 44));
        header.Controls.Add(new Label { Text = AppName, AutoSize = true, Font = new Font(Font.FontFamily, 18, FontStyle.Bold), Anchor = AnchorStyles.Left, Margin = new Padding(0) }, 0, 0);
        header.Controls.Add(new PictureBox { Image = Icon?.ToBitmap(), SizeMode = PictureBoxSizeMode.Zoom, Width = 36, Height = 36, Anchor = AnchorStyles.Right, TabStop = false }, 1, 0);
        layout.Controls.Add(header, 0, 0);

        var pages = new Panel { Dock = DockStyle.Fill, BackColor = SystemColors.Window, Padding = new Padding(28, 16, 28, 20), Margin = new Padding(0) };
        locationPage = Page("选择安装位置"); progressPage = Page("正在安装"); completedPage = Page("安装完成");
        locationPage.Controls.Add(new Label { Text = "安装位置", AutoSize = true, Margin = new Padding(0, 0, 0, 8) });
        var pathRow = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Margin = new Padding(0) };
        pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        pathRow.Controls.Add(location, 0, 0); pathRow.Controls.Add(browse, 1, 0);
        locationPage.Controls.Add(pathRow); locationPage.Controls.Add(error);
        progressPage.Controls.Add(status); progressPage.Controls.Add(progress);
        completedPage.Controls.Add(completedMessage); completedPage.Controls.Add(start);
        foreach (var page in new[] { locationPage, progressPage, completedPage })
            for (int row = 0; row < page.Controls.Count; row++) page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        pages.Controls.Add(locationPage); pages.Controls.Add(progressPage); pages.Controls.Add(completedPage);
        layout.Controls.Add(pages, 0, 1);

        var footer = new Panel { Dock = DockStyle.Fill, Padding = new Padding(28, 16, 28, 16), Margin = new Padding(0) };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = new Padding(0) };
        buttons.Controls.Add(cancel); buttons.Controls.Add(primary); footer.Controls.Add(buttons); buttons.BringToFront();
        layout.Controls.Add(footer, 0, 2); Controls.Add(layout);
        browse.Click += (_, _) => Browse(); cancel.Click += (_, _) => Close();
        primary.Click += async (_, _) => { if (installed) Finish(); else await Install(); };
        AcceptButton = primary; CancelButton = cancel;
        FormClosing += (_, e) => { if (installing) e.Cancel = true; };
        Shown += (_, _) => location.Focus();
        ShowPage(locationPage);
    }
    TableLayoutPanel Page(string title)
    {
        var page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, AutoScroll = true, Margin = new Padding(0), Visible = false };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        page.Controls.Add(new Label { Text = title, AutoSize = true, Font = new Font(Font.FontFamily, 12, FontStyle.Bold), Margin = new Padding(0, 0, 0, 20) });
        return page;
    }
    void ShowPage(Control page)
    {
        locationPage.Visible = page == locationPage; progressPage.Visible = page == progressPage; completedPage.Visible = page == completedPage;
        page.BringToFront();
    }
    void Browse()
    {
        using var dialog = new FolderBrowserDialog { Description = "选择安装位置", UseDescriptionForTitle = true, SelectedPath = Directory.Exists(location.Text) ? location.Text : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ShowNewFolderButton = true };
        if (dialog.ShowDialog(this) == DialogResult.OK) location.Text = dialog.SelectedPath;
    }
    static string LoadInstallDirectory()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(InstallKey);
            if (key?.GetValue("InstallDirectory") is string saved) return InstallFiles.NormalizeTarget(saved);
        }
        catch (Exception) { /* Fall back when a saved location is invalid or unavailable. */ }
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "PrintScan");
        var legacy = Path.Combine(root, "1.2.0");
        return File.Exists(Path.Combine(legacy, "PrintScan.exe")) ? legacy : root;
    }
    async Task Install()
    {
        if (installing || installed) return;
        try { target = InstallFiles.NormalizeTarget(location.Text); location.Text = target; }
        catch (Exception ex) { ShowError(ex.Message); return; }
        if (Mutex.TryOpenExisting("Local\\PrintScan.Desktop", out var mutex)) { mutex?.Dispose(); MessageBox.Show(this, "请先从通知区域退出正在运行的扫描程序，再安装。", "程序正在运行"); return; }
        installing = true; primary.Enabled = false; cancel.Enabled = false; error.Visible = false;
        progress.Value = 0; status.Text = "正在准备安装…"; primary.Text = "正在安装…"; ShowPage(progressPage);
        var updates = new Progress<InstallProgress>(value => { if (installing) { progress.Value = value.Percent; status.Text = value.Message; } });
        try
        {
            await Task.Run(() =>
            {
                using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip") ?? throw new IOException("安装包缺少程序文件。");
                InstallFiles.ExtractAndVerify(stream, target, updates);
            });
            status.Text = "正在创建快捷方式…"; progress.Value = 95;
            string exe = Path.Combine(target, "PrintScan.exe");
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            Shortcut(Path.Combine(desktop, AppName + ".lnk"), exe);
            var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            var menu = Path.Combine(programs, AppName);
            Directory.CreateDirectory(menu);
            Shortcut(Path.Combine(menu, AppName + ".lnk"), exe);
            Shortcut(Path.Combine(menu, "使用说明.lnk"), Path.Combine(target, "Components", "使用说明.txt"));
            using (var key = Registry.CurrentUser.CreateSubKey(InstallKey)) key.SetValue("InstallDirectory", target);
            using (var startup = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true))
                if (startup?.GetValue("PrintScan") is string) startup.SetValue("PrintScan", "\"" + exe + "\" --background");
            if (!target.Equals(previousTarget, StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(previousTarget, "PrintScan.exe")))
                completedMessage.Text = "若使用机身扫描，请在应用中重新允许防火墙通信。";
            progress.Value = 100; installed = true;
        }
        catch (Exception ex) { ShowError(ex is UnauthorizedAccessException ? "无法写入该位置，请选择其他文件夹后重试。" : "安装未完成：" + ex.Message); }
        finally { installing = false; }
        primary.Enabled = true; cancel.Enabled = true;
        if (installed)
        {
            primary.Text = "关闭"; cancel.Visible = false; CancelButton = null;
            ShowPage(completedPage); primary.Focus();
        }
        else { primary.Text = "安装"; ShowPage(locationPage); location.Focus(); }
    }
    void ShowError(string message) { error.Text = message; error.Visible = true; }
    void Finish()
    {
        if (start.Checked)
        {
            try
            {
                using var app = Process.Start(new ProcessStartInfo(Path.Combine(target, "PrintScan.exe")) { UseShellExecute = true })
                    ?? throw new IOException("系统未能启动程序。");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "程序已安装，但暂时无法打开。请稍后使用桌面快捷方式。\n\n" + ex.Message, "无法打开程序", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
        Close();
    }
    static void Shortcut(string path, string target)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
        dynamic shortcut = shell.CreateShortcut(path); shortcut.TargetPath = target; shortcut.WorkingDirectory = Path.GetDirectoryName(target); shortcut.Description = AppName; shortcut.Save();
        Marshal.FinalReleaseComObject(shortcut); Marshal.FinalReleaseComObject(shell);
    }
}
