using System.Collections;
using System.Net;
using System.Reflection;
using System.Text.Json;
using PrintScan.Core;
using WiaBackend = PrintScan.App.WiaBackend;

internal static partial class Program
{
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly Assembly App = Assembly.Load("PrintScan");
    static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
    static object? Invoke(object target, string method, params object?[] args) => target.GetType().GetMethod(method, Instance)!.Invoke(target, args);
    static void Set(object target, string name, object value) => target.GetType().GetField(name, Instance)!.SetValue(target, value);
    static IEnumerable<Control> Descendants(Control root)
    { foreach (Control child in root.Controls) { yield return child; foreach (var nested in Descendants(child)) yield return nested; } }

    [STAThread]
    static int Main(string[] args)
    {
        bool phonePrintOnly = args[0] == "--phone-print-only";
        string output = Path.GetFullPath(args[^1]); Directory.CreateDirectory(output);
        try
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (args[0] == "--tailscale-account-only")
            {
                CheckTailscaleAccountRow(Path.Combine(output, "account-ui"));
                SynchronizationContext.SetSynchronizationContext(null);
                CheckTailscaleAccountProtocol().GetAwaiter().GetResult();
                Json.Save(Path.Combine(output, "tailscale-account-report.json"), new { passed = 2, liveAccountOperations = 0 });
                return 0;
            }
            if (args[0] == "--phone-recovery-only")
            {
                CheckPhonePairingStability(Path.Combine(output, "pairing"));
                SynchronizationContext.SetSynchronizationContext(null);
                CheckPhoneReconnect().GetAwaiter().GetResult();
                CheckPhoneRevoke(Path.Combine(output, "revoke")).GetAwaiter().GetResult();
                Json.Save(Path.Combine(output, "phone-recovery-report.json"), new { passed = 3, hardwareOperations = 0 });
                return 0;
            }
            if (phonePrintOnly)
            {
                CheckPrintBatch(Path.Combine(output, "batch"));
                CheckPhoneConnectionLayout(Path.Combine(output, "phone"));
                Json.Save(Path.Combine(output, "phone-print-report.json"), new { passed = 2, scope = "phone connection layout and print batch", hardwareOperations = 0 });
                return 0;
            }
            CheckPanelPreference(Path.Combine(output, "panel"));
            CheckScanStorage(Path.Combine(output, "scan-storage"));
            CheckUx(Path.Combine(output, "ux"));
            CheckPrintBatch(Path.Combine(output, "batch"));
            SynchronizationContext.SetSynchronizationContext(null);
            CheckRemoteSync(Path.Combine(output, "remote")).GetAwaiter().GetResult();
            Json.Save(Path.Combine(output, "recovery-report.json"), new { passed = 6, hardwareOperations = 0 });
            return 0;
        }
        catch (Exception ex) { File.WriteAllText(Path.Combine(output, "recovery-error.txt"), ex.ToString()); Console.Error.WriteLine(ex); return 1; }
    }
    static void CheckPanelPreference(string folder)
    {
        // Loopback is rejected by the real permission check before COM/network access.
        // The form remains in its existing offline preview mode and is never shown.
        Directory.CreateDirectory(folder); string path = Path.Combine(folder, "settings.json");
        Json.Save(path, new Settings { PrinterIp = "127.0.0.1", PanelEnabled = true, OutputFolder = folder });
        var type = App.GetType("PrintScan.App.MainForm", true)!;
        using var form = (Form)Activator.CreateInstance(type, Instance, null, [false, folder], null)!;
        try
        {
            ((Task)Invoke(form, "StartPanel", (object?)null)!).GetAwaiter().GetResult();
            Assert(Json.Read<Settings>(path).PanelEnabled, "temporary permission/profile failure erased enabled preference");
            using var page = (Control)Invoke(form, "PanelPage")!;
            Invoke(page, "RefreshView");
            var toggle = Descendants(page).Single(c => c.GetType().Name == "ToggleSwitch");
            Assert((bool)toggle.GetType().GetProperty("Checked")!.GetValue(toggle)!, "enabled preference missing from toggle");
            ((Task)Invoke(form, "StopPanel")!).GetAwaiter().GetResult();
            Invoke(page, "RefreshView");
            Assert(!Json.Read<Settings>(path).PanelEnabled && !(bool)toggle.GetType().GetProperty("Checked")!.GetValue(toggle)!, "explicit stop did not persist disabled preference");
            Console.WriteLine("PASS panel preference survives unavailable permissions and explicit stop still works");
        }
        finally { ((Task)Invoke(form, "Quit")!).GetAwaiter().GetResult(); }
    }
    static async Task CheckRemoteSync(string folder)
    {
        Directory.CreateDirectory(folder); string ledger = Path.Combine(folder, "ledger.json");
        Json.Save(ledger, new[] {
            new ScanRecord { Id = "rejected-record", Origin = "phone", Status = "failed", Sequence = 4, Message = @"Access denied: C:\local-only\scan.jpg" },
            new ScanRecord { Id = "later-result", Origin = "phone", Status = "succeeded", Sequence = 7, Pages = 500,
                Files = Enumerable.Range(1, 500).Select(i => Path.Combine(folder, $"扫描_20261117_090000_abcdef_{i:D3}.jpg")).ToList() }
        });
        var backend = new ForbiddenBackend(); var coordinator = new ScanCoordinator(ledger, backend);
        using var handler = new FixtureHandler(); using var client = new HttpClient(handler);
        var type = App.GetType("PrintScan.App.RemoteAgent", true)!;
        var remoteSettings = new Settings();
        var agent = Activator.CreateInstance(type, Instance, null, [coordinator, (Func<Settings>)(() => remoteSettings), (Func<Task>)(() => Task.CompletedTask), folder, client], null)!;
        Set(agent, "baseUrl", "http://127.0.0.1:1"); Set(agent, "admin", "fixture-token");
        await (Task)Invoke(agent, "SyncState", CancellationToken.None)!;
        Assert(handler.Ready == false && handler.DeviceMessage.Contains("选择 WIA 扫描仪"), "the phone reported ready without a desktop scanner");
        Assert(handler.LaterResults == 1 && handler.LargeBytes > 32768, "a rejected earlier event blocked the large result");
        Assert(((ICollection)type.GetProperty("Phones")!.GetValue(agent)!).Count == 1, "failed result blocked pairing refresh");
        handler.RejectFirst = false;
        remoteSettings.DesktopScannerId = "generic-wia-id";
        remoteSettings.DesktopScannerName = "USB Test Scanner";
        await (Task)Invoke(agent, "SyncState", CancellationToken.None)!;
        Assert(handler.Ready == true && handler.DeviceMessage.Contains("USB Test Scanner") && !handler.DeviceMessage.Contains("generic-wia-id"),
            "a desktop scanner without a Brother binding did not make the phone ready");
        Assert(handler.FirstResults == 2 && handler.LaterResults == 1, "failed event was not retried independently or a successful event was replayed");
        Assert(backend.Starts == 0, "state sync touched physical scanner");
        Console.WriteLine("PASS failed result retries independently; 500 JPEG files and paired phones still sync");
    }
    static void CheckScanStorage(string folder)
    {
        Directory.CreateDirectory(folder);
        var blocked = Path.Combine(folder, "blocked-output"); File.WriteAllText(blocked, "fixture");
        var backend = new ForbiddenBackend();
        var coordinator = new ScanCoordinator(Path.Combine(folder, "ledger.json"), backend);
        var refused = coordinator.StartAsync("preflight", "local", new(), blocked, () =>
        {
            WiaBackend.CheckOutputFolder(blocked);
            return Task.CompletedTask;
        }).GetAwaiter().GetResult();
        Assert(refused.FailureCode == ScanFailureCode.OutputUnavailable && refused.Message.StartsWith("未开始扫描") && backend.Starts == 0,
            "unwritable output did not stop before scanner admission");
        var retained = Path.Combine(folder, "page-0001.jpg"); File.WriteAllText(retained, "scan page fixture");
        var result = WiaBackend.SavePages("partial", new(Format: "jpeg"), blocked, [retained]);
        Assert(result.FailureCode == ScanFailureCode.OutputSaveFailed && result.Files.SequenceEqual([retained]) && File.Exists(retained) &&
            result.Error!.Contains("已保留 1 页") && !result.Error.Contains(folder), "post-scan write failure lost a page or exposed a local path");
        Console.WriteLine("PASS scan preflight prevents hardware access, and save failure preserves received pages with a path-free message.");
    }
    sealed class ForbiddenBackend : IScanBackend
    {
        public int Starts;
        public Task<ScanResult> ScanAsync(string id, ScanParameters options, string folder, Action<int> progress, CancellationToken token)
        { Starts++; throw new Exception("hardware access forbidden in recovery tests"); }
    }
    sealed class FixtureHandler : HttpMessageHandler
    {
        public bool RejectFirst = true;
        public int FirstResults, LaterResults, LargeBytes;
        public bool? Ready;
        public string DeviceMessage = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path == "/control/state")
            {
                using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                Ready = document.RootElement.GetProperty("ready").GetBoolean();
                DeviceMessage = document.RootElement.GetProperty("message").GetString()!;
            }
            if (path == "/control/jobs/rejected-record/events")
            {
                FirstResults++;
                using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                Assert(document.RootElement.GetProperty("message").GetString()?.Contains("local-only") == false, "legacy diagnostic leaked to phone");
                if (RejectFirst) return Reply(HttpStatusCode.BadRequest, "{}");
            }
            if (path == "/control/jobs/later-result/events")
            {
                LaterResults++; var bytes = await request.Content!.ReadAsByteArrayAsync(token); LargeBytes = bytes.Length;
                using var document = JsonDocument.Parse(bytes);
                Assert(document.RootElement.GetProperty("files").GetArrayLength() == 500, "result lost JPEG files");
            }
            return Reply(HttpStatusCode.OK, path switch {
                "/control/pairings" => "[]",
                "/control/sessions" => "[{\"id\":\"phone\",\"name\":\"fixture phone\"}]",
                _ => "{}"
            });
        }
        static HttpResponseMessage Reply(HttpStatusCode status, string json) => new(status) { Content = new StringContent(json) };
    }
}
