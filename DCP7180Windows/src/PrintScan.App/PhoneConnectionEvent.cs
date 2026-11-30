using System.Text.Json;

namespace PrintScan.App;

internal sealed record TailscaleAccount(string State, string? Name = null)
{
    public bool CanLogout => State is "signedIn" or "needsLogin" or "needsApproval" or "connecting";
    public string Caption => State switch
    {
        "signedIn" => "已登录",
        "connecting" => "已保存登录，正在连接",
        "signedOut" => "未登录",
        "needsLogin" => "需要重新授权",
        "needsApproval" => "等待批准此设备",
        _ => "账号状态暂不可确认"
    };
    public string Display => string.IsNullOrWhiteSpace(Name) ? Caption : Caption + " · " + Name;
}

internal sealed record PhoneConnectionEvent(string? PublicUrl, string? ActionUrl, string? Stage, string? Error, TailscaleAccount? Account, bool Done)
{
    public static PhoneConnectionEvent Parse(string line)
    {
        using var document = JsonDocument.Parse(line);
        var root = document.RootElement;
        string? Read(string key) => root.TryGetProperty(key, out var value) ? value.GetString() : null;
        var endpoint = Read("publicUrl"); var action = Read("actionUrl");
        if (endpoint != null && (!Uri.TryCreate(endpoint, UriKind.Absolute, out var url) || url.Scheme != "https" || !url.Host.EndsWith(".ts.net", StringComparison.Ordinal) || url.UserInfo.Length != 0 || !url.IsDefaultPort || url.AbsolutePath != "/" || url.Query.Length != 0 || url.Fragment.Length != 0))
            throw new IOException("固定网址无效，已停止连接。");
        if (action != null && (!Uri.TryCreate(action, UriKind.Absolute, out var actionUri) || actionUri.Scheme != "https" || (actionUri.Host != "login.tailscale.com" && actionUri.Host != "tailscale.com") || actionUri.UserInfo.Length != 0 || !actionUri.IsDefaultPort || actionUri.Fragment.Length != 0))
            throw new IOException("账号连接地址无效，已停止连接。");
        TailscaleAccount? account = null;
        if (root.TryGetProperty("account", out var profile) && profile.ValueKind == JsonValueKind.Object)
        {
            string state = profile.GetProperty("state").GetString() ?? "unknown";
            string? name = profile.TryGetProperty("name", out var login) ? login.GetString() : null;
            account = new(state, name);
        }
        return new(endpoint, action, Read("stage"), Read("error"), account,
            root.TryGetProperty("done", out var done) && done.ValueKind == JsonValueKind.True);
    }

    public static string ErrorMessage(string code) => code switch
    {
        "network_state_failed" => "无法读取本机连接身份，请检查应用数据目录权限。不要清除原有数据。",
        "feature_unavailable" => "固定网址功能尚未启用，请在 Tailscale 账号设置中启用 HTTPS 和 Funnel 后重试。",
        "funnel_unavailable" or "funnel_stopped" => "固定网址暂时不可用，请检查网络及 Tailscale 的 HTTPS/Funnel 权限后重试。有效绑定会保留。",
        "config_failed" => "无法安全保存固定网址和绑定，请检查本机存储后重试。",
        "network_unavailable" => "暂时无法连接 Tailscale，请检查电脑网络或代理。",
        "account_login_failed" => "登录未完成。请检查网络，或重新打开浏览器登录。",
        "account_logout_failed" => "Tailscale 未确认退出登录。手机网页已暂停，可检查网络后重试退出或重新登录。",
        "account_status_failed" or "account_operation_failed" => "暂时无法读取 Tailscale 账号状态。",
        "context deadline exceeded" => "固定网址连接等待超时。若需要账号授权，请点击“重新开启”后在浏览器完成授权。",
        _ => "无法安全建立固定网址连接，请检查网络和账号设置后重试。有效绑定会保留。"
    };
}
