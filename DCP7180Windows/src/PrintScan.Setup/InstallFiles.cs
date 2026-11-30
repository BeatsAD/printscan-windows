using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace PrintScan.Setup;

internal readonly record struct InstallProgress(int Percent, string Message);

internal static class InstallFiles
{
    public static string NormalizeTarget(string value)
    {
        value = Environment.ExpandEnvironmentVariables(value.Trim());
        if (value.Length == 0 || !Path.IsPathFullyQualified(value)) throw new IOException("请选择完整的安装路径。");
        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
        if (target.Equals(Path.TrimEndingDirectorySeparator(Path.GetPathRoot(target)!), StringComparison.OrdinalIgnoreCase))
            throw new IOException("请选择磁盘中的文件夹，不要直接选择磁盘根目录。");
        if (File.Exists(target)) throw new IOException("该路径是文件，请选择文件夹。");
        return target;
    }

    public static void ExtractAndVerify(Stream payload, string destination, IProgress<InstallProgress>? progress = null)
    {
        var target = NormalizeTarget(destination);
        using var zip = new ZipArchive(payload, ZipArchiveMode.Read, leaveOpen: true);
        var total = Math.Max(1, zip.Entries.Sum(entry => entry.Length));
        long extracted = 0;
        Directory.CreateDirectory(target);
        progress?.Report(new(0, "正在安装程序…"));
        foreach (var entry in zip.Entries)
        {
            var path = ContainedPath(target, entry.FullName);
            if (entry.Name.Length == 0) { Directory.CreateDirectory(path); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var input = entry.Open())
            using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None)) input.CopyTo(output);
            extracted += entry.Length;
            progress?.Report(new((int)(extracted * 70 / total), "正在安装程序…"));
        }
        VerifyExisting(target, progress: progress);
    }

    // The native installer supplies its pinned manifest digest after extraction.
    // Running this from the self-contained app also exercises the bundled runtime.
    public static void VerifyExisting(string destination, string? expectedManifestSha256 = null, IProgress<InstallProgress>? progress = null)
    {
        var target = NormalizeTarget(destination);
        var manifestBytes = File.ReadAllBytes(Path.Combine(target, "manifest-sha256.json"));
        if (expectedManifestSha256 != null && (expectedManifestSha256.Length != 64 || !expectedManifestSha256.All(Uri.IsHexDigit) ||
            !Convert.ToHexString(SHA256.HashData(manifestBytes)).Equals(expectedManifestSha256, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("安装包校验清单不匹配，请重新下载安装包。");
        var manifest = JsonSerializer.Deserialize<Dictionary<string, string>>(manifestBytes);
        if (manifest == null || manifest.Count == 0) throw new IOException("安装包校验清单无效。");
        int verified = 0;
        foreach (var item in manifest)
        {
            if (item.Value == null || item.Value.Length != 64 || !item.Value.All(Uri.IsHexDigit)) throw new IOException("安装包文件摘要无效。");
            using var file = File.OpenRead(ContainedPath(target, item.Key));
            if (!Convert.ToHexString(SHA256.HashData(file)).Equals(item.Value, StringComparison.OrdinalIgnoreCase))
                throw new IOException("文件校验失败，请重新下载安装包。");
            progress?.Report(new(70 + ++verified * 25 / Math.Max(1, manifest.Count), "正在校验文件…"));
        }
    }

    static string ContainedPath(string target, string name)
    {
        // Treat both ZIP path separators alike, including in cross-platform verification.
        name = name.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        var path = Path.GetFullPath(Path.Combine(target, name));
        if (!path.StartsWith(target + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("安装包包含无效路径。");
        return path;
    }
}
