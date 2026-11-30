using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using PrintScan.Core;
using Microsoft.Win32;

namespace PrintScan.App;
internal static class Program
{
    public static readonly string DataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PrintScan");
    public const string DriverUrl = "https://support.brother.com/g/b/downloadtop.aspx?c=cn&lang=zh&prod=dcp7180dn_cn";
    [STAThread]
    static int Main(string[] args)
    {
        bool preview = args.Length >= 2 && args[0] == "--ui-smoke";
        bool worker = args.Length == 2 && args[0] is "--wia-list" or "--wia-scan" or "--firewall" or "--prepare-document";
        int exitCode = 1;
        try
        {
            string directory = preview ? Path.GetFullPath(args[1]) : DataDirectory;
            CrashHandling.Install(directory, worker ? args[0][2..] : preview ? "ui-smoke" : "desktop", showDialogs: !preview && !worker, captureUiExceptions: !preview);
            exitCode = Run(args);
        }
        catch (Exception ex) { CrashHandling.ReportFatal(ex, showDialog: !preview && !worker); }
        finally { CrashHandling.Complete(exitCode); }
        return exitCode;
    }
    static int Run(string[] args)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        if (args.Length == 2 && args[0] == "--prepare-document") return DocumentWorker.Run(args[1]);
        if (args.Length == 2 && args[0] == "--wia-list") return WiaWorker.List(args[1]);
        if (args.Length == 2 && args[0] == "--wia-scan") return WiaWorker.Scan(args[1]);
        if (args.Length == 2 && args[0] == "--firewall") return Firewall(args[1]);
        ApplicationConfiguration.Initialize();
        using (var dpiProbe = new Control()) Theme.DeviceDpi = dpiProbe.DeviceDpi;
        if (args.Length is 2 or 4 && args[0] == "--ui-smoke")
        {
            if (args.Length == 4)
            {
                if (args[2] != "--layout-dpi" || !int.TryParse(args[3], out int dpi) || dpi is not (96 or 120 or 144 or 192)) return 2;
                Theme.PreviewDpi = dpi;
            }
            var output = Path.GetFullPath(args[1]); Directory.CreateDirectory(output);
            try { Application.Run(new MainForm(false, output)); }
            catch (Exception ex) { CrashHandling.Record(ex, "ui-smoke", terminating: true); Json.Save(Path.Combine(output, "ui-error.json"), new { error = ex.ToString() }); }
            return File.Exists(Path.Combine(output, "ui-error.json")) ? 1 : 0;
        }
        if (!Environment.Is64BitOperatingSystem || Environment.OSVersion.Version < new Version(10, 0, 17763))
        { MessageBox.Show("需要 Windows 10/11 64 位。建议 Windows 10 22H2 或 Windows 11。", "系统版本不兼容"); return 1; }
        using var mutex = new Mutex(true, "Local\\PrintScan.Desktop", out bool created);
        if (!created) { MessageBox.Show("打印与扫描已在运行，请从任务栏通知区域打开。", "程序已运行"); return 0; }
        Directory.CreateDirectory(DataDirectory);
        Application.Run(new MainForm(args.Contains("--background"))); return 0;
    }
    static int Firewall(string ip)
    {
        try
        {
            ip = Settings.ValidateIp(ip);
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe")) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { "advfirewall", "firewall", "add", "rule", "name=PrintScan.Panel." + ip, "dir=in", "action=allow", "protocol=UDP", "localport=54925", "remoteip=" + ip, "profile=private,domain", "program=" + Environment.ProcessPath, "enable=yes" }) start.ArgumentList.Add(a);
            using var child = Process.Start(start)!; child.WaitForExit();
            return child.ExitCode;
        }
        catch { return 1; }
    }
    public static void LoginStartup(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if (enabled) key.SetValue("PrintScan", "\"" + Environment.ProcessPath + "\" --background");
        else key.DeleteValue("PrintScan", false);
    }
}

internal static class Awake
{
    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
    public static void Set(bool enabled) => SetThreadExecutionState(enabled ? 0x80000001u : 0x80000000u);
}
