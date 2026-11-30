using System.Drawing.Imaging;
using System.Security.Cryptography;
using PrintScan.Core;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Exceptions;

namespace PrintScan.App;

internal static class DocumentWorker
{
    internal static string Hash(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
    internal static async Task<PreparedDocument> Prepare(DocumentPreparationRequest request, CancellationToken cancellation = default)
    {
        if (!PrintBatch.Supported(request.SourcePath)) throw new ArgumentException("请选择 Word、PDF、JPEG、PNG 或 TIFF 文件。");
        Directory.CreateDirectory(request.WorkingDirectory);
        string extension = Path.GetExtension(request.SourcePath).ToLowerInvariant();
        string copy = Path.Combine(request.WorkingDirectory, "source" + extension);
        string hash = PrintFailures.ReadSource(request.SourcePath, () => Hash(request.SourcePath));
        using (var input = PrintFailures.ReadSource(request.SourcePath, () => File.OpenRead(request.SourcePath)))
        {
            try { using var output = File.Open(copy, FileMode.CreateNew); input.CopyTo(output); }
            catch (IOException ex) when (PrintFailures.IsSharingConflict(ex)) { throw PrintFailures.Create(PrintFailureCode.SourceInUse, request.SourcePath, ex); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { throw PrintFailures.Create(PrintFailureCode.LocalStorage, request.SourcePath, ex); }
        }
        if (Hash(copy) != hash || PrintFailures.ReadSource(request.SourcePath, () => Hash(request.SourcePath)) != hash)
            throw PrintFailures.Create(PrintFailureCode.SourceChanged, request.SourcePath);
        string engine = "原格式", version = "1", prepared = copy;
        if (extension is ".doc" or ".docx")
        {
            string executable = request.WordExecutable ?? throw PrintFailures.Create(request.WordSupportInstalled ? PrintFailureCode.WordSupportMissing : PrintFailureCode.WordSupportRequired, request.SourcePath);
            if (!File.Exists(executable)) throw PrintFailures.Create(PrintFailureCode.WordSupportMissing, request.SourcePath);
            string profile = Path.Combine(request.WorkingDirectory, "profile"); Directory.CreateDirectory(profile);
            // A private profile also keeps this worker out of an interactive LibreOffice instance.
            File.WriteAllText(Path.Combine(profile, "registrymodifications.xcu"), """
                <?xml version="1.0" encoding="UTF-8"?>
                <oor:items xmlns:oor="http://openoffice.org/2001/registry">
                <item oor:path="/org.openoffice.Office.Common/Security/Scripting"><prop oor:name="MacroSecurityLevel" oor:op="fuse"><value>3</value></prop></item>
                <item oor:path="/org.openoffice.Office.Writer/Content/Update"><prop oor:name="Link" oor:op="fuse"><value>2</value></prop><prop oor:name="Field" oor:op="fuse"><value>false</value></prop></item>
                </oor:items>
                """);
            var start = Processes.StartInfo(executable, "-env:UserInstallation=" + new Uri(profile + Path.DirectorySeparatorChar).AbsoluteUri,
                "--headless", "--norestore", "--convert-to", "pdf:writer_pdf_Export", "--outdir", request.WorkingDirectory, copy);
            start.Environment["SAL_DISABLESKIA"] = "1"; start.Environment["SAL_DISABLE_OPENCL"] = "1";
            (int Exit, string Output, string Error) result;
            try { result = await Processes.RunAsync(start, TimeSpan.FromSeconds(120), cancellation); }
            catch (TimeoutException ex) { throw PrintFailures.Create(PrintFailureCode.PreparationTimeout, request.SourcePath, ex); }
            catch (System.ComponentModel.Win32Exception ex) { throw PrintFailures.Create(PrintFailureCode.WordSupportMissing, request.SourcePath, ex); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { throw PrintFailures.Create(PrintFailureCode.PreparationInterrupted, request.SourcePath, ex); }
            Json.Save(Path.Combine(request.WorkingDirectory, "conversion-result.json"), new { exit = result.Exit, output = Diagnostic(result.Output), error = Diagnostic(result.Error) });
            prepared = Path.Combine(request.WorkingDirectory, "source.pdf");
            if (result.Exit != 0 || !File.Exists(prepared) || new FileInfo(prepared).Length == 0)
            {
                var code = result.Exit < 0 ? PrintFailureCode.PreparationInterrupted : PrintFailureCode.WordConversion;
                throw PrintFailures.Create(code, request.SourcePath, new IOException($"转换组件退出码 {result.Exit}。详见 conversion-result.json。"));
            }
            extension = ".pdf"; engine = "LibreOffice";
            version = System.Diagnostics.FileVersionInfo.GetVersionInfo(executable).ProductVersion ?? "未知";
        }
        cancellation.ThrowIfCancellationRequested();
        int pages = ReadPageCount(request.SourcePath, prepared, extension, engine == "LibreOffice");
        if (PrintFailures.ReadSource(request.SourcePath, () => Hash(request.SourcePath)) != hash)
            throw PrintFailures.Create(PrintFailureCode.SourceChanged, request.SourcePath);
        return new(prepared, pages, hash, Hash(prepared), engine, version);
    }
    static int ReadPageCount(string source, string prepared, string extension, bool convertedWord)
    {
        try
        {
            int pages = CountPages(prepared, extension);
            if (pages < 1) throw new IOException("文档中没有可打印页面。");
            return pages;
        }
        catch (PdfDocumentEncryptedException ex) when (!convertedWord)
        { throw PrintFailures.Create(PrintFailureCode.PasswordRequired, source, ex); }
        catch (Exception ex)
        { throw PrintFailures.Create(convertedWord ? PrintFailureCode.WordConversion : PrintFailureCode.DocumentUnreadable, source, ex); }
    }
    static int CountPages(string prepared, string extension)
    {
        if (extension == ".pdf")
        {
            using var pdf = PdfDocument.Open(prepared); return pdf.NumberOfPages;
        }
        else
        {
            using var image = Image.FromFile(prepared);
            int pages = extension is ".tif" or ".tiff" ? image.GetFrameCount(FrameDimension.Page) : 1;
            for (int i = 0; i < pages; i++)
            {
                if (pages > 1) image.SelectActiveFrame(FrameDimension.Page, i);
                if (image.Width < 1 || image.Height < 1) throw new IOException("图片页面尺寸无效。");
                // TIFF frame selection validates its page directory without drawing
                // every full-resolution page into a second bitmap just to count it.
                if (extension is not (".tif" or ".tiff")) { using var bitmap = new Bitmap(image); _ = bitmap.GetPixel(0, 0); }
            }
            return pages;
        }
    }
    static string Diagnostic(string value)
    {
        value = value.Replace("\0", "");
        return value.Length <= 8192 ? value : value[..4096] + "\n…\n" + value[^4096..];
    }
    public static int Run(string requestFile)
    {
        var resultPath = requestFile + ".result.json";
        try
        {
            var request = Json.Read<DocumentPreparationRequest>(requestFile);
            var document = Prepare(request).GetAwaiter().GetResult();
            Json.Save(resultPath, new DocumentPreparationResult(document, null)); return 0;
        }
        catch (PrintFailureException ex)
        {
            CrashHandling.Record(ex, "document-preparation:" + ex.Code);
            Json.Save(resultPath, new DocumentPreparationResult(null, ex.InnerException?.Message ?? ex.Message, ex.Code == PrintFailureCode.SourceInUse, ex.Code));
            return 1;
        }
        catch (Exception ex)
        {
            CrashHandling.Record(ex, "document-preparation");
            var code = ex is IOException or UnauthorizedAccessException ? PrintFailureCode.LocalStorage : PrintFailureCode.Unknown;
            Json.Save(resultPath, new DocumentPreparationResult(null, ex.Message, ErrorCode: code)); return 1;
        }
    }
}
