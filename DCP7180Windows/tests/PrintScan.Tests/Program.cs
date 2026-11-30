using System.Text;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using PrintScan.Core;
using PrintScan.Setup;

int passed = 0;
string evidence = Path.GetFullPath(args.FirstOrDefault() ?? Path.Combine("output", "core-tests-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")));
Directory.CreateDirectory(evidence);
async Task Test(string name, Func<Task> test) { await test(); Console.WriteLine("PASS " + name); passed++; }
void Assert(bool condition, string message = "断言失败") { if (!condition) throw new Exception(message); }
void Throws(Action action) { try { action(); } catch { return; } throw new Exception("应拒绝该输入"); }
byte[] Hex(string s) => Convert.FromHexString(s);

await Test("面板示例报文、原样确认与所有截断边界", () =>
{
    var packet = Hex("02007b30545950453d42523b425554544f4e3d5343414e3b555345523d224d61632d5363616e223b46554e433d46494c453b484f53543d3139382e35312e3130302e38323a35343932353b4150504e554d3d343b50313d303b50323d303b50333d303b50343d303b52454749443d34313739383b5345513d323b");
    Assert(!PanelProtocol.ParseEvent(packet).Renew);
    for (int i = 0; i < packet.Length; i++) { var prefix = packet[..i]; Throws(() => PanelProtocol.ParseEvent(prefix)); }
    var wrong = packet.ToArray(); wrong[2]--; Throws(() => PanelProtocol.ParseEvent(wrong));
    Throws(() => PanelProtocol.ParseEvent([2, 0, 0, 0x30, ..Encoding.ASCII.GetBytes("APPNUM=4;APPNUM=4;\0")]));
    Assert(PanelProtocol.ParseEvent([1, 0, 0, 1, 0]).Renew);
    return Task.CompletedTask;
});
await Test("注册字段与名称注入边界", () =>
{
    Assert(new Settings().PrinterIp.Length == 0, "首次启动需要用户填写设备地址");
    var value = Encoding.ASCII.GetString(PanelProtocol.Registration("Win-Scan", "192.0.2.10"));
    Assert(value == "TYPE=BR;BUTTON=SCAN;USER=\"Win-Scan\";FUNC=FILE;HOST=192.0.2.10:54925;APPNUM=4;DURATION=360;CC=0;");
    foreach (string name in new[] { "", "1234567890123456", "name=bad", "我的电脑", "a\nb", "x\";FUNC=EMAIL" }) Throws(() => PanelProtocol.Registration(name, "192.0.2.10"));
    foreach (string ip in new[] { "０.0.0.1", "127.0.0.1", "1.2.3.999", "1.2.3.4;x", "printer.local" }) Throws(() => Settings.ValidateIp(ip));
    return Task.CompletedTask;
});
await Test("独立 SNMP 向量、请求编号、群组与长度", () =>
{
    var expected = Hex("302602010004067075626c6963a019020101020100020100300e300c06082b060102010101000500");
    Assert(Snmp.Request(1, "1.3.6.1.2.1.1.1.0", null, "public").SequenceEqual(expected));
    var response = expected.ToArray(); response[Array.IndexOf(response, (byte)0xa0)] = 0xa2;
    Snmp.Check(response, 1, "1.3.6.1.2.1.1.1.0", null, "public");
    Throws(() => Snmp.Check(response, 2, "1.3.6.1.2.1.1.1.0", null, "public"));
    Throws(() => Snmp.Check(response, 1, "1.3.6.1.2.1.1.1.0", null));
    for (int i = 0; i < response.Length; i++) { var prefix = response[..i]; Throws(() => Snmp.Check(prefix, 1, "1.3.6.1.2.1.1.1.0", null, "public")); }
    var payload = PanelProtocol.Registration("Win-Scan", "192.0.2.10"); var set = Snmp.Request(42, PanelProtocol.RegisterOid, payload); set[Array.IndexOf(set, (byte)0xa3)] = 0xa2;
    Snmp.Check(set, 42, PanelProtocol.RegisterOid, payload);
    Throws(() => Snmp.Check(set, 42, PanelProtocol.RegisterOid, [1]));
    return Task.CompletedTask;
});
await Test("IPP 截断与型号状态解析", () =>
{
    byte[] data = [2, 0, 0, 0, 0, 0, 0, 1, 4, 0x41, 0, 1, 65, 0, 1, 66, 3];
    Assert(Encoding.ASCII.GetString(Ipp.Parse(data)["A"]) == "B");
    for (int i = 0; i < data.Length; i++) { var prefix = data[..i]; Throws(() => Ipp.Parse(prefix)); }
    data[7] = 2; Throws(() => Ipp.Parse(data)); return Task.CompletedTask;
});
await Test("三入口互斥、重复任务去重、取消确认与页面保留", async () =>
{
    var backend = new BlockingBackend(); var file = Path.Combine(evidence, "ledger.json"); var coordinator = new ScanCoordinator(file, backend);
    var first = coordinator.StartAsync("phone-1", "phone", new(), evidence, () => Task.CompletedTask);
    await backend.Entered.Task;
    var duplicate = await coordinator.StartAsync("phone-1", "phone", new(), evidence, () => Task.CompletedTask);
    var panel = await coordinator.StartAsync("panel-1", "panel", new(), evidence, () => Task.CompletedTask);
    var desktop = await coordinator.StartAsync("local-1", "local", new(), evidence, () => Task.CompletedTask);
    Assert(panel.Status == "failed" && desktop.Status == "failed" && backend.Starts == 1 && !duplicate.Terminal);
    coordinator.Cancel("other-job"); Assert(coordinator.Busy);
    coordinator.Cancel("phone-1"); var result = await first;
    Assert(result.Status == "partial" && result.Pages == 1 && result.Files.Count == 1 && !coordinator.Busy);
    var again = await coordinator.StartAsync("phone-1", "phone", new(), evidence, () => Task.CompletedTask); Assert(again.Terminal && backend.Starts == 1);
});
await Test("重启将未完成任务标记为中断且不重新驱动扫描", () =>
{
    var ledger = Path.Combine(evidence, "restart.json"); Json.Save(ledger, new[] { new ScanRecord { Id = "unfinished", Status = "scanning" } });
    var backend = new BlockingBackend(); var c = new ScanCoordinator(ledger, backend); Assert(c.Records.Single().Status == "interrupted" && backend.Starts == 0); return Task.CompletedTask;
});
await Test("面板 UDP 实收、原样应答、重发去重及仅撤销本机注册", async () =>
{
    string host = "127.0.0.1";
    var config = new Settings { PrinterIp = host, PanelName = "Test-PC", OutputFolder = evidence };
    var backend = new BlockingBackend(); var coordinator = new ScanCoordinator(Path.Combine(evidence, "panel-ledger.json"), backend);
    var registered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var operations = new List<string>();
    var service = new PanelService(coordinator, () => config, () => Task.CompletedTask, listenPort: 0)
    {
        ResolveAddress = _ => host,
        SetRegistration = (ip, oid, payload) =>
        {
            Assert(ip == host && Encoding.ASCII.GetString(payload).Contains("USER=\"Test-PC\";"));
            lock (operations) operations.Add(oid);
            if (oid == PanelProtocol.RegisterOid) registered.TrySetResult(); return Task.CompletedTask;
        }
    };
    await service.StartAsync(); await registered.Task.WaitAsync(TimeSpan.FromSeconds(3));
    using var readyTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
    while (service.LocalAddress == null) await Task.Delay(10, readyTimeout.Token);
    Console.WriteLine("UDP test interface: " + host + ":" + service.BoundPort);
    using var sender = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Parse(host), 0));
    sender.Connect(host, service.BoundPort);
    byte[] packet = [2, 0, 0, 0x30, ..Encoding.ASCII.GetBytes("APPNUM=4;SEQ=1;\0")];
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    await sender.SendAsync(packet); var echo = await sender.ReceiveAsync(timeout.Token); Assert(echo.Buffer.SequenceEqual(packet));
    await backend.Entered.Task.WaitAsync(timeout.Token);
    await sender.SendAsync(packet); var duplicate = await sender.ReceiveAsync(timeout.Token); Assert(duplicate.Buffer.SequenceEqual(packet));
    Assert(backend.Starts == 1);
    coordinator.Cancel();
    while (coordinator.Busy) await Task.Delay(10, timeout.Token);
    await service.StopAsync();
    Assert(!service.Enabled && operations.First() == PanelProtocol.RegisterOid && operations.Last() == PanelProtocol.RemoveOid);
});
await Test("关闭等待在途注册完成，再撤销同一本机条目", async () =>
{
    string host = "127.0.0.1"; var config = new Settings { PrinterIp = host, PanelName = "Race-PC" };
    var c = new ScanCoordinator(Path.Combine(evidence, "panel-race.json"), new BlockingBackend());
    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var order = new List<string>();
    var p = new PanelService(c, () => config, () => Task.CompletedTask, 0)
    {
        ResolveAddress = _ => host,
        SetRegistration = async (ip, oid, payload) => { if (oid == PanelProtocol.RegisterOid) { entered.TrySetResult(); await release.Task; } order.Add(oid); }
    };
    await p.StartAsync(); await entered.Task.WaitAsync(TimeSpan.FromSeconds(3)); var stop = p.StopAsync(); Assert(!stop.IsCompleted); release.TrySetResult();
    await stop.WaitAsync(TimeSpan.FromSeconds(3)); Assert(order.SequenceEqual(new[] { PanelProtocol.RegisterOid, PanelProtocol.RemoveOid }) && !p.Enabled);
});
await Test("面板只在登记确认后就绪，取消等待不伪造成功", async () =>
{
    var config = new Settings { PrinterIp = "127.0.0.1", PanelName = "Pending-PC" };
    var c = new ScanCoordinator(Path.Combine(evidence, "panel-status.json"), new BlockingBackend());
    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var p = new PanelService(c, () => config, () => Task.CompletedTask, 0)
    {
        ResolveAddress = _ => "127.0.0.1",
        SetRegistration = async (ip, oid, payload) => { if (oid == PanelProtocol.RegisterOid) { entered.TrySetResult(); await release.Task; } }
    };
    await p.StartAsync(); await entered.Task.WaitAsync(TimeSpan.FromSeconds(3)); Assert(p.Enabled && !p.Registered);
    using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
    try { await p.WaitForRegistrationAsync(cancelled.Token); throw new Exception("取消等待应中止"); } catch (OperationCanceledException) { }
    Assert(!p.Registered); release.TrySetResult(); Assert(await p.WaitForRegistrationAsync(CancellationToken.None)); Assert(p.Registered);
    await p.StopAsync(); Assert(!p.Registered && !p.Enabled);
});
await Test("面板登记失败保留原因且不能显示已就绪，重开重置首轮结果", async () =>
{
    var config = new Settings { PrinterIp = "127.0.0.1", PanelName = "Retry-PC" }; bool reject = true;
    Exception? reported = null;
    var c = new ScanCoordinator(Path.Combine(evidence, "panel-failed-status.json"), new BlockingBackend());
    var p = new PanelService(c, () => config, () => Task.CompletedTask, 0)
    {
        ResolveAddress = _ => "127.0.0.1",
        SetRegistration = (ip, oid, payload) => oid == PanelProtocol.RegisterOid && reject ? Task.FromException(new IOException("test registration failure")) : Task.CompletedTask,
        ReportFailure = (_, exception) => reported = exception
    };
    await p.StartAsync();
    Assert(!await p.WaitForRegistrationAsync(CancellationToken.None));
    Assert(!p.Registered && p.LastError == "未收到打印机的面板登记确认。请核对设备网络和面板设置。");
    Assert(reported?.Message == "test registration failure");
    await p.StopAsync(); reject = false; await p.StartAsync(); Assert(await p.WaitForRegistrationAsync(CancellationToken.None)); Assert(p.Registered && p.LastError == null); await p.StopAsync();
});
await Test("持久化失败时禁止物理扫描", async () =>
{
    var file = Path.Combine(evidence, "storage.json"); var b = new BlockingBackend(); var c = new ScanCoordinator(file, b);
    Directory.CreateDirectory(file + ".writing");
    try { await c.StartAsync("blocked", "local", new(), evidence, () => Task.CompletedTask); throw new Exception("应失败"); } catch (UnauthorizedAccessException) { } catch (IOException) { }
    Assert(b.Starts == 0 && !c.Busy);
});
await Test("扫描参数白名单与 PDF 对象索引", () =>
{
    Throws(() => new ScanParameters(Resolution: 1200).Validate()); Throws(() => new ScanParameters(Source: "unknown").Validate());
    var jpeg = args.Length > 1 ? File.ReadAllBytes(args[1]) : new byte[] { 255, 216, 255, 217 };
    var path = Path.Combine(evidence, "two-pages.pdf"); JpegPdf.Save(path, [new(jpeg, 400, 600), new(jpeg, 400, 600)]);
    var pdf = Encoding.Latin1.GetString(File.ReadAllBytes(path)); Assert(pdf.Contains("/Count 2"));
    var index = pdf.LastIndexOf("startxref\n", StringComparison.Ordinal); long offset = long.Parse(pdf[(index + 10)..].Split('\n')[0]); Assert(pdf[(int)offset..].StartsWith("xref\n"));
    return Task.CompletedTask;
});
await Test("安装到自选中文路径，覆盖安装保留用户文件", () =>
{
    var chosen = Path.Combine(evidence, "自选 安装位置", "打印与扫描");
    Assert(InstallFiles.NormalizeTarget("  " + chosen + Path.DirectorySeparatorChar + "  ") == chosen);
    Directory.CreateDirectory(chosen); File.WriteAllText(Path.Combine(chosen, "用户文件.txt"), "keep");
    var files = new Dictionary<string, byte[]> { ["PrintScan.exe"] = Encoding.UTF8.GetBytes("version 1"), ["Components/使用说明.txt"] = Encoding.UTF8.GetBytes("打印与扫描") };
    using (var payload = InstallerPayload(files)) InstallFiles.ExtractAndVerify(payload, chosen);
    Assert(File.ReadAllText(Path.Combine(chosen, "PrintScan.exe")) == "version 1");
    Assert(File.ReadAllText(Path.Combine(chosen, "Components", "使用说明.txt")) == "打印与扫描");
    files["PrintScan.exe"] = Encoding.UTF8.GetBytes("version 2");
    using (var payload = InstallerPayload(files)) InstallFiles.ExtractAndVerify(payload, chosen);
    Assert(File.ReadAllText(Path.Combine(chosen, "PrintScan.exe")) == "version 2");
    Assert(File.ReadAllText(Path.Combine(chosen, "用户文件.txt")) == "keep");
    return Task.CompletedTask;
});
await Test("安装路径拒绝空值、相对路径、磁盘根和文件", () =>
{
    foreach (var invalid in new[] { "", "relative-folder", Path.GetPathRoot(evidence)! }) Throws(() => InstallFiles.NormalizeTarget(invalid));
    var file = Path.Combine(evidence, "not-a-folder.txt"); File.WriteAllText(file, "keep");
    Throws(() => InstallFiles.NormalizeTarget(file)); Assert(File.ReadAllText(file) == "keep");
    return Task.CompletedTask;
});
await Test("安装拒绝越界 ZIP、越界清单和损坏文件", () =>
{
    var target = Path.Combine(evidence, "installer-invalid");
    foreach (var entry in new[] { "../escape.txt", "..\\escape.txt", Path.Combine(evidence, "absolute-escape.txt") })
    {
        using var payload = InstallerPayload(new() { [entry] = [1, 2, 3] });
        Throws(() => InstallFiles.ExtractAndVerify(payload, target));
    }
    Assert(!File.Exists(Path.Combine(evidence, "escape.txt")) && !File.Exists(Path.Combine(evidence, "absolute-escape.txt")));
    var outside = Path.Combine(evidence, "outside-manifest.txt"); File.WriteAllText(outside, "outside");
    var files = new Dictionary<string, byte[]> { ["PrintScan.exe"] = [1, 2, 3] };
    using (var payload = InstallerPayload(files, new() { ["../outside-manifest.txt"] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(outside))) }))
        Throws(() => InstallFiles.ExtractAndVerify(payload, target));
    using (var payload = InstallerPayload(files, new() { ["PrintScan.exe"] = new string('0', 64) }))
        Throws(() => InstallFiles.ExtractAndVerify(payload, target));
    return Task.CompletedTask;
});
await Test("原生安装后的文件校验绑定可信清单并保留额外用户文件", () =>
{
    var target = Path.Combine(evidence, "native-verify");
    using (var payload = InstallerPayload(new() { ["PrintScan.exe"] = [1, 2, 3], ["Components/使用说明.txt"] = [4, 5] }))
        InstallFiles.ExtractAndVerify(payload, target);
    var manifest = Path.Combine(target, "manifest-sha256.json");
    var digest = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(manifest)));
    File.WriteAllText(Path.Combine(target, "用户文件.txt"), "keep");
    InstallFiles.VerifyExisting(target, digest);
    Assert(File.ReadAllText(Path.Combine(target, "用户文件.txt")) == "keep");
    File.WriteAllBytes(Path.Combine(target, "PrintScan.exe"), [9, 9, 9]);
    Throws(() => InstallFiles.VerifyExisting(target, digest));
    var forged = new Dictionary<string, string> { ["PrintScan.exe"] = Convert.ToHexString(SHA256.HashData([9, 9, 9])) };
    File.WriteAllText(manifest, JsonSerializer.Serialize(forged));
    Throws(() => InstallFiles.VerifyExisting(target, digest));
    return Task.CompletedTask;
});
await Test("原生校验拒绝空清单、无效摘要和清单越界", () =>
{
    var target = Path.Combine(evidence, "native-verify-invalid"); Directory.CreateDirectory(target);
    var manifest = Path.Combine(target, "manifest-sha256.json");
    File.WriteAllText(manifest, "{}");
    Throws(() => InstallFiles.VerifyExisting(target));
    Throws(() => InstallFiles.VerifyExisting(target, ""));
    File.WriteAllText(manifest, JsonSerializer.Serialize(new Dictionary<string, string> { ["../outside-manifest.txt"] = new string('0', 64) }));
    Throws(() => InstallFiles.VerifyExisting(target));
    File.WriteAllText(manifest, JsonSerializer.Serialize(new Dictionary<string, string> { ["file.txt"] = "not-a-hash" }));
    Throws(() => InstallFiles.VerifyExisting(target));
    return Task.CompletedTask;
});
await Test("崩溃日志保存嵌套异常、堆栈与诊断上下文并立即落盘", () =>
{
    var log = new PrintScan.App.CrashLog(Path.Combine(evidence, "diagnostics"), "fixture");
    log.SetContext("page:扫描");
    Exception captured;
    try
    {
        try { throw new IOException("inner-fixture"); }
        catch (Exception inner) { throw new InvalidOperationException("外层测试异常", inner); }
    }
    catch (Exception error) { captured = error; }
    string? path = log.WriteException(captured, "fixture-nested");
    Assert(path != null && File.Exists(path));
    using var record = JsonDocument.Parse(File.ReadAllText(path!)); var item = record.RootElement;
    Assert(item.GetProperty("exception").GetString()!.Contains("inner-fixture") && item.GetProperty("exception").GetString()!.Contains(" at "));
    Assert(item.GetProperty("exceptionType").GetString() == typeof(InvalidOperationException).FullName);
    Assert(item.GetProperty("context").GetString() == "page:扫描" && !item.GetProperty("terminating").GetBoolean());
    Assert(item.GetProperty("processId").GetInt32() == Environment.ProcessId && item.GetProperty("version").GetString()!.Length > 0);
    Assert(item.GetProperty("timestamp").GetDateTimeOffset() <= DateTimeOffset.Now);
    return Task.CompletedTask;
});
await Test("并发异常日志不交错、不覆盖既有记录", async () =>
{
    var log = new PrintScan.App.CrashLog(Path.Combine(evidence, "concurrent-diagnostics"), "fixture");
    var paths = await Task.WhenAll(Enumerable.Range(0, 32).Select(i => Task.Run(() => log.WriteException(new IOException("fixture-" + i), "parallel-" + i))));
    Assert(paths.All(p => p != null) && paths.Distinct().Count() == 1);
    var sources = File.ReadAllLines(paths[0]!).Select(line => { using var record = JsonDocument.Parse(line); return record.RootElement.GetProperty("source").GetString(); }).ToArray();
    Assert(sources.Length == 32 && sources.Distinct().Count() == 32);
});
await Test("日志目录不可写时回退，两处不可写也不覆盖原异常", () =>
{
    string blocked = Path.Combine(evidence, "blocked-log-directory"); File.WriteAllText(blocked, "fixture-file");
    var log = new PrintScan.App.CrashLog(blocked, "fixture"); var error = new IOException("original-fixture");
    string? fallback = log.WriteException(error, "fallback");
    Assert(fallback != null && File.Exists(fallback) && !fallback.StartsWith(blocked));
    using (var locked = new FileStream(fallback!, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        Assert(log.WriteException(error, "both-blocked") == null);
    using var record = JsonDocument.Parse(File.ReadAllLines(fallback!)[0]);
    Assert(record.RootElement.GetProperty("message").GetString() == "original-fixture");
    Json.Save(Path.Combine(evidence, "diagnostics-fallback.json"), new { fallback, originalErrorRetained = true });
    return Task.CompletedTask;
});

await Test("面板离线启动保持接收，网络恢复后原监听自动登记", async () =>
{
    bool online = false; int validations = 0, registrations = 0;
    Exception? reported = null;
    var config = new Settings { PrinterIp = "127.0.0.1", PanelName = "Offline-PC", PanelEnabled = true };
    var backend = new BlockingBackend();
    var c = new ScanCoordinator(Path.Combine(evidence, "panel-offline.json"), backend);
    var registered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var service = new PanelService(c, () => config, () =>
    {
        Interlocked.Increment(ref validations);
        return online ? Task.CompletedTask : Task.FromException(new IOException("fixture: network offline"));
    }, 0)
    {
        ResolveAddress = _ => "127.0.0.1",
        SetRegistration = (_, oid, _) => { if (oid == PanelProtocol.RegisterOid) { registrations++; registered.TrySetResult(); } return Task.CompletedTask; },
        ReportFailure = (_, exception) => reported = exception
    };
    try
    {
        await service.StartAsync(); int port = service.BoundPort;
        Assert(!await service.WaitForRegistrationAsync(CancellationToken.None));
        Assert(service.Enabled && !service.Registered && service.LastError != null && registrations == 0);
        Assert(reported?.Message == "fixture: network offline");
        online = true; service.Refresh();
        await registered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!service.Registered) await Task.Delay(10, timeout.Token);
        Assert(service.Enabled && service.BoundPort == port && service.LastError == null && validations >= 2 && backend.Starts == 0);
    }
    finally { await service.StopAsync(); }
    Assert(!service.Enabled && !service.Registered);
});
await Test("面板首轮路由失败可在同次开启中恢复", async () =>
{
    bool online = false;
    var config = new Settings { PrinterIp = "127.0.0.1", PanelName = "Route-PC" };
    var c = new ScanCoordinator(Path.Combine(evidence, "panel-route-offline.json"), new BlockingBackend());
    var service = new PanelService(c, () => config, () => Task.CompletedTask, 0)
    {
        ResolveAddress = _ => online ? "127.0.0.1" : throw new IOException("fixture: no route"),
        SetRegistration = (_, _, _) => Task.CompletedTask
    };
    try
    {
        await service.StartAsync();
        Assert(!await service.WaitForRegistrationAsync(CancellationToken.None) && service.Enabled);
        online = true; service.Refresh();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!service.Registered) await Task.Delay(10, timeout.Token);
        Assert(service.LastError == null);
    }
    finally { await service.StopAsync(); }
});

await Test("远程取消先到时持久化终态，延迟启动与重启均不扫描", async () =>
{
    var ledger = Path.Combine(evidence, "cancel-before-claim.json"); var backend = new BlockingBackend();
    var c = new ScanCoordinator(ledger, backend); var options = new ScanParameters();
    c.CancelRemote("cancel-first", options); c.CancelRemote("cancel-first", options);
    var result = await c.StartAsync("cancel-first", "phone", options, evidence, () => Task.CompletedTask);
    Assert(result.Status == "cancelled" && !c.Busy && backend.Starts == 0 && c.Records.Count == 1);
    var recovered = new ScanCoordinator(ledger, backend);
    var repeated = await recovered.StartAsync("cancel-first", "phone", options, evidence, () => Task.CompletedTask);
    Assert(repeated.Status == "cancelled" && backend.Starts == 0);
});
await Test("取消未执行的远程任务不影响另一项本地扫描", async () =>
{
    var backend = new BlockingBackend(); var c = new ScanCoordinator(Path.Combine(evidence, "cancel-other.json"), backend);
    var active = c.StartAsync("local-active", "local", new(), evidence, () => Task.CompletedTask);
    await backend.Entered.Task;
    c.CancelRemote("phone-not-started", new());
    Assert(c.Busy && c.ActiveRecord!.Id == "local-active" && backend.Starts == 1);
    c.Cancel("local-active"); await active;
});
await Test("远程取消记录写入失败时不保留内存假终态", () =>
{
    var ledger = Path.Combine(evidence, "cancel-storage-failed.json"); var backend = new BlockingBackend();
    var c = new ScanCoordinator(ledger, backend); Directory.CreateDirectory(ledger + ".writing");
    Throws(() => c.CancelRemote("not-recorded", new()));
    Assert(c.Records.Count == 0 && !c.Busy && backend.Starts == 0); return Task.CompletedTask;
});

await Test("多文件批量打印顺序、停止、恢复与防重复提交", () => PrintBatchTests.Run(Path.Combine(evidence, "print-batch")));
Console.WriteLine($"{passed} integration groups passed. Evidence: {evidence}");

static MemoryStream InstallerPayload(Dictionary<string, byte[]> files, Dictionary<string, string>? manifest = null)
{
    var stream = new MemoryStream();
    using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
    {
        foreach (var file in files) { using var output = zip.CreateEntry(file.Key).Open(); output.Write(file.Value); }
        using var hashes = zip.CreateEntry("manifest-sha256.json").Open();
        hashes.Write(JsonSerializer.SerializeToUtf8Bytes(manifest ?? files.ToDictionary(file => file.Key, file => Convert.ToHexString(SHA256.HashData(file.Value)))));
    }
    stream.Position = 0; return stream;
}

sealed class BlockingBackend : IScanBackend
{
    public int Starts;
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public async Task<ScanResult> ScanAsync(string id, ScanParameters options, string outputFolder, Action<int> pageReceived, CancellationToken token)
    {
        Interlocked.Increment(ref Starts); pageReceived(1); Entered.TrySetResult();
        try { await Task.Delay(Timeout.Infinite, token); } catch (OperationCanceledException) { }
        var path = Path.Combine(outputFolder, "received-page.jpg"); File.WriteAllBytes(path, [255, 216, 255, 217]);
        return new([path], 1, Cancelled: true);
    }
}
