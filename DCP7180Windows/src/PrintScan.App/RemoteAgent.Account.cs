using System.Diagnostics;

namespace PrintScan.App;

internal sealed partial class RemoteAgent
{
    CancellationTokenSource? accountOperation;
    public TailscaleAccount Account { get; private set; } = new("unknown");
    public string? AccountAction { get; private set; }
    public string? AccountLoginUrl { get; private set; }

    void ApplyAccount(TailscaleAccount? account)
    {
        if (account == null || account == Account) return;
        Account = account;
        Changed?.Invoke();
    }

    public void CancelAccountOperation() => accountOperation?.Cancel();

    public async Task RefreshAccountAsync()
    {
        if (lifetime != null || IsStarting || accountOperation != null) return;
        try { await ManageAccountAsync("status"); }
        catch (Exception) { ApplyAccount(new("unknown")); }
    }

    public Task<bool> SignInAsync(Action<string> open) => ManageAccountAsync("login", open);
    public Task<bool> SignOutAsync() => ManageAccountAsync("logout");

    async Task<bool> ManageAccountAsync(string action, Action<string>? open = null)
    {
        if (accountOperation != null) return false;
        using var operation = new CancellationTokenSource();
        accountOperation = operation;
        AccountAction = action;
        Changed?.Invoke();
        var token = operation.Token;
        try
        {
            if (action != "status") CancelStart();
            if (!await lifecycle.WaitAsync(TimeSpan.FromSeconds(10), token))
                throw new UserOperationException("连接组件仍在停止，请稍后重试账号操作。");
            try
            {
                if (action == "status" && lifetime != null) return false;
                if (action != "status")
                {
                    await StopCoreAsync();
                    NeedsUserAction = false; LastError = null; reconnect.Reset();
                    Changed?.Invoke();
                }
                await RunAccountHelper(action, open, token);
                return true;
            }
            finally { lifecycle.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
        finally
        {
            accountOperation = null;
            AccountAction = null;
            AccountLoginUrl = null;
            Changed?.Invoke();
        }
    }

    async Task RunAccountHelper(string action, Action<string>? open, CancellationToken token)
    {
        var start = Processes.StartInfo(Processes.Component("ScanBridge.exe"), "-account-action", action,
            "-network-state", Path.Combine(directory, "NetworkIdentity"));
        using var process = Process.Start(start) ?? throw new UserOperationException("无法启动 Tailscale 账号组件。");
        ChildJob? job = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(action == "login" ? TimeSpan.FromMinutes(11) : TimeSpan.FromSeconds(30));
        try
        {
            job = new ChildJob(process);
            _ = process.StandardError.ReadToEndAsync();
            var result = await ReadAccountResultAsync(process.StandardOutput, status => ApplyAccount(status), url =>
            {
                AccountLoginUrl = url;
                Changed?.Invoke();
                open?.Invoke(url);
            }, timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            if (process.ExitCode != 0) throw new UserOperationException("Tailscale 账号操作未完成。");
            ApplyAccount(result);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new UserOperationException("Tailscale 账号操作超时，请重试。");
        }
        finally
        {
            job?.Dispose();
            if (job == null && !process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }
    }

    internal static async Task<TailscaleAccount> ReadAccountResultAsync(TextReader output, Action<TailscaleAccount?> observe,
        Action<string> open, CancellationToken token)
    {
        while (await output.ReadLineAsync(token) is { } line)
        {
            var message = PhoneConnectionEvent.Parse(line);
            if (message.Error is { } error) throw new UserOperationException(PhoneConnectionEvent.ErrorMessage(error));
            if (message.Done && message.Account is { } account) return account;
            if (message.Account != null) observe(message.Account);
            if (message.Stage == "login" && message.ActionUrl is { } url) open(url);
        }
        throw new UserOperationException("Tailscale 账号组件已退出，请重试。");
    }
}
