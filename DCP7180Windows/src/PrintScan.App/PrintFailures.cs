using PrintScan.Core;

namespace PrintScan.App;

internal static class PrintFailures
{
    internal static PrintFailureException Create(PrintFailureCode code, string path, Exception? inner = null) => new(code, code switch
    {
        PrintFailureCode.SourceInUse => Path.GetExtension(path).ToLowerInvariant() is ".doc" or ".docx"
            ? "请切换到 Word、WPS 或其他打开此文档的程序，保存并关闭文档，再点击“重新准备”。"
            : "请关闭正在打开或预览此文件的窗口，再点击“重新准备”。",
        PrintFailureCode.SourceMissing => "找不到这份文件，可能已移动或改名。请添加现有文件，再移出旧行。",
        PrintFailureCode.SourceAccessDenied => "无法读取这份文件。请检查读取权限，或把文件复制到可读取的文件夹后重新添加。",
        PrintFailureCode.SourceChanged => "文件内容已更改。请重新准备，再核对页数和页码范围。",
        PrintFailureCode.PreparedCopyInvalid => "准备结果已失效。请重新准备，再核对页码。",
        PrintFailureCode.LocalStorage => "无法写入应用工作目录。请检查本机可用空间和目录权限后重试。",
        PrintFailureCode.DocumentUnreadable => $"无法读取这份 {(Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase) ? "PDF" : "图片")} 的内容。请用原应用打开并另存，再添加新文件。",
        PrintFailureCode.PasswordRequired => "此 PDF 需要密码才能读取。请在原应用解锁，导出可打印的副本后重新添加。",
        PrintFailureCode.WordSupportRequired => "需要安装 Word 支持。请选择当前版本配套的完整离线包。",
        PrintFailureCode.WordSupportMissing => "Word 支持组件缺失或无法使用。请用配套的完整离线包修复。",
        PrintFailureCode.WordConversion => "这份 Word 文档无法转为打印用的 PDF。请在 Word 或 WPS 中打开，导出 PDF 后添加。",
        PrintFailureCode.PreparationTimeout => "准备此文件超时。请重新准备。若再次超时，请查看诊断。",
        PrintFailureCode.PreparationInterrupted => "文档准备组件中断。请重新准备。若再次失败，请查看诊断。",
        _ => "无法完成此文件的准备或校验。请重新准备，或查看诊断。"
    }, inner);

    internal static T ReadSource<T>(string path, Func<T> read)
    {
        try { return read(); }
        catch (IOException ex) when (IsSharingConflict(ex))
        { throw Create(PrintFailureCode.SourceInUse, path, ex); }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        { throw Create(PrintFailureCode.SourceMissing, path, ex); }
        catch (UnauthorizedAccessException ex) { throw Create(PrintFailureCode.SourceAccessDenied, path, ex); }
    }
    internal static bool IsSharingConflict(IOException ex) => ex.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021);
}
