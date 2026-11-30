namespace PrintScan.Core;

public enum PrintItemState { Pending, Invalid, Submitting, Submitted, Failed, Uncertain }
public enum PrintPageRangeMode { All, Single, Custom }

public sealed class PrintBatchItem(string path, Func<bool>? isRunning = null)
{
    public Guid Id { get; } = Guid.NewGuid();
    public string Path { get; } = path;
    bool selected = true;
    int copies = 1;
    string rangeText = "全部";
    public bool Selected { get => selected; set { if (isRunning?.Invoke() == true) throw new InvalidOperationException("提交期间不能更改勾选。"); selected = value; } }
    public int Copies { get => copies; set { Editable(); if (value is < 1 or > 99) throw new ArgumentException("份数须为 1–99 的整数。"); copies = value; } }
    public PrintPageRangeMode RangeMode { get; private set; } = PrintPageRangeMode.All;
    public string RangeText
    {
        get => rangeText;
        set
        {
            Editable(); rangeText = value;
            string text = value.Trim();
            RangeMode = text is "" or "全部" ? PrintPageRangeMode.All :
                int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _) ? PrintPageRangeMode.Single : PrintPageRangeMode.Custom;
        }
    }
    internal void SetPageRange(PrintPageRangeMode mode, string canonical) { Editable(); rangeText = canonical; RangeMode = mode; }
    public DocumentPreparationState Preparation { get; internal set; }
    public PreparedDocument? Document { get; internal set; }
    public int PreparationGeneration { get; internal set; }
    public string? PreparationError { get; internal set; }
    public bool SourceInUse => FailureCode == PrintFailureCode.SourceInUse;
    public PrintFailureCode? FailureCode { get; internal set; }
    public PrintFailureStage? FailureStage { get; internal set; }
    public bool HasFailure => FailureStage != null || Preparation == DocumentPreparationState.Failed;
    public string? ReviewQueue { get; internal set; }
    public string? ReviewLabel { get; internal set; }
    public PrintItemState State { get; internal set; }
    public string? Error { get; internal set; }
    public string Status => State is PrintItemState.Pending or PrintItemState.Invalid or PrintItemState.Failed && FailureCode is
        PrintFailureCode.SourceInUse or PrintFailureCode.SourceChanged or PrintFailureCode.PreparedCopyInvalid
        ? FailureCode switch
        {
            PrintFailureCode.SourceInUse => "文件被占用",
            PrintFailureCode.SourceChanged => "文件已更改",
            _ => "准备结果失效"
        }
        : State != PrintItemState.Pending ? State switch
    {
        PrintItemState.Invalid => "需处理", PrintItemState.Submitting => "正在提交",
        PrintItemState.Submitted => "已提交", PrintItemState.Failed => "未提交",
        PrintItemState.Uncertain => "需核对队列", _ => "待提交"
    } : Preparation switch
    {
        DocumentPreparationState.Queued => "待准备",
        DocumentPreparationState.Preparing => "准备中",
        DocumentPreparationState.Failed => "准备失败",
        _ => "待打印"
    };
    public bool Pending => State is PrintItemState.Pending or PrintItemState.Invalid;
    public bool CanEdit => isRunning?.Invoke() != true && Pending;
    void Editable() { if (!CanEdit) throw new InvalidOperationException("本次提交参数已锁定。"); }
    internal void Submitted() { State = PrintItemState.Submitted; selected = false; }
    internal void ClearFailure()
    {
        Error = null; PreparationError = null; FailureCode = null; FailureStage = null;
        ReviewQueue = null; ReviewLabel = null;
    }
    public string? ValidationError
    {
        get
        {
            if (!Pending) return Error;
            if (Preparation != DocumentPreparationState.Ready || Document == null) return PreparationError ?? "文件仍在准备中。";
            try { PageSelection.Parse(rangeText, Document.PageCount); return null; }
            catch (ArgumentException ex) { return ex.Message; }
        }
    }
}

public sealed class PrintSubmissionException(string message, bool uncertain, Exception? inner = null,
    string? queue = null, string? label = null, bool submitted = false) : IOException(message, inner)
{
    public bool Uncertain { get; } = uncertain;
    public bool Submitted { get; } = submitted;
    public string? Queue { get; } = queue;
    public string? Label { get; } = label;
}

// Only the current selection lives here. The existing system queue and per-file history
// own submitted jobs; this list is never persisted or automatically replayed.
public sealed class PrintBatch
{
    readonly List<PrintBatchItem> items = [];
    public IReadOnlyList<PrintBatchItem> Items => items.AsReadOnly();
    public bool IsRunning { get; private set; }
    public bool StopRequested { get; private set; }
    public PrintBatchItem? Current => items.FirstOrDefault(x => x.State == PrintItemState.Submitting);
    public int PendingCount => items.Count(x => x.Pending && x.Selected);
    public int SubmittedCount => items.Count(x => x.State == PrintItemState.Submitted);
    public string Message { get; private set; } = "";
    public string? Error { get; private set; }
    public PrintFailureCode? DeviceFailure { get; private set; }
    public event Action? Changed;

    public int Add(IEnumerable<string> paths)
    {
        if (IsRunning) return 0;
        int added = 0, invalid = 0;
        foreach (var source in paths)
        {
            try
            {
                string path = System.IO.Path.GetFullPath(source);
                if (!items.Any(x => StringComparer.OrdinalIgnoreCase.Equals(x.Path, path))) { items.Add(new(path, () => IsRunning)); added++; }
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { invalid++; }
        }
        if (added > 0 || invalid > 0)
        {
            if (DeviceFailure == null) { Message = invalid > 0 ? $"已跳过 {invalid} 个无效路径。" : ""; Error = null; }
            Changed?.Invoke();
        }
        return added;
    }
    public void Remove(IEnumerable<string> paths)
    {
        if (IsRunning) return;
        var selected = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        items.RemoveAll(x => selected.Contains(x.Path)); Notify();
    }
    public void Stop()
    {
        if (!IsRunning || StopRequested) return;
        StopRequested = true; Message = "正在停止后续提交，当前文件仍会核对提交结果…"; Changed?.Invoke();
    }
    public static void ValidateFile(string path)
    {
        if (!Supported(path)) throw new IOException("请选择 Word、PDF、JPEG、PNG 或 TIFF 文件。");
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
    }
    public static bool Supported(string path) => new[] { ".pdf", ".doc", ".docx", ".jpg", ".jpeg", ".png", ".tif", ".tiff" }.Contains(System.IO.Path.GetExtension(path).ToLowerInvariant());
    public void Notify() { if (!IsRunning && DeviceFailure == null) { Message = ""; Error = null; } Changed?.Invoke(); }
    public void ClearDeviceFailure() { if (!IsRunning) { DeviceFailure = null; Notify(); } }
    public void ReportDeviceFailure(Exception error, PrintBatchSettings settings)
    {
        if (IsRunning) return;
        SetDeviceFailure(error, settings);
        Changed?.Invoke();
    }
    public void ApplyPageRange(Guid itemId, PrintPageRangeMode mode, string text, int preparationGeneration)
    {
        var item = items.FirstOrDefault(x => x.Id == itemId) ?? throw new InvalidOperationException("文件已移出列表，请重新选择。");
        if (!item.CanEdit || item.Preparation != DocumentPreparationState.Ready || item.Document == null || item.PreparationGeneration != preparationGeneration)
            throw new InvalidOperationException("文件状态已变化，请取消后重新设置页码。");
        if (!Enum.IsDefined(mode)) throw new ArgumentException("页码选择方式无效。");
        if (mode != PrintPageRangeMode.All && string.IsNullOrWhiteSpace(text)) throw new ArgumentException("请选择有效的页码范围。");
        var pages = PageSelection.Parse(mode == PrintPageRangeMode.All ? "全部" : text, item.Document.PageCount);
        if (mode != PrintPageRangeMode.All && pages.Canonical == "全部") throw new ArgumentException("请选择具体页码，或使用全部页。");
        if (mode == PrintPageRangeMode.Single && pages.Count != 1) throw new ArgumentException("指定单页只能选择一页。");
        item.SetPageRange(mode, pages.Canonical);
        if (item.FailureCode == PrintFailureCode.InvalidPageRange) { item.State = PrintItemState.Pending; item.ClearFailure(); }
    }
    public void ResetAfterReview(PrintBatchItem item)
    {
        if (IsRunning || !items.Contains(item) || item.State is not (PrintItemState.Failed or PrintItemState.Uncertain)) return;
        item.State = PrintItemState.Pending; item.Document = null; item.Preparation = DocumentPreparationState.Queued;
        item.ClearFailure();
        item.PreparationGeneration++; item.Selected = true; Notify();
    }
    public int BeginPreparation(PrintBatchItem item)
    {
        if (IsRunning || !items.Contains(item) || !item.Pending) return -1;
        item.State = PrintItemState.Pending; item.ClearFailure();
        item.Preparation = DocumentPreparationState.Preparing; item.Document = null;
        int generation = ++item.PreparationGeneration; Notify(); return generation;
    }
    public void CompletePreparation(PrintBatchItem item, int generation, PreparedDocument? document, string? error, PrintFailureCode? code = null)
    {
        if (!items.Contains(item) || generation != item.PreparationGeneration || !item.Pending) return;
        item.ClearFailure(); item.Document = document; item.PreparationError = error;
        item.Preparation = document == null ? DocumentPreparationState.Failed : DocumentPreparationState.Ready;
        item.State = PrintItemState.Pending;
        if (document == null) { item.FailureCode = code ?? PrintFailureCode.Unknown; item.FailureStage = PrintFailureStage.Preparation; }
        else if (item.ValidationError is { } rangeError)
        {
            item.State = PrintItemState.Invalid; item.Error = rangeError;
            item.FailureCode = PrintFailureCode.InvalidPageRange; item.FailureStage = PrintFailureStage.Preflight;
        }
        Changed?.Invoke();
    }
    public long? SelectedPageTotal
    {
        get
        {
            var selected = items.Where(x => x.Selected && x.Pending).ToArray();
            if (selected.Any(x => x.ValidationError != null)) return null;
            return selected.Aggregate(0L, (sum, x) => checked(sum + PageSelection.Parse(x.RangeText, x.Document!.PageCount).Count * x.Copies));
        }
    }
    public async Task RunPreparedAsync(PrintBatchSettings settings, Func<PrintJobSnapshot, Task> validate, Func<PrintJobSnapshot, Task> submit, Func<Task>? checkQueue = null)
    {
        if (IsRunning || PendingCount == 0) return;
        IsRunning = true; StopRequested = false; Error = null; DeviceFailure = null; Message = "正在检查所选文件…"; Changed?.Invoke();
        try
        {
            var selected = items.Where(x => x.Selected).ToArray();
            var batchId = Guid.NewGuid(); var jobs = new List<(PrintBatchItem Item, PrintJobSnapshot Job)>();
            foreach (var item in selected)
            {
                if (!item.Pending || item.Preparation != DocumentPreparationState.Ready) continue;
                try
                {
                    if (item.ValidationError is { } error) throw new PrintFailureException(PrintFailureCode.InvalidPageRange, error);
                    var job = new PrintJobSnapshot(batchId, item.Id, item.Path, item.Document!, PageSelection.Parse(item.RangeText, item.Document!.PageCount), item.Copies, settings);
                    await validate(job); item.State = PrintItemState.Pending; item.ClearFailure(); jobs.Add((item, job));
                }
                catch (Exception ex)
                {
                    item.State = PrintItemState.Invalid; item.Error = ex.Message;
                    item.FailureCode = (ex as PrintFailureException)?.Code ?? PrintFailureCode.Unknown;
                    item.FailureStage = PrintFailureStage.Preflight;
                }
            }
            if (jobs.Count != selected.Length)
            {
                Error = Message = $"有 {selected.Length - jobs.Count} 个文件需处理。请查看对应行，或取消勾选后打印其余文件。";
                return;
            }
            if (!StopRequested && checkQueue != null)
            {
                try { await checkQueue(); }
                catch (Exception ex) { SetDeviceFailure(ex, settings); return; }
            }
            for (int i = 0; i < jobs.Count && !StopRequested; i++)
            {
                var (item, job) = jobs[i]; item.State = PrintItemState.Submitting;
                Message = $"正在提交 {i + 1}/{jobs.Count}：{System.IO.Path.GetFileName(item.Path)}"; Changed?.Invoke();
                if (StopRequested) { item.State = PrintItemState.Pending; break; }
                try { await submit(job); item.Submitted(); }
                catch (Exception ex)
                {
                    var submission = ex as PrintSubmissionException;
                    var failure = submission?.InnerException as PrintFailureException;
                    if (submission is { Uncertain: false, Submitted: false } && failure?.IsDeviceFailure == true)
                    {
                        item.State = PrintItemState.Pending;
                        SetDeviceFailure(failure, settings);
                        break;
                    }
                    if (submission?.Submitted == true) item.Submitted();
                    else item.State = submission is { Uncertain: false } ? PrintItemState.Failed : PrintItemState.Uncertain;
                    item.FailureCode = failure?.Code ?? PrintFailureCode.Unknown;
                    item.FailureStage = PrintFailureStage.Submission;
                    item.ReviewQueue = submission?.Queue;
                    item.ReviewLabel = submission?.Label;
                    item.Error = ex.Message; Error = Message = $"已暂停后续提交：{System.IO.Path.GetFileName(item.Path)}。{ex.Message}"; break;
                }
                Changed?.Invoke();
            }
            if (Error == null) Message = StopRequested ? $"已停止后续提交；待提交 {PendingCount} 个。" : "本次文件已提交到打印队列，实际出纸以打印机为准。";
        }
        finally { IsRunning = false; Changed?.Invoke(); }
    }
    void SetDeviceFailure(Exception error, PrintBatchSettings settings)
    {
        DeviceFailure = (error as PrintFailureException)?.Code ?? PrintFailureCode.PrinterUnavailable;
        string queue = string.IsNullOrWhiteSpace(settings.PrinterQueue) ? "未选择队列" : settings.PrinterQueue;
        Error = Message = $"打印队列：{queue} · 已提交 {SubmittedCount} 项。{error.Message}";
    }
    public async Task RunAsync(Func<string, Task> submit)
    {
        if (IsRunning || PendingCount == 0) return;
        IsRunning = true; StopRequested = false; Error = null; Message = "正在检查待打印文件…"; Changed?.Invoke();
            var pending = items.Where(x => x.Pending && x.Selected).ToArray();
        try
        {
            foreach (var item in pending)
            {
                try { ValidateFile(item.Path); item.State = PrintItemState.Pending; item.Error = null; }
                catch (Exception ex) { item.State = PrintItemState.Invalid; item.Error = ex.Message; }
            }
            if (pending.Any(x => x.State == PrintItemState.Invalid))
            { Error = Message = "有文件不可用，请修正或移出列表后再提交。"; return; }
            foreach (var item in pending)
            {
                if (StopRequested) break;
                item.State = PrintItemState.Submitting;
                Message = $"正在提交 {items.IndexOf(item) + 1}/{items.Count}：{System.IO.Path.GetFileName(item.Path)}"; Changed?.Invoke();
                // A stop can be requested by the UI before the submit callback starts.
                if (StopRequested) { item.State = PrintItemState.Pending; break; }
                try { await submit(item.Path); item.State = PrintItemState.Submitted; }
                catch (Exception ex)
                {
                    item.State = ex is PrintSubmissionException { Uncertain: false } ? PrintItemState.Failed : PrintItemState.Uncertain;
                    item.Error = ex.Message;
                    Error = Message = $"已暂停后续提交：{System.IO.Path.GetFileName(item.Path)}。{ex.Message}";
                    break;
                }
                Changed?.Invoke();
            }
            if (Error == null) Message = StopRequested ? $"已停止后续提交；已提交 {SubmittedCount} 个，待提交 {PendingCount} 个。" : "本次文件已提交到打印队列，实际出纸以打印机为准。";
        }
        finally { IsRunning = false; Changed?.Invoke(); }
    }
}
