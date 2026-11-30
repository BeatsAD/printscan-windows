using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using PrintScan.App;

internal static class Program
{
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window, int message, IntPtr parameter, IntPtr data);
    [DllImport("kernel32.dll")] static extern uint SetErrorMode(uint mode);
    static readonly List<string> passed = [];
    static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    static List<JsonElement> Entries(string output) => Directory.GetFiles(Path.Combine(output, "Logs"), "*.log")
        .SelectMany(File.ReadAllLines).Select(line => { using var json = JsonDocument.Parse(line); return json.RootElement.Clone(); }).ToList();

    [STAThread]
    static int Main(string[] args)
    {
        string output = Path.GetFullPath(args[^1]); Directory.CreateDirectory(output);
        if (args[0] == "--fatal-thread")
        {
            // This deliberately crashing test must not wait for an OS debugger dialog.
            SetErrorMode(0x0001 | 0x0002);
            CrashHandling.Install(output, "fatal-thread-fixture", showDialogs: false);
            var thread = new Thread(() => throw new InvalidOperationException("fixture-fatal-thread", new IOException("fixture-inner")));
            thread.Start(); thread.Join(); return 99;
        }
        try
        {
            CheckFatalChild(output);
            CrashHandling.Install(output, "ui-fixture", showDialogs: false);
            ApplicationConfiguration.Initialize();
            CheckUiAndTasks(output);
            CrashHandling.Complete(0);
            File.WriteAllText(Path.Combine(output, "diagnostics-report.json"), JsonSerializer.Serialize(new { result = "passed", checks = passed, hardwareOperations = 0 }, new JsonSerializerOptions { WriteIndented = true }));
            foreach (string check in passed) Console.WriteLine("PASS " + check);
            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(output, "diagnostics-error.txt"), ex.ToString()); Console.Error.WriteLine(ex); return 1;
        }
    }

    static void CheckFatalChild(string output)
    {
        string childOutput = Path.Combine(output, "fatal-child");
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        start.ArgumentList.Add("--fatal-thread"); start.ArgumentList.Add(childOutput);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(20000)) { process.Kill(); throw new TimeoutException("fatal fixture child timed out"); }
        File.WriteAllText(Path.Combine(output, "fatal-child-output.txt"), stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
        Assert(process.ExitCode != 0 && process.ExitCode != 99, "fatal background exception did not terminate child");
        var fatal = Entries(childOutput).Single(e => e.GetProperty("source").GetString() == "AppDomain.UnhandledException");
        Assert(fatal.GetProperty("terminating").GetBoolean() && fatal.GetProperty("exception").GetString()!.Contains("fixture-inner"), "fatal exception/inner stack missing from disk");
        passed.Add("fatal background child writes full exception before terminating");
    }

    static void CheckUiAndTasks(string output)
    {
        using var form = new Form { Text = "Offline crash recovery checks", ClientSize = new Size(480, 260), ShowInTaskbar = false };
        var failure = new Button { Text = "fixture failure", Location = new Point(20, 20) };
        var next = new Button { Text = "fixture next", Location = new Point(140, 20) };
        var choice = new ChoiceField(["flatbed", "feeder"], 0) { Location = new Point(20, 90) };
        form.Controls.AddRange([failure, next, choice]);
        int success = 0, phase = 0; Exception? testError = null;
        failure.Click += (_, _) => throw new InvalidOperationException("fixture-ui-click", new IOException("fixture-ui-inner"));
        next.Click += (_, _) => success++;
        using var timer = new System.Windows.Forms.Timer { Interval = 100 };
        timer.Tick += (_, _) =>
        {
            try
            {
                if (phase++ == 0)
                {
                    // BM_CLICK invokes the real Button WndProc, not the error handler directly.
                    SendMessage(failure.Handle, 0x00f5, IntPtr.Zero, IntPtr.Zero);
                    SendMessage(failure.Handle, 0x00f5, IntPtr.Zero, IntPtr.Zero);
                    next.PerformClick();
                    Assert(success == 1 && !form.IsDisposed, "UI did not remain usable after exception");
                    var errors = Entries(output).Where(e => e.GetProperty("source").GetString() == "Application.ThreadException").ToArray();
                    Assert(errors.Length == 2 && errors.All(e => e.GetProperty("exception").GetString()!.Contains("fixture-ui-inner")), "UI exception hook lost the stack or duplicate occurrence");
                    passed.Add("real UI exceptions are logged and later controls remain usable");
                    typeof(ChoiceField).GetMethod("OpenChoices", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(choice, null);
                    var popup = (ContextMenuStrip)typeof(ChoiceField).GetField("popup", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(choice)!;
                    popup.Items[1].PerformClick();
                    Assert(choice.SelectedIndex == 1 && !popup.Visible && !popup.IsDisposed, "dropdown failed after a recovered UI exception");
                    passed.Add("dropdown selection remains usable after a recovered UI exception");
                    MakeUnobservedTask();
                }
                GC.Collect(); GC.WaitForPendingFinalizers();
                if (Entries(output).Any(e => e.GetProperty("source").GetString() == "TaskScheduler.UnobservedTaskException"))
                {
                    passed.Add("unobserved task faults are logged without ending the UI");
                    timer.Stop(); form.Close();
                }
                else if (phase > 30) throw new TimeoutException("unobserved task callback not delivered");
            }
            catch (Exception ex) { testError = ex; timer.Stop(); form.Close(); }
        };
        form.Shown += (_, _) => timer.Start();
        Application.Run(form);
        if (testError != null) throw new InvalidOperationException("UI crash recovery verification failed", testError);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void MakeUnobservedTask()
    {
        var task = Task.Run(() => throw new IOException("fixture-unobserved-task"));
        while (!task.IsCompleted) Thread.Yield();
    }
}
