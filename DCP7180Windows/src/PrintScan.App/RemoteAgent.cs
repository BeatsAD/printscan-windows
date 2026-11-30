using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using PrintScan.Core;

namespace PrintScan.App;
internal sealed record Pairing(string Id, string Name, string Status, long Expires)
{ public override string ToString() => Name; }
internal sealed record Phone(string Id, string Name);
internal sealed record BridgeJob(string Id, ScanParameters Parameters);
internal sealed record Command(string Kind, BridgeJob Job);
internal sealed record Ticket(string TicketValue, long Expires);
internal sealed partial class RemoteAgent
{
    readonly ScanCoordinator coordinator;
    readonly Func<Settings> settings;
    readonly Func<Task> validate;
    readonly string directory;
    readonly SemaphoreSlim lifecycle = new(1, 1);
    readonly SemaphoreSlim refreshLock = new(1, 1);
    readonly SemaphoreSlim ticketLock = new(1, 1);
    readonly SemaphoreSlim linkWake = new(0, 1);
    readonly PhoneReconnect reconnect = new();
    readonly HttpClient client;
    readonly HttpClient publicClient = new(new HttpClientHandler { AllowAutoRedirect = false }) { MaxResponseContentBufferSize = 4096 };
    Process? bridge; ChildJob? bridgeJob;
    CancellationTokenSource? lifetime;
    string? baseUrl, admin;
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> reported = new();
    public string? PairingUrl { get; private set; }
    public DateTimeOffset? PairingExpires { get; private set; }
    public string? PublicUrl { get; private set; }
    public string? ConnectionUrl { get; private set; }
    public string ConnectionAction { get; private set; } = "登录账号";
    public string Message { get; private set; } = "开启手机网页后，用手机相机扫码配对。";
    public bool IsStarting { get; private set; }
    public string? LastError { get; private set; }
    public bool LinkHealthy { get; private set; }
    public bool NeedsUserAction { get; private set; }
    public const string LinkWarning = "电脑暂时无法验证固定网址，正在自动检测。";
    bool connected;
    public bool Running => connected && lifetime != null;
    public void CancelStart() => lifetime?.Cancel();
    public List<Pairing> Pending { get; private set; } = [];
    public List<Phone> Phones { get; private set; } = [];
    public event Action? Changed;
    public RemoteAgent(ScanCoordinator coordinator, Func<Settings> settings, Func<Task> validate, string directory, HttpClient? client = null)
    {
        this.coordinator = coordinator; this.settings = settings; this.validate = validate; this.directory = directory;
        this.client = client ?? new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(32) };
    }
    void State(string value) { Message = value; Changed?.Invoke(); }
    async Task<JsonElement> Request(string path, object? body = null, CancellationToken token = default)
    {
        var url = baseUrl ?? throw new IOException("网页服务未开启。");
        using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, url + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", admin);
        if (body != null) request.Content = JsonContent.Create(body, options: Json.Options);
        using var response = await client.SendAsync(request, token); response.EnsureSuccessStatusCode();
        if (response.StatusCode == System.Net.HttpStatusCode.NoContent) return default;
        return JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(token));
    }
    public Task RestoreAsync(bool wake = false, bool manual = false)
    {
        if (accountOperation != null) return Task.CompletedTask;
        if (Running)
        {
            if (wake && linkWake.CurrentCount == 0) linkWake.Release();
            return Task.CompletedTask;
        }
        if (NeedsUserAction && !manual) return Task.CompletedTask;
        return reconnect.CheckAsync(StartAsync, wake || manual);
    }

    async Task<bool> StartAsync()
    {
        await lifecycle.WaitAsync();
        try
        {
            if (lifetime != null) return Running;
            IsStarting = true; LastError = null; NeedsUserAction = false; State("正在检查连接…");
            var source = lifetime = new(); var token = source.Token; reported.Clear();
            Directory.CreateDirectory(directory); token.ThrowIfCancellationRequested(); State("正在启动手机网页…");
            admin = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var start = Processes.StartInfo(Processes.Component("ScanBridge.exe"), "-database", Path.Combine(directory, "phone-access.sqlite"), "-network-state", Path.Combine(directory, "NetworkIdentity"));
            start.Environment["SCAN_BRIDGE_TOKEN"] = admin;
            bridge = Process.Start(start) ?? throw new IOException("无法启动网页服务。"); bridgeJob = new(bridge);
            _ = bridge.StandardError.ReadToEndAsync();
            string? line = await bridge.StandardOutput.ReadLineAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(10), token);
            var value = JsonSerializer.Deserialize<JsonElement>(line ?? "{}");
            baseUrl = value.GetProperty("url").GetString();
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var local) || local.Host != "127.0.0.1" || local.Scheme != "http") throw new IOException("网页服务地址无效。");
            State("正在连接固定 HTTPS 网址…");
            using var startup = CancellationTokenSource.CreateLinkedTokenSource(token);
            startup.CancelAfter(TimeSpan.FromMinutes(10));
            while (true)
            {
                line = await bridge.StandardOutput.ReadLineAsync(startup.Token);
                if (line == null) throw new UserOperationException("连接组件已退出，请重新开启手机网页。");
                var message = PhoneConnectionEvent.Parse(line);
                ApplyAccount(message.Account);
                if (message.Error != null) throw new BridgeConnectionException(message.Error);
                if (message.ActionUrl != null)
                {
                    ConnectionUrl = message.ActionUrl; ConnectionAction = message.Stage == "funnel" ? "启用固定网址" : "登录账号";
                    State(message.Stage == "funnel" ? "请在电脑浏览器启用固定网址，然后返回此处。" : "请在电脑登录 Tailscale 账号。");
                }
                if (message.PublicUrl is { } publicUrl) { PublicUrl = publicUrl; break; }
            }
            ConnectionUrl = null;
            await Refresh(token);
            token.ThrowIfCancellationRequested(); this.connected = true;
            State("正在检查固定网址链路…");
            _ = ObserveBridge(token);
            _ = PollLoop(token); _ = UpdateLoop(token); _ = HealthLoop(token);
            return true;
        }
        catch (OperationCanceledException)
        {
            bool cancelled = lifetime?.IsCancellationRequested == true;
            if (cancelled) { await StopCoreAsync(); State("已取消开启手机网页。"); }
            else await ShowConnectionFailure(new BridgeConnectionException("context deadline exceeded"));
            return false;
        }
        catch (Exception ex)
        {
            await ShowConnectionFailure(ex);
            return false;
        }
        finally { IsStarting = false; lifecycle.Release(); Changed?.Invoke(); }
    }
    async Task ObserveBridge(CancellationToken token)
    {
        try
        {
            while (bridge != null && await bridge.StandardOutput.ReadLineAsync(token) is { } line)
            {
                var message = PhoneConnectionEvent.Parse(line);
                token.ThrowIfCancellationRequested();
                ApplyAccount(message.Account);
                if (message.Error != null) throw new BridgeConnectionException(message.Error);
            }
            if (!token.IsCancellationRequested) throw new UserOperationException("连接组件已退出，请重新开启手机网页。");
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            await lifecycle.WaitAsync();
            try { if (!token.IsCancellationRequested) await ShowConnectionFailure(ex); }
            finally { lifecycle.Release(); }
        }
    }
    sealed class BridgeConnectionException(string code) : IOException(PhoneConnectionEvent.ErrorMessage(code))
    {
        internal string Code { get; } = code;
    }
    async Task ShowConnectionFailure(Exception error)
    {
        NeedsUserAction = error switch
        {
            FileNotFoundException or UnauthorizedAccessException => true,
            BridgeConnectionException { Code: "network_state_failed" or "config_failed" or "invalid_action" or "invalid_endpoint" } => true,
            BridgeConnectionException { Code: "context deadline exceeded" } => ConnectionUrl != null,
            _ => false
        };
        CrashHandling.Record(error, "phone-connection");
        await StopCoreAsync();
        LastError = error is BridgeConnectionException or UserOperationException or FileNotFoundException ? error.Message : "手机网页连接中断。";
        State(LastError);
    }
    public async Task NewCodeAsync()
    {
        if (!Running || !LinkHealthy || lifetime is not { } source || PublicUrl is not { } url) return;
        var token = source.Token;
        if (!ticketLock.Wait(0, token)) return;
        try
        {
            var ticket = await Request("/control/tickets", new { }, token);
            token.ThrowIfCancellationRequested();
            PairingUrl = url + "#ticket=" + ticket.GetProperty("ticket").GetString();
            PairingExpires = DateTimeOffset.FromUnixTimeMilliseconds(ticket.GetProperty("expires").GetInt64());
            Changed?.Invoke();
        }
        finally { ticketLock.Release(); }
    }
    public async Task ApproveAsync(string id, bool approve)
    {
        if (lifetime is not { } source) return;
        var token = source.Token;
        await Request("/control/pairings/" + Uri.EscapeDataString(id), new { approve }, token);
        token.ThrowIfCancellationRequested();
        if (approve) { PairingUrl = null; PairingExpires = null; State("配对成功，手机可以发起扫描。"); }
        await Refresh(token);
    }
    public Task RevokeAsync() => Revoke("/control/revoke");
    public Task RevokePhoneAsync(string id) => Revoke("/control/sessions/" + Uri.EscapeDataString(id) + "/revoke");
    async Task Revoke(string path)
    {
        if (lifetime is not { } source) return;
        var token = source.Token;
        await Request(path, new { }, token);
        await Refresh(token);
    }
    async Task Refresh(CancellationToken token)
    {
        await refreshLock.WaitAsync(token);
        try
        {
            var pending = await Request("/control/pairings", token: token);
            var phones = await Request("/control/sessions", token: token);
            token.ThrowIfCancellationRequested();
            var nextPending = pending.Deserialize<List<Pairing>>(Json.Options) ?? [];
            var nextPhones = phones.Deserialize<List<Phone>>(Json.Options) ?? [];
            nextPhones.Sort((a, b) => StringComparer.Ordinal.Compare(a.Id, b.Id));
            if (Pending.SequenceEqual(nextPending) && Phones.SequenceEqual(nextPhones)) return;
            Pending = nextPending; Phones = nextPhones;
            Changed?.Invoke();
        }
        finally { refreshLock.Release(); }
    }
    internal static async Task<bool> ProbePublicUrlAsync(HttpClient publicClient, string url, CancellationToken token)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using var request = new HttpRequestMessage(HttpMethod.Get, url.TrimEnd('/') + "/health");
            using var response = await publicClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token);
            if (response.StatusCode != System.Net.HttpStatusCode.OK) return false;
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(timeout.Token);
            return body.ValueKind == JsonValueKind.Object && body.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch { return false; }
    }
    async Task HealthLoop(CancellationToken token)
    {
        var failures = 0;
        try
        {
            while (!token.IsCancellationRequested && PublicUrl is { } url)
            {
                bool healthy = await ProbePublicUrlAsync(publicClient, url, token);
                token.ThrowIfCancellationRequested();
                if (healthy)
                {
                    failures = 0;
                    if (!LinkHealthy)
                    {
                        LinkHealthy = true;
                        State(Phones.Count > 0 ? "已恢复手机绑定。可打开原来的收藏网址。" : "已开启，等待手机配对。");
                    }
                }
                else if (++failures >= 2 && (LinkHealthy || Message != LinkWarning))
                {
                    LinkHealthy = false; State(LinkWarning);
                }
                await linkWake.WaitAsync(TimeSpan.FromSeconds(healthy ? 30 : 5), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
    async Task PollLoop(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var next = await Request("/control/next", token: token); if (next.ValueKind == JsonValueKind.Undefined) continue;
                token.ThrowIfCancellationRequested(); var command = next.Deserialize<Command>(Json.Options)!;
                if (!Regex.IsMatch(command.Job.Id, "^[a-f0-9]{64}$")) continue;
                if (command.Kind == "cancel")
                {
                    coordinator.CancelRemote(command.Job.Id, settings().ForDesktopScanner(command.Job.Parameters));
                    await Request("/control/jobs/" + command.Job.Id + "/cancel-ack", new { }, token);
                }
                else if (command.Kind == "start")
                {
                    await Request("/control/jobs/" + command.Job.Id + "/claim", new { }, token);
                    token.ThrowIfCancellationRequested();
                    _ = RunJob(command.Job);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch { try { await Task.Delay(1000, token); } catch (OperationCanceledException) { return; } }
        }
    }
    async Task RunJob(BridgeJob job)
    {
        try
        {
            var s = settings();
            // Already-paired phone pages still send A4. The computer owns the actual scan area.
            await coordinator.StartAsync(job.Id, "phone", s.ForDesktopScanner(job.Parameters), s.OutputFolder, validate);
        }
        catch (Exception ex)
        {
            CrashHandling.Record(ex, "phone-scan:" + job.Id);
            const string message = "电脑无法记录或执行本次扫描。请在电脑上检查任务及诊断。";
            State(message);
            try { await Request("/control/jobs/" + job.Id + "/events", new { status = "failed", pages = 0, message, sequence = 1, files = Array.Empty<object>() }); } catch { }
        }
    }
    async Task UpdateLoop(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await SyncState(token);
                if (LinkHealthy && Phones.Count == 0 && Pending.Count == 0 && (PairingExpires == null || PairingExpires <= DateTimeOffset.Now))
                    await NewCodeAsync();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch { /* Durable results are replayed; a temporary outage never replays a physical scan. */ }
            try { await Task.Delay(1500, token); } catch (OperationCanceledException) { return; }
        }
    }
    async Task SyncState(CancellationToken token)
    {
        var s = settings();
        bool busy = coordinator.Busy;
        bool selected = s.HasDesktopScanner;
        string scannerName = s.SelectedDesktopScannerName;
        string message = !selected ? "请在电脑的扫描页选择 WIA 扫描仪"
            : busy ? "扫描仪正在处理任务"
            : string.IsNullOrWhiteSpace(scannerName) ? "电脑已待命 · 使用所选扫描仪" : $"电脑已待命 · {scannerName}";
        await Request("/control/state", new { ready = selected && !busy, busy, message, name = Environment.MachineName }, token);
        foreach (var record in coordinator.Records.Where(r => r.Origin == "phone"))
        {
            if (record.Sequence <= reported.GetValueOrDefault(record.Id)) continue;
            try
            {
                await Request("/control/jobs/" + record.Id + "/events", new { record.Status, record.Pages, message = PhoneScanMessage(record), record.Sequence, files = record.Files.Select(path => new { name = Path.GetFileName(path), path }) }, token);
                reported[record.Id] = record.Sequence;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch { /* Retry this record next time without blocking other results or pairings. */ }
        }
        await Refresh(token);
    }
    internal static string PhoneScanMessage(ScanRecord record) => record.Status switch
    {
        "failed" or "partial" when record.FailureCode != null => record.Message,
        "partial" => $"扫描部分完成，已保留 {record.Pages} 页。请在电脑上核对任务和原稿。",
        "failed" => "扫描未完成。请在电脑上查看任务原因和处理办法。",
        _ => record.Message
    };
    public async Task StopAsync()
    {
        CancelStart();
        await lifecycle.WaitAsync();
        try
        {
            await StopCoreAsync(); reconnect.Reset(); LastError = null; NeedsUserAction = false;
            State("手机网页已关闭。已开始的扫描会继续保存到电脑。");
        }
        finally { lifecycle.Release(); }
    }
    async Task StopCoreAsync()
    {
        var source = lifetime;
        source?.Cancel(); lifetime = null;
        connected = false; LinkHealthy = false;
        bool protectedChild = bridgeJob != null;
        bridgeJob?.Dispose(); bridgeJob = null;
        if (bridge is { } process)
        {
            bridge = null;
            using (process)
            {
                if (!protectedChild && !process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
        source?.Dispose();
        baseUrl = null; PublicUrl = null; ConnectionUrl = null; PairingUrl = null; PairingExpires = null; Pending = []; Phones = [];
    }
}
