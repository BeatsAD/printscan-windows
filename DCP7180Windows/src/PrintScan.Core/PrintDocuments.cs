namespace PrintScan.Core;

public enum DocumentPreparationState { Queued, Preparing, Ready, Failed }
public enum PrintFailureCode
{
    Unknown, SourceInUse, SourceMissing, SourceAccessDenied, SourceChanged, PreparedCopyInvalid,
    QueueUnavailable, PrinterUnavailable, PrinterNotAccepting, LocalStorage,
    DocumentUnreadable, PasswordRequired, WordSupportRequired, WordSupportMissing, WordConversion,
    PreparationTimeout, PreparationInterrupted, InvalidPageRange
}
public enum PrintFailureStage { Preparation, Preflight, Submission }

public sealed class PrintFailureException(PrintFailureCode code, string message, Exception? inner = null) : IOException(message, inner)
{
    public PrintFailureCode Code { get; } = code;
    public bool IsDeviceFailure => Code is PrintFailureCode.QueueUnavailable or PrintFailureCode.PrinterUnavailable or PrintFailureCode.PrinterNotAccepting;
}
public sealed record PreparedDocument(string Path, int PageCount, string SourceHash, string ContentHash, string Engine, string EngineVersion);
public sealed record PrintBatchSettings(string PrinterIp, string PrinterQueue, string QueueBoundIp, string Duplex);
public sealed record PrintJobSnapshot(Guid BatchId, Guid ItemId, string SourcePath, PreparedDocument Document, PageSelection Pages, int Copies, PrintBatchSettings Settings)
{
    public long PrintedPages => checked(Pages.Count * Copies);
    public string PrintArguments => string.Join(",", new[] { Pages.PrintArgument, $"{Copies}x", Settings.Duplex, "fit", "paper=A4" }.Where(x => x.Length > 0));
}
public sealed record DocumentPreparationRequest(string SourcePath, string WorkingDirectory, string? WordExecutable, bool WordSupportInstalled = false);
public sealed record DocumentPreparationResult(PreparedDocument? Document, string? Error, bool SourceInUse = false, PrintFailureCode? ErrorCode = null);
