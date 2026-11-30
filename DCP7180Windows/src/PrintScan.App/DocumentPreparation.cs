using PrintScan.Core;

namespace PrintScan.App;

internal sealed class DocumentPreparation(string directory)
{
    internal async Task<PreparedDocument> PrepareAsync(string source, CancellationToken cancellation, string? wordExecutable = null)
    {
        var work = Path.Combine(directory, "PrintDocuments", Guid.NewGuid().ToString("N"));
        var requestPath = Path.Combine(work, "request.json");
        try
        {
            Json.Save(requestPath, new DocumentPreparationRequest(source, work, wordExecutable ?? WordSupport.Find(directory), WordSupport.HasInstallation(directory)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw PrintFailures.Create(PrintFailureCode.LocalStorage, source, ex); }
        var executable = Path.ChangeExtension(typeof(DocumentPreparation).Assembly.Location, ".exe");
        var start = Processes.StartInfo(executable, "--prepare-document", requestPath);
        bool word = Path.GetExtension(source).ToLowerInvariant() is ".doc" or ".docx";
        int exit;
        try { exit = (await Processes.RunAsync(start, TimeSpan.FromSeconds(word ? 135 : 30), cancellation)).Exit; }
        catch (TimeoutException ex) { throw PrintFailures.Create(PrintFailureCode.PreparationTimeout, source, ex); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { throw PrintFailures.Create(PrintFailureCode.PreparationInterrupted, source, ex); }
        cancellation.ThrowIfCancellationRequested();
        string resultPath = requestPath + ".result.json";
        DocumentPreparationResult response;
        try { response = Json.Read<DocumentPreparationResult>(resultPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { throw PrintFailures.Create(PrintFailureCode.PreparationInterrupted, source, ex); }
        if (exit != 0 || response.Document == null)
        {
            var code = response.ErrorCode ?? (response.SourceInUse ? PrintFailureCode.SourceInUse : PrintFailureCode.Unknown);
            throw PrintFailures.Create(code, source, new IOException($"准备组件退出码 {exit}。{response.Error}\n工作目录：{work}"));
        }
        return response.Document;
    }
    internal static Task VerifyAsync(PrintJobSnapshot job) => Task.Run(() =>
    {
        if (PrintFailures.ReadSource(job.SourcePath, () => DocumentWorker.Hash(job.SourcePath)) != job.Document.SourceHash)
            throw PrintFailures.Create(PrintFailureCode.SourceChanged, job.SourcePath);
        VerifyCopy(job);
    });
    internal static void VerifyCopy(PrintJobSnapshot job)
    {
        var path = job.Document.Path;
        try
        {
            if (DocumentWorker.Hash(path) == job.Document.ContentHash) return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw PrintFailures.Create(PrintFailureCode.PreparedCopyInvalid, job.SourcePath, ex); }
        throw PrintFailures.Create(PrintFailureCode.PreparedCopyInvalid, job.SourcePath);
    }
    internal static void Preview(PreparedDocument document)
    {
        var start = new System.Diagnostics.ProcessStartInfo(Processes.Component("SumatraPDF.exe")) { UseShellExecute = false };
        start.ArgumentList.Add("-new-window"); start.ArgumentList.Add(document.Path);
        System.Diagnostics.Process.Start(start);
    }
}
