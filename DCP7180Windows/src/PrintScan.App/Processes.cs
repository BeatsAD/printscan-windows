using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PrintScan.App;
internal static class Processes
{
    public static ProcessStartInfo StartInfo(string file, params string[] args)
    {
        var start = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        return start;
    }
    public static async Task<(int Exit, string Output, string Error)> RunAsync(ProcessStartInfo start, TimeSpan timeout, CancellationToken cancellation = default)
    {
        using var process = Process.Start(start) ?? throw new IOException("无法启动组件。");
        using var job = new ChildJob(process);
        var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellation); timer.CancelAfter(timeout);
        try { await process.WaitForExitAsync(timer.Token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(true); await process.WaitForExitAsync();
            cancellation.ThrowIfCancellationRequested();
            throw new TimeoutException("组件响应超时，请检查文档、驱动或设备连接。");
        }
        return (process.ExitCode, await output, await error);
    }
    public static string Component(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Components", name);
        return File.Exists(path) ? path : throw new FileNotFoundException($"缺少 {name}，请重新安装完整程序。");
    }
    public static void Open(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
}

// Child processes stop if their owning desktop process terminates unexpectedly.
internal sealed class ChildJob : IDisposable
{
    readonly SafeFileHandle handle;
    public ChildJob(Process child)
    {
        handle = CreateJobObject(IntPtr.Zero, null);
        if (handle.IsInvalid) throw new System.ComponentModel.Win32Exception();
        var info = new Extended { Basic = new Basic { LimitFlags = 0x2000 } };
        if (!SetInformationJobObject(handle, 9, ref info, (uint)Marshal.SizeOf<Extended>()) || !AssignProcessToJobObject(handle, child.Handle))
        { handle.Dispose(); if (!child.HasExited) child.Kill(true); throw new IOException("无法为辅助进程建立退出保护。"); }
    }
    public void Dispose() => handle.Dispose();
    [StructLayout(LayoutKind.Sequential)] struct Basic { public long ProcessTime, JobTime; public uint LimitFlags; public nuint Minimum, Maximum; public uint Active; public nuint Affinity; public uint Priority, Scheduling; }
    [StructLayout(LayoutKind.Sequential)] struct Io { public ulong ReadOperation, WriteOperation, OtherOperation, ReadTransfer, WriteTransfer, OtherTransfer; }
    [StructLayout(LayoutKind.Sequential)] struct Extended { public Basic Basic; public Io Io; public nuint ProcessMemory, JobMemory, PeakProcess, PeakJob; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, ref Extended info, uint size);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
}
