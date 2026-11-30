using System.Diagnostics;
using System.Drawing.Printing;
using System.Runtime.InteropServices;
using PrintScan.Core;

namespace PrintScan.App;
internal sealed class PrintRecord
{
    public DateTimeOffset Date { get; set; } = DateTimeOffset.Now;
    public string File { get; set; } = "";
    public string Queue { get; set; } = "";
    public string Label { get; set; } = "";
    public string Status { get; set; } = "准备提交";
    public string PreparedFile { get; set; } = "";
    public Guid? BatchId { get; set; }
    public string Pages { get; set; } = "全部";
    public int Copies { get; set; } = 1;
    public long? PrintedPages { get; set; }
    public string Engine { get; set; } = "";
    public string EngineVersion { get; set; } = "";
}
internal sealed class Printing(string directory)
{
    readonly string history = Path.Combine(directory, "print-history.json");
    public List<PrintRecord> Records { get; } = File.Exists(Path.Combine(directory, "print-history.json")) ? Json.Read<List<PrintRecord>>(Path.Combine(directory, "print-history.json")) : [];
    public static List<string> Queues() => PrinterSettings.InstalledPrinters.Cast<string>().Where(x => x.Contains("7180", StringComparison.OrdinalIgnoreCase)).ToList();
    internal Func<Settings, Task> CheckPrinter { get; init; } = ValidatePrinter;
    internal Func<ProcessStartInfo, Task<int>> SubmitProcess { get; init; } = async start => (await Processes.RunAsync(start, TimeSpan.FromMinutes(2))).Exit;
    internal Action<string, List<PrintRecord>> SaveRecords { get; init; } = Json.Save;
    static async Task ValidatePrinter(Settings settings)
    {
        if (settings.PrinterQueue.Length == 0 || settings.QueueBoundIp != settings.PrinterIp)
            throw new PrintFailureException(PrintFailureCode.QueueUnavailable, "请为当前打印机绑定 Windows 打印队列。");
        List<string> queues;
        try { queues = Queues(); }
        catch (Exception ex) { throw new PrintFailureException(PrintFailureCode.PrinterUnavailable, "无法读取 Windows 打印队列。请检查 Windows 打印服务后重新检测。", ex); }
        if (!queues.Contains(settings.PrinterQueue, StringComparer.OrdinalIgnoreCase))
            throw new PrintFailureException(PrintFailureCode.QueueUnavailable, "原有打印队列已不可用，请重新绑定当前打印机的队列。");
        PrinterStatus status;
        try { status = await Ipp.StatusAsync(settings.PrinterIp); }
        catch (Exception ex) { throw new PrintFailureException(PrintFailureCode.PrinterUnavailable, ex.Message, ex); }
        if (!status.AcceptingJobs)
            throw new PrintFailureException(PrintFailureCode.PrinterNotAccepting, "打印机暂不接受任务。请查看打印机面板并解除暂停或处理设备提示，再检测连接。");
    }
    public Task PrintAsync(Settings settings, string path, int copies, string duplex) => PrintInternalAsync(settings, path, copies, duplex, null);
    public Task PrintAsync(PrintJobSnapshot job) => PrintInternalAsync(new Settings { PrinterIp = job.Settings.PrinterIp, PrinterQueue = job.Settings.PrinterQueue, QueueBoundIp = job.Settings.QueueBoundIp }, job.SourcePath, job.Copies, job.Settings.Duplex, job);
    async Task PrintInternalAsync(Settings settings, string path, int copies, string duplex, PrintJobSnapshot? job)
    {
        string printable = job?.Document.Path ?? path;
        var record = new PrintRecord { File = path, Queue = settings.PrinterQueue, Label = "4F_" + Guid.NewGuid().ToString("N") + Path.GetExtension(printable),
            PreparedFile = job?.Document.Path ?? "", BatchId = job?.BatchId, Pages = job?.Pages.Canonical ?? "全部", Copies = copies,
            PrintedPages = job?.PrintedPages, Engine = job?.Document.Engine ?? "", EngineVersion = job?.Document.EngineVersion ?? "" };
        Records.Add(record); bool attempted = false;
        try
        {
            try { SaveRecords(history, Records); }
            catch (Exception ex) { throw new PrintFailureException(PrintFailureCode.LocalStorage, "无法保存本机任务记录，本项未提交。请检查可用空间和目录权限。", ex); }
            if (job == null) PrintFailures.ReadSource(path, () => { PrintBatch.ValidateFile(path); return true; });
            if (job == null && Path.GetExtension(path).ToLowerInvariant() is ".doc" or ".docx") throw new IOException("Word 需要先准备为可打印文档。");
            if (copies is < 1 or > 99 || duplex is not ("simplex" or "duplexlong" or "duplexshort")) throw new ArgumentException("打印参数无效。");
            await CheckPrinter(settings);
            if (job != null)
            {
                var pages = PageSelection.Parse(job.Pages.Canonical, job.Document.PageCount);
                if (pages.Canonical != job.Pages.Canonical || pages.Count != job.Pages.Count) throw new IOException("打印页码快照无效。");
                await DocumentPreparation.VerifyAsync(job);
            }
            var spool = Path.Combine(directory, "PrintJobs"); var staged = Path.Combine(spool, record.Label);
            try { Directory.CreateDirectory(spool); File.Copy(printable, staged, false); }
            catch (FileNotFoundException ex) when (job != null) { throw PrintFailures.Create(PrintFailureCode.PreparedCopyInvalid, path, ex); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { throw PrintFailures.Create(PrintFailureCode.LocalStorage, path, ex); }
            if (job != null && DocumentWorker.Hash(staged) != job.Document.ContentHash) throw PrintFailures.Create(PrintFailureCode.PreparedCopyInvalid, path);
            var start = Processes.StartInfo(Processes.Component("SumatraPDF.exe"), "-print-to", settings.PrinterQueue, "-print-settings", job?.PrintArguments ?? $"{copies}x,{duplex},fit,paper=A4", "-silent", staged);
            attempted = true;
            int exit = await SubmitProcess(start);
            if (exit != 0) throw new IOException($"打印组件退出码 {exit}。");
        }
        catch (Exception ex)
        {
            CrashHandling.Record(ex, "print-submit:" + record.Label);
            record.Status = attempted ? "提交结果需核对。请查看打印队列及实际出纸。"
                : "未能提交：" + (ex is PrintFailureException ? ex.Message : "请检查打印组件或查看诊断后重试。");
            try { SaveRecords(history, Records); }
            catch (Exception saveError) { CrashHandling.Record(saveError, "print-history:" + record.Label); }
            throw new PrintSubmissionException(record.Status, attempted, ex, record.Queue, record.Label);
        }
        record.Status = "已提交到 Windows 打印队列，实际出纸以打印机为准";
        try { SaveRecords(history, Records); }
        catch (Exception ex)
        {
            CrashHandling.Record(ex, "print-history:" + record.Label);
            record.Status = "已提交到 Windows 打印队列，任务记录未保存。请核对打印队列。";
            throw new PrintSubmissionException(record.Status, false, ex, record.Queue, record.Label, submitted: true);
        }
    }
    internal static bool OpenQueue(string? queue)
    {
        try
        {
            if (queue != null && PrinterSettings.InstalledPrinters.Cast<string>().Contains(queue, StringComparer.OrdinalIgnoreCase))
            {
                var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "rundll32.exe"));
                foreach (var arg in new[] { "printui.dll,PrintUIEntry", "/o", "/n", queue }) start.ArgumentList.Add(arg);
                using var process = Process.Start(start);
                if (process != null && (!process.WaitForExit(150) || process.ExitCode == 0)) return true;
            }
        }
        catch (Exception ex) { CrashHandling.Record(ex, "open-print-queue"); }
        return false;
    }
    public void Cancel(PrintRecord record)
    {
        if (!OpenPrinter(record.Queue, out var handle, IntPtr.Zero)) throw new System.ComponentModel.Win32Exception();
        try
        {
            EnumJobs(handle, 0, 9999, 1, IntPtr.Zero, 0, out int needed, out _);
            if (needed == 0) throw new IOException("队列中没有可取消的本次任务，可能已完成出纸。");
            var buffer = Marshal.AllocHGlobal(needed);
            try
            {
                if (!EnumJobs(handle, 0, 9999, 1, buffer, needed, out _, out int count)) throw new System.ComponentModel.Win32Exception();
                int cancelled = 0;
                for (int i = 0; i < count; i++)
                {
                    var job = Marshal.PtrToStructure<JobInfo>(buffer + i * Marshal.SizeOf<JobInfo>());
                    var document = Marshal.PtrToStringUni(job.Document) ?? "";
                    if (!Path.GetFileName(document).Equals(record.Label, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!SetJob(handle, job.Id, 0, IntPtr.Zero, 3)) throw new System.ComponentModel.Win32Exception(); cancelled++;
                }
                if (cancelled == 0) throw new IOException("未找到该任务。仅可取消本程序提交且仍在队列中的任务。");
                record.Status = "已向 Windows 队列提交取消；已经出纸的页面无法撤回"; Json.Save(history, Records);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        finally { ClosePrinter(handle); }
    }
    [StructLayout(LayoutKind.Sequential)] struct JobInfo { public int Id; public IntPtr Printer, Machine, User, Document, DataType, StatusText; public uint Status, Priority, Position, TotalPages, PagesPrinted; public ushort Year, Month, DayOfWeek, Day, Hour, Minute, Second, Milliseconds; }
    [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool OpenPrinter(string name, out IntPtr handle, IntPtr defaults);
    [DllImport("winspool.drv", EntryPoint = "EnumJobsW", SetLastError = true)] static extern bool EnumJobs(IntPtr handle, int first, int count, int level, IntPtr buffer, int size, out int needed, out int returned);
    [DllImport("winspool.drv", EntryPoint = "SetJobW", SetLastError = true)] static extern bool SetJob(IntPtr handle, int id, int level, IntPtr job, int command);
    [DllImport("winspool.drv")] static extern bool ClosePrinter(IntPtr handle);
}
