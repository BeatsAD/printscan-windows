using System.IO.Compression;
using System.Security.Cryptography;
using PrintScan.Core;

namespace PrintScan.App;

internal sealed record WordSupportManifest(string Version, string SourceSha256, Dictionary<string, string> Files);
internal sealed record WordSupportInstallation(string Executable, string Version, string ExecutableHash);
internal static class WordSupport
{
    internal const string Version = "26.8.3";
    internal const string SourceSha256 = "0e6918c273eabbdbbd800ee0dacbbf130a14c13c2e4cec861b06dd59e015bf94";
    internal const string PackageSha256 = "2AAA3BCA8920DEE7BD186566145360A422EC8E89871368C29333BE1AF15038BB";
    internal static bool HasInstallation(string directory) => File.Exists(Path.Combine(directory, "word-support.json"));
    internal static string? Find(string directory)
    {
        try
        {
            var path = Path.Combine(directory, "word-support.json");
            if (File.Exists(path))
            {
                var saved = Json.Read<WordSupportInstallation>(path);
                if (saved.Version == Version && File.Exists(saved.Executable) && DocumentWorker.Hash(saved.Executable) == saved.ExecutableHash) return saved.Executable;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        foreach (string folder in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
        {
            string path = Path.Combine(folder, "LibreOffice", "program", "soffice.com");
            if (File.Exists(path) && (System.Diagnostics.FileVersionInfo.GetVersionInfo(path).ProductVersion ?? "").StartsWith(Version, StringComparison.Ordinal)) return path;
        }
        return null;
    }
    internal static async Task InstallAsync(string directory, string package, CancellationToken cancellation = default)
    {
        string target = Path.Combine(directory, "WordSupport", Version + "-" + Guid.NewGuid().ToString("N"));
        await Task.Run(() =>
        {
            if (DocumentWorker.Hash(package) != PackageSha256) throw new WordSupportInstallException("此文件与当前版本的 Word 支持包不匹配。请选择配套的完整 ZIP。");
            using var zip = ZipFile.OpenRead(package);
            var entry = zip.GetEntry("manifest.json") ?? throw new IOException("不是有效的 Word 支持包。");
            if (entry.Length > 8 * 1024 * 1024) throw new IOException("支持包清单无效。");
            using var reader = new StreamReader(entry.Open());
            var manifest = System.Text.Json.JsonSerializer.Deserialize<WordSupportManifest>(reader.ReadToEnd(), Json.Options) ?? throw new IOException("支持包清单无效。");
            if (manifest.Version != Version || !manifest.SourceSha256.Equals(SourceSha256, StringComparison.OrdinalIgnoreCase) || manifest.Files.Count is < 1 or > 30000)
                throw new IOException("支持包版本或来源不符合要求，请使用配套的离线支持包。");
            var entries = zip.Entries.Where(x => !x.FullName.EndsWith('/')).ToArray();
            if (entries.Length != manifest.Files.Count + 1 || entries.Sum(x => x.Length) > 4L * 1024 * 1024 * 1024 || entries.Select(x => x.FullName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != entries.Length)
                throw new IOException("支持包文件清单不一致或体积异常。");
            Directory.CreateDirectory(target);
            foreach (var file in entries)
            {
                cancellation.ThrowIfCancellationRequested(); if (file.FullName == "manifest.json") continue;
                string name = file.FullName;
                if (!name.StartsWith("runtime/", StringComparison.Ordinal) || name.Contains('\\') || !manifest.Files.TryGetValue(name, out string? digest)) throw new IOException("支持包含无效路径。");
                string destination = Path.GetFullPath(Path.Combine(target, name.Replace('/', Path.DirectorySeparatorChar)));
                if (!destination.StartsWith(target + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || ((file.ExternalAttributes >> 16) & 0xf000) == 0xa000) throw new IOException("支持包含无效路径。");
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                file.ExtractToFile(destination, false);
                if (!DocumentWorker.Hash(destination).Equals(digest, StringComparison.OrdinalIgnoreCase)) throw new IOException("Word 支持包文件校验失败。");
            }
        }, cancellation);
        await VerifyAndEnableAsync(directory, target, cancellation);
    }
    internal static async Task VerifyAndEnableAsync(string directory, string target, CancellationToken cancellation = default)
    {
        string executable = Path.Combine(target, "runtime", "program", "soffice.com");
        try
        {
            if (!File.Exists(executable)) throw new IOException("支持包缺少文档处理程序。");
            string sample = Path.Combine(target, "安装检查.docx"); CreateSample(sample);
            var result = await new DocumentPreparation(directory).PrepareAsync(sample, cancellation, executable);
            if (result.PageCount != 1) throw new IOException($"自检样例期望 1 页，转换后为 {result.PageCount} 页。");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { throw new WordSupportInstallException("支持包已读取，但文档转换自检未通过，安装未完成。", ex); }
        Json.Save(Path.Combine(directory, "word-support.json"), new WordSupportInstallation(executable, Version, DocumentWorker.Hash(executable)));
    }
    internal static void CreateSample(string path)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        void Write(string name, string content) { using var writer = new StreamWriter(zip.CreateEntry(name).Open()); writer.Write(content); }
        Write("[Content_Types].xml", """
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/></Types>
            """);
        Write("_rels/.rels", """
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>
            """);
        Write("word/document.xml", """
            <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>Word 支持检查 / PrintScan document test</w:t></w:r></w:p><w:sectPr><w:pgSz w:w="11906" w:h="16838"/></w:sectPr></w:body></w:document>
            """);
    }
}
internal sealed class WordSupportInstallException(string message, Exception? inner = null) : IOException(message, inner);
