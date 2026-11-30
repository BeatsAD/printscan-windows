using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PrintScan.Core;

public static class Json
{
    public static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
    public static T Read<T>(string path) => JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) ?? throw new IOException("数据文件为空。");
    public static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + ".writing";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        { JsonSerializer.Serialize(stream, value, Options); stream.Flush(true); }
        File.Move(temp, path, true);
    }
}

public sealed record ScanParameters(string Source = "flatbed", string Color = "color", int Resolution = 300, string Format = "pdf", string PaperSize = "A4")
{
    public void Validate()
    {
        if (Source is not ("flatbed" or "feeder") || Color is not ("color" or "gray") || Resolution is not (150 or 300 or 600) || Format is not ("pdf" or "jpeg") || PaperSize is not ("A4" or "device"))
            throw new ArgumentException("扫描参数无效。请选择可用纸张、150/300/600 dpi、彩色或灰度，以及 PDF 或 JPEG。");
    }
}

public sealed class Settings : IJsonOnDeserialized
{
    public string PrinterIp { get; set; } = "";
    public string ScannerId { get; set; } = "";
    public string ScannerName { get; set; } = "";
    public string ScannerBoundIp { get; set; } = "";
    public string? DesktopScannerId { get; set; }
    public string DesktopScannerName { get; set; } = "";
    [JsonIgnore]
    public bool BrotherScannerBound => !string.IsNullOrWhiteSpace(PrinterIp) && !string.IsNullOrWhiteSpace(ScannerId) && ScannerBoundIp == PrinterIp;
    // Older installs already selected a Brother scanner for the desktop.
    [JsonIgnore]
    public string SelectedDesktopScannerId => DesktopScannerId ?? (BrotherScannerBound ? ScannerId : "");
    [JsonIgnore]
    public string SelectedDesktopScannerName => DesktopScannerId == null && BrotherScannerBound ? ScannerName : DesktopScannerName;
    [JsonIgnore]
    public bool HasDesktopScanner => !string.IsNullOrWhiteSpace(SelectedDesktopScannerId);
    [JsonIgnore]
    public ScanParameters DesktopScan => ForDesktopScanner(Scan);
    public ScanParameters ForDesktopScanner(ScanParameters parameters) =>
        parameters with { PaperSize = DesktopScannerId == null ? "A4" : "device" };
    public string PrinterQueue { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? QueueBoundIp { get; set; }
    public string OutputFolder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "扫描文件");
    public string PanelName { get; set; } = "Win-" + Environment.MachineName.Replace(" ", "")[..Math.Min(11, Environment.MachineName.Replace(" ", "").Length)];
    public bool PanelEnabled { get; set; }
    public bool PhoneEnabled { get; set; }
    public bool PhoneAccountPaused { get; set; }
    public bool KeepAwake { get; set; } = true;
    public bool StartAtLogin { get; set; }
    public string PanelFirewallIp { get; set; } = "";
    public string PanelFirewallProgram { get; set; } = "";
    public ScanParameters Scan { get; set; } = new();
    public string ScanDismissedResultId { get; set; } = "";
    public ScanParameters PanelScan { get; set; } = new();
    void IJsonOnDeserialized.OnDeserialized()
    {
        // Old settings can still contain a queue left over from a previous device address.
        if (QueueBoundIp != null && QueueBoundIp != PrinterIp) PrinterQueue = "";
        QueueBoundIp = null;
    }

    public static string ValidateIp(string ip, bool allowLoopback = false)
    {
        var parts = ip.Split('.');
        if (parts.Length != 4 || parts.Any(p => p.Length is < 1 or > 3 || p.Any(c => c is < '0' or > '9') || !byte.TryParse(p, out _)))
            throw new ArgumentException("请输入打印机的 IPv4 地址。");
        var address = IPAddress.Parse(ip);
        if ((!allowLoopback && IPAddress.IsLoopback(address)) || address.Equals(IPAddress.Any) || address.GetAddressBytes()[0] >= 224)
            throw new ArgumentException("请输入有效的局域网打印机地址。");
        return address.ToString();
    }
}

public sealed class ScanRecord
{
    public string Id { get; set; } = "";
    public string Origin { get; set; } = "local";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public ScanParameters Parameters { get; set; } = new();
    public string Status { get; set; } = "accepted";
    public string Message { get; set; } = "已接收";
    public int Pages { get; set; }
    public int Sequence { get; set; } = 1;
    public List<string> Files { get; set; } = [];
    public ScanFailureCode? FailureCode { get; set; }
    [JsonIgnore] public bool Terminal => Status is "succeeded" or "partial" or "failed" or "cancelled" or "interrupted";
    public ScanRecord Copy() => JsonSerializer.Deserialize<ScanRecord>(JsonSerializer.Serialize(this, Json.Options), Json.Options)!;
}

public enum ScanFailureCode { OutputUnavailable, OutputSaveFailed, ScannerBinding, Driver }
public sealed class ScanFailureException(ScanFailureCode code, string message, Exception? inner = null) : IOException(message, inner)
{
    public ScanFailureCode Code { get; } = code;
}
public sealed record ScanResult(List<string> Files, int Pages, string? Error = null, bool Cancelled = false, ScanFailureCode? FailureCode = null);
public interface IScanBackend
{
    Task<ScanResult> ScanAsync(string id, ScanParameters options, string outputFolder, Action<int> pageReceived, CancellationToken token);
}

// One durable admission point for desktop, phone and panel. Nothing is queued to scan later.
public sealed class ScanCoordinator
{
    readonly object gate = new();
    readonly string ledger;
    readonly IScanBackend backend;
    readonly IScanBackend? desktopBackend;
    readonly Action<string, Exception>? reportFailure;
    readonly List<ScanRecord> records;
    CancellationTokenSource? active;
    string? activeId;
    public event Action? Changed;
    public bool Busy { get { lock (gate) return active != null; } }
    public ScanRecord? ActiveRecord { get { lock (gate) return records.FirstOrDefault(x => x.Id == activeId)?.Copy(); } }
    public List<ScanRecord> Records { get { lock (gate) return records.Select(x => x.Copy()).ToList(); } }
    public ScanCoordinator(string ledger, IScanBackend backend, Action<string, Exception>? reportFailure = null, IScanBackend? desktopBackend = null)
    {
        this.ledger = ledger; this.backend = backend; this.reportFailure = reportFailure; this.desktopBackend = desktopBackend;
        records = File.Exists(ledger) ? Json.Read<List<ScanRecord>>(ledger) : [];
        foreach (var record in records.Where(x => !x.Terminal))
        { record.Status = "interrupted"; record.Message = "程序中断。请核对扫描文件和原稿，程序不会自动重新扫描。"; record.Sequence++; }
        Json.Save(ledger, records);
    }
    void Persist() => Json.Save(ledger, records);
    void Update(ScanRecord record, string status, string message, int? pages = null, ScanFailureCode? code = null)
    {
        lock (gate) { record.Status = status; record.Message = message; record.FailureCode = code; if (pages != null) record.Pages = pages.Value; record.Sequence++; Persist(); }
        Changed?.Invoke();
    }
    public void Cancel(string? id = null)
    { lock (gate) if (id == null || activeId == id) active?.Cancel(); }
    public void CancelRemote(string id, ScanParameters parameters)
    {
        parameters.Validate();
        lock (gate)
        {
            if (records.Any(r => r.Id == id)) { if (activeId == id) active?.Cancel(); return; }
            // A cancellation can arrive before the claim response/start continuation.
            // Persist a terminal record so a late or repeated start cannot touch the scanner.
            var record = new ScanRecord { Id = id, Origin = "phone", Parameters = parameters, Status = "cancelled", Message = "扫描已取消。" };
            records.Add(record);
            try { Persist(); } catch { records.Remove(record); throw; }
        }
        Changed?.Invoke();
    }
    public async Task<ScanRecord> StartAsync(string id, string origin, ScanParameters options, string folder, Func<Task> validate)
    {
        options.Validate();
        ScanRecord record; CancellationTokenSource cancellation;
        lock (gate)
        {
            var existing = records.FirstOrDefault(x => x.Id == id);
            if (existing != null) return existing.Copy();
            record = new() { Id = id, Origin = origin, Parameters = options };
            if (active != null)
            {
                record.Status = "failed"; record.Message = "扫描仪忙碌，本次未执行。请完成当前任务后重新发起。";
                records.Add(record); Persist(); return record.Copy();
            }
            records.Add(record);
            try { Persist(); } catch { records.Remove(record); throw; } // Must succeed before touching the physical scanner.
            active = cancellation = new(); activeId = id;
        }
        Changed?.Invoke();
        try
        {
            Update(record, "preparing", "正在检查扫描仪与保存位置…");
            await validate(); cancellation.Token.ThrowIfCancellationRequested();
            Update(record, "scanning", "正在扫描，请勿移动原稿…");
            var selectedBackend = origin is "local" or "phone" ? desktopBackend ?? backend : backend;
            var result = await selectedBackend.ScanAsync(id, options, folder, count => Update(record, "scanning", $"已收到 {count} 页，正在扫描…", count), cancellation.Token);
            lock (gate) record.Files = result.Files;
            var status = result.Error != null || result.Cancelled ? (result.Files.Count > 0 ? "partial" : result.Cancelled ? "cancelled" : "failed") : "succeeded";
            if (status == "succeeded" && (result.Files.Count == 0 || result.Pages < 1)) { status = "failed"; result = result with { Error = "未收到扫描页面。" }; }
            string message = status == "succeeded" ? $"扫描完成，已保存 {result.Pages} 页。"
                : (result.Error ?? (result.Cancelled ? "扫描已取消。" : "未收到扫描页面。"));
            if (status == "partial" && result.FailureCode != ScanFailureCode.OutputSaveFailed) message += " 已保留收到的页面，请核对文件。";
            Update(record, status, message, result.Pages, result.FailureCode);
        }
        catch (OperationCanceledException) { Update(record, "cancelled", "扫描已取消。请核对扫描仪状态。"); }
        catch (Exception ex)
        {
            reportFailure?.Invoke(id, ex);
            string message = ex is ScanFailureException or PrinterConnectionException ? ex.Message : "请核对扫描仪与已收到的页面，或在电脑上查看诊断。";
            Update(record, "failed", (record.Status == "scanning" ? "扫描中断。" : "未开始扫描。") + message, code: (ex as ScanFailureException)?.Code);
        }
        finally { lock (gate) { active = null; activeId = null; cancellation.Dispose(); } Changed?.Invoke(); }
        return record.Copy();
    }
}
