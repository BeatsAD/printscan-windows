using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace PrintScan.App;

// One append-only UTF-8 JSON-lines file per process. Logging must never throw
// back into an exception handler, and every record is flushed before returning.
internal sealed class CrashLog
{
    readonly object gate = new();
    readonly string[] directories;
    readonly string role;
    readonly string session = Guid.NewGuid().ToString("N");
    readonly string fileName;
    readonly string version = typeof(CrashLog).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
    readonly JsonSerializerOptions json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    string? lastPath;
    string context = "startup";

    public CrashLog(string dataDirectory, string role)
    {
        this.role = role;
        directories = [Path.Combine(dataDirectory, "Logs"), Path.Combine(Path.GetTempPath(), "PrintScan", "Logs")];
        fileName = $"crash-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Environment.ProcessId}-{session[..8]}.log";
    }

    public string DirectoryPath => Path.GetDirectoryName(Volatile.Read(ref lastPath)) ?? directories[0];
    public void SetContext(string value) => Volatile.Write(ref context, value);
    public string? WriteException(Exception error, string source, bool terminating = false) => Write(source, error.Message, error, terminating);
    public string? WriteEvent(string source, string message) => Write(source, message, null, false);

    string? Write(string source, string message, Exception? error, bool terminating)
    {
        try
        {
            var record = new
            {
                timestamp = DateTimeOffset.Now, session, role, source,
                level = terminating ? "fatal" : error == null ? "info" : "error",
                terminating, message, exceptionType = error?.GetType().FullName,
                hResult = error == null ? null : $"0x{error.HResult:X8}", exception = error?.ToString(),
                context = Volatile.Read(ref context), version,
                runtime = RuntimeInformation.FrameworkDescription, os = RuntimeInformation.OSDescription,
                architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                processId = Environment.ProcessId, threadId = Environment.CurrentManagedThreadId
            };
            byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(record, json) + "\n");
            lock (gate)
            {
                foreach (string directory in directories)
                {
                    try
                    {
                        Directory.CreateDirectory(directory);
                        string path = Path.Combine(directory, fileName);
                        using var file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                        file.Write(bytes); file.Flush(flushToDisk: true);
                        Volatile.Write(ref lastPath, path);
                        return path;
                    }
                    catch { /* Try the temporary directory if the data directory is unavailable. */ }
                }
            }
        }
        catch { /* An exception report must not cause another unhandled exception. */ }
        return null;
    }
}
