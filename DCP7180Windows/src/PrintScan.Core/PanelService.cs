using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace PrintScan.Core;

public sealed class PanelService
{
    readonly ScanCoordinator coordinator;
    readonly Func<Settings> settings;
    readonly Func<Task> validate;
    readonly SemaphoreSlim operation = new(1, 1), wake = new(0, 1);
    readonly Dictionary<string, DateTimeOffset> recent = [];
    CancellationTokenSource? lifetime;
    UdpClient? listener;
    Task? receiveTask, renewTask;
    sealed record Registration(string Printer, byte[] Payload);
    volatile Registration? registration;
    long expiresTicks;
    readonly int listenPort;
    string? lastScanResult;
    TaskCompletionSource<bool> firstRegistration = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int BoundPort { get; private set; }
    public bool Enabled => lifetime != null;
    public bool Registered => Enabled && Volatile.Read(ref expiresTicks) > DateTime.UtcNow.Ticks;
    public bool Registering { get; private set; }
    public string? LastError { get; private set; }
    public DateTimeOffset? LastNotification { get; private set; }
    public Task<bool> WaitForRegistrationAsync(CancellationToken token) => firstRegistration.Task.WaitAsync(TimeSpan.FromSeconds(12), token);
    public string Message { get; private set; } = "开启后，在打印机面板选择这台电脑扫描到文件。";
    public string? LocalAddress { get; private set; }
    public event Action? Changed;
    public Func<string, string, byte[], Task> SetRegistration { get; init; } = SetAsync;
    public Func<string, string> ResolveAddress { get; init; } = RouteAddress;
    public Action<string, Exception>? ReportFailure { get; init; }
    public PanelService(ScanCoordinator coordinator, Func<Settings> settings, Func<Task> validate, int listenPort = PanelProtocol.Port)
    { this.coordinator = coordinator; this.settings = settings; this.validate = validate; this.listenPort = listenPort; }
    void State(string value) { Message = value; Changed?.Invoke(); }
    public static string RouteAddress(string printer)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Connect(Settings.ValidateIp(printer), 161);
        return ((IPEndPoint)socket.LocalEndPoint!).Address.ToString();
    }
    public async Task StartAsync()
    {
        await operation.WaitAsync();
        try
        {
            if (Enabled) return;
            var s = settings(); PanelProtocol.Registration(s.PanelName, "192.0.2.1");
            var udp = new UdpClient(AddressFamily.InterNetwork);
            try { udp.ExclusiveAddressUse = true; udp.Client.Bind(new IPEndPoint(IPAddress.Any, listenPort)); }
            catch (SocketException ex)
            {
                udp.Dispose();
                string help = ex.SocketErrorCode == SocketError.AddressAlreadyInUse
                    ? $"接收端口 {listenPort} 正被占用。请关闭 Brother ControlCenter 的扫描键接收或其他占用端口的程序。"
                    : "无法开启面板接收。请检查 Windows 网络权限后重试。";
                throw new IOException(help, ex);
            }
            catch { udp.Dispose(); throw; }
            firstRegistration = new(TaskCreationOptions.RunContinuationsAsynchronously); LastError = null; lastScanResult = null;
            listener = udp; BoundPort = ((IPEndPoint)udp.Client.LocalEndPoint!).Port; lifetime = new(); var token = lifetime.Token;
            receiveTask = ReceiveAsync(udp, token);
            renewTask = RenewLoopAsync(token);
        }
        finally { operation.Release(); }
    }
    public void Refresh() { if (Enabled && wake.CurrentCount == 0) { try { wake.Release(); } catch (SemaphoreFullException) { } } }
    async Task RenewLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            await operation.WaitAsync(token);
            try
            {
                if (token.IsCancellationRequested) return;
                Registering = true; Changed?.Invoke();
                // A temporary offline printer must not turn off the user's receiver.
                await validate(); token.ThrowIfCancellationRequested();
                var s = settings(); var host = ResolveAddress(s.PrinterIp); var value = PanelProtocol.Registration(s.PanelName, host, BoundPort);
                var previous = registration;
                if (previous != null && (previous.Printer != s.PrinterIp || !previous.Payload.SequenceEqual(value)))
                    await SetRegistration(previous.Printer, PanelProtocol.RemoveOid, previous.Payload);
                // Keep attempted registrations for withdrawal even when an acknowledgement is lost.
                registration = new(s.PrinterIp, value);
                await SetRegistration(s.PrinterIp, PanelProtocol.RegisterOid, value);
                Volatile.Write(ref expiresTicks, DateTime.UtcNow.AddSeconds(330).Ticks); LocalAddress = host;
                LastError = null; firstRegistration.TrySetResult(true);
                State(lastScanResult ?? $"已收到注册确认。在打印机选择“{s.PanelName}”即可扫描到此电脑。");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                Volatile.Write(ref expiresTicks, 0);
                string message = ex is ScanFailureException or PrinterConnectionException ? ex.Message
                    : "未收到打印机的面板登记确认。请核对设备网络和面板设置。";
                if (LastError != message) ReportFailure?.Invoke("panel-registration", ex);
                LastError = message;
                firstRegistration.TrySetResult(false);
                State("登记尚未确认，将自动重试。" + message);
            }
            finally { Registering = false; operation.Release(); Changed?.Invoke(); }
            try { await wake.WaitAsync(TimeSpan.FromSeconds(Volatile.Read(ref expiresTicks) > DateTime.UtcNow.Ticks ? 120 : 15), token); }
            catch (OperationCanceledException) { return; }
        }
    }
    async Task ReceiveAsync(UdpClient udp, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var packet = await udp.ReceiveAsync(token);
                var current = registration;
                if (current == null || packet.RemoteEndPoint.Address.ToString() != current.Printer) continue;
                var ev = PanelProtocol.ParseEvent(packet.Buffer);
                if (ev.Renew) { Refresh(); continue; }
                if (Volatile.Read(ref expiresTicks) <= DateTime.UtcNow.Ticks) continue;
                await udp.SendAsync(packet.Buffer, packet.RemoteEndPoint, token);
                LastNotification = DateTimeOffset.Now;
                lock (recent)
                {
                    if (recent.TryGetValue(ev.Fingerprint, out var until) && until > DateTimeOffset.UtcNow) continue;
                    recent[ev.Fingerprint] = DateTimeOffset.MaxValue;
                }
                if (coordinator.Busy)
                {
                    lock (recent) recent[ev.Fingerprint] = DateTimeOffset.UtcNow.AddSeconds(5);
                    State("已收到面板请求，但扫描仪忙碌，本次未执行。"); continue;
                }
                lastScanResult = null; State("已收到打印机面板请求，正在准备扫描…");
                _ = RunPanelJobAsync(ev.Fingerprint);
            }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (FormatException) { /* Ignore malformed/foreign datagrams without executing. */ }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested) return;
                const string message = "面板通知接收失败。请检查网络，并在电脑上查看面板接收详情。";
                if (Message != message) ReportFailure?.Invoke("panel-receive", ex);
                State(message);
                await Task.Delay(1000, token);
            }
        }
    }
    async Task RunPanelJobAsync(string fingerprint)
    {
        try
        {
            var s = settings();
            var result = await coordinator.StartAsync("panel-" + fingerprint + "-" + Guid.NewGuid().ToString("N"), "panel", s.PanelScan, s.OutputFolder, validate);
            lastScanResult = result.Message; State(result.Message);
        }
        catch (Exception ex)
        {
            ReportFailure?.Invoke("panel-scan", ex);
            State("面板扫描未完成。请在电脑上检查任务记录与诊断，再决定是否重扫。");
        }
        finally { lock (recent) { recent[fingerprint] = DateTimeOffset.UtcNow.AddSeconds(5); foreach (var key in recent.Where(x => x.Value < DateTimeOffset.UtcNow).Select(x => x.Key).ToArray()) recent.Remove(key); } }
    }
    public async Task StopAsync()
    {
        var source = lifetime; if (source == null) return;
        source.Cancel(); listener?.Dispose();
        try { if (renewTask != null) await renewTask; } catch (OperationCanceledException) { }
        await operation.WaitAsync();
        try
        {
            if (registration is { } previous)
            {
                try { await SetRegistration(previous.Printer, PanelProtocol.RemoveOid, previous.Payload); }
                catch { State("未收到本机条目的撤销确认，将等待注册有效期到期。"); }
            }
            registration = null; Volatile.Write(ref expiresTicks, 0); LocalAddress = null; firstRegistration.TrySetCanceled();
            listener = null; BoundPort = 0; lifetime = null; source.Dispose();
        }
        finally { operation.Release(); }
        State("面板接收已关闭。已开始的扫描会继续保存。");
    }
    public static async Task SetAsync(string printer, string oid, byte[] value)
    {
        using var udp = new UdpClient(AddressFamily.InterNetwork); udp.Connect(Settings.ValidateIp(printer), 161);
        var id = RandomNumberGenerator.GetInt32(1, int.MaxValue); var data = Snmp.Request(id, oid, value);
        await udp.SendAsync(data);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var response = await udp.ReceiveAsync(timeout.Token); Snmp.Check(response.Buffer, id, oid, value);
    }
}
