namespace PrintScan.App;

internal static class CrashHandling
{
    static CrashLog? log;
    static bool dialogs;
    static int reporting;
    static CrashLog Log => log ??= new CrashLog(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PrintScan"), "startup");
    public static string LogDirectory => Log.DirectoryPath;

    // Called before creating any WinForms handles, including the DPI probe.
    public static void Install(string dataDirectory, string role, bool showDialogs, bool captureUiExceptions = true)
    {
        var sessionLog = log = new CrashLog(dataDirectory, role); dialogs = showDialogs;
        sessionLog.WriteEvent("session-start", "Application process started.");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            var error = e.ExceptionObject as Exception ?? new Exception("Unhandled non-Exception object.");
            sessionLog.WriteException(error, "AppDomain.UnhandledException", e.IsTerminating);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            sessionLog.WriteException(e.Exception, "TaskScheduler.UnobservedTaskException");
            e.SetObserved();
        };
        Application.SetUnhandledExceptionMode(captureUiExceptions ? UnhandledExceptionMode.CatchException : UnhandledExceptionMode.ThrowException);
        Application.ThreadException += (_, e) => ReportUiException(e.Exception);
    }

    public static void SetContext(string value) => log?.SetContext(value);
    public static string? Record(Exception error, string source, bool terminating = false) => Log.WriteException(error, source, terminating);
    public static void Complete(int exitCode) => log?.WriteEvent("session-end", $"Application returned exit code {exitCode}.");

    static void ReportUiException(Exception error)
    {
        string? path = Record(error, "Application.ThreadException");
        // Re-entrant failures are still logged; never open a stack of dialogs.
        if (!dialogs || Interlocked.CompareExchange(ref reporting, 1, 0) != 0) return;
        try { MessageBox.Show("当前操作未完成。请回到刚才的页面检查结果。\n\n" + Message(path), "操作失败", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        catch (Exception ex) { Record(ex, "exception-dialog"); }
        finally { Volatile.Write(ref reporting, 0); }
    }

    public static void ReportFatal(Exception error, bool showDialog)
    {
        string? path = Record(error, "Main", terminating: true);
        if (!showDialog) return;
        try { MessageBox.Show("程序遇到错误，请重新打开应用。\n\n" + Message(path), "打印与扫描", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        catch (Exception ex) { Record(ex, "fatal-dialog", terminating: true); }
    }

    static string Message(string? path) =>
        (path == null ? "日志写入失败，请保留本弹窗内容。" : "错误详情已保存到\n" + path) +
        "\n\n可在“设置 → 驱动与诊断 → 崩溃日志”打开日志目录。";
}
