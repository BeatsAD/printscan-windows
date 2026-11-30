using System.Collections;
using System.ComponentModel;
using PrintScan.App;
using PrintScan.Core;

internal static partial class Program
{
    static void CheckTailscaleAccountRow(string folder)
    {
        Directory.CreateDirectory(folder);
        Json.Save(Path.Combine(folder, "settings.json"), new Settings { PhoneEnabled = true });
        using var form = new MainForm(false, folder);
        var shown = typeof(Form).GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
            .Single(field => field.Name.Equals("s_shownEvent", StringComparison.OrdinalIgnoreCase));
        var handlers = (EventHandlerList)typeof(Component).GetProperty("Events", Instance)!.GetValue(form)!;
        var key = shown.GetValue(null)!;
        handlers.RemoveHandler(key, handlers[key]);
        ((System.Windows.Forms.Timer)typeof(MainForm).GetField("ticker", Instance)!.GetValue(form)!).Stop();
        form.ShowInTaskbar = false;
        form.Size = new Size(800, 700);
        form.Show(); Application.DoEvents();
        ((NavigationList)typeof(MainForm).GetField("navigation", Instance)!.GetValue(form)!).SelectedIndex = 3;
        var page = (Control)((IDictionary)typeof(MainForm).GetField("pages", Instance)!.GetValue(form)!)[3]!;
        var remote = (RemoteAgent)typeof(MainForm).GetField("remote", Instance)!.GetValue(form)!;
        var settings = (Settings)typeof(MainForm).GetField("settings", Instance)!.GetValue(form)!;
        var accountRow = Descendants(page).Single(control => control.Text == "Tailscale 账号").Parent!;
        var group = accountRow.Parent!;
        Assert(group.Controls.GetChildIndex(accountRow) == 1 && group.Controls[0] is FormRow && group.Controls[2] is StatusLine,
            "account row must be between the scan switch and webpage status");
        void Update(string state, string? name = null, string? action = null, string? url = null)
        {
            typeof(RemoteAgent).GetProperty(nameof(RemoteAgent.Account))!.SetValue(remote, new TailscaleAccount(state, name));
            typeof(RemoteAgent).GetProperty(nameof(RemoteAgent.AccountAction))!.SetValue(remote, action);
            typeof(RemoteAgent).GetProperty(nameof(RemoteAgent.AccountLoginUrl))!.SetValue(remote, url);
            Invoke(form, "RefreshViews"); Application.DoEvents();
        }
        void Visible(string caption, bool enabled = true)
        {
            var item = Descendants(accountRow).Single(control => control.Text == caption && control.Visible);
            Assert(item.Enabled == enabled, "wrong action state: " + caption);
            for (Control current = item; current != accountRow; current = current.Parent!)
                Assert(current.Parent!.ClientRectangle.Contains(current.Bounds), "account row item clipped: " + caption);
        }
        try
        {
            Update("signedIn", "fixture@example.test");
            Visible("已登录 · fixture@example.test"); Visible("退出登录…"); Visible("重新登录…");
            Update("connecting", "fixture@example.test");
            Visible("已保存登录，正在连接 · fixture@example.test"); Visible("退出登录…");
            Update("needsLogin", "fixture@example.test");
            Visible("需要重新授权 · fixture@example.test"); Visible("重新登录…");
            Update("signedIn", "fixture@example.test", "logout");
            Visible("正在退出登录…");
            settings.PhoneAccountPaused = true;
            Update("signedOut");
            Visible("未登录"); Visible("登录");
            Assert(!Descendants(accountRow).Any(control => control.Visible && control.Text == "退出登录…"), "logout action still visible after sign-out");
            Assert(Descendants(group).Any(control => control.Text == "请先登录 Tailscale 以恢复手机网页"), "explicit pause was displayed as a network reconnect");
            Update("signedOut", action: "login");
            Visible("正在准备登录…"); Visible("取消登录"); Visible("打开登录页", enabled: false);
            Update("signedOut", action: "login", url: "https://login.tailscale.com/a/fixture");
            Visible("请在电脑浏览器中完成登录"); Visible("打开登录页"); Visible("取消登录");
            settings.PhoneAccountPaused = false;
            Update("signedIn", "replacement@example.test");
            Visible("已登录 · replacement@example.test"); Visible("退出登录…");
            Console.WriteLine("PASS account row placement, signed-in/offline/expired/signed-out states and login/logout actions");
        }
        finally { ((Task)Invoke(form, "Quit")!).GetAwaiter().GetResult(); }
    }

    static async Task CheckTailscaleAccountProtocol()
    {
        var opened = new List<string>();
        var observed = new List<TailscaleAccount?>();
        using var login = new StringReader("""
            {"account":{"state":"connecting","name":"fixture@example.test"}}
            {"stage":"login","actionUrl":"https://login.tailscale.com/a/fixture"}
            {"account":{"state":"signedIn","name":"replacement@example.test"},"done":true}
            """);
        var account = await RemoteAgent.ReadAccountResultAsync(login, observed.Add, opened.Add, default);
        Assert(observed.Single()?.State == "connecting" && opened.Single() == "https://login.tailscale.com/a/fixture"
            && account.Name == "replacement@example.test", "login did not open the verified provider URL and wait for completion");

        using var logout = new StringReader("""{"account":{"state":"signedOut"},"done":true}""");
        Assert((await RemoteAgent.ReadAccountResultAsync(logout, observed.Add, opened.Add, default)).State == "signedOut", "logout confirmation was not read");
        using var failedLogout = new StringReader("""
            {"account":{"state":"signedIn","name":"fixture@example.test"}}
            {"error":"account_logout_failed"}
            """);
        try
        {
            await RemoteAgent.ReadAccountResultAsync(failedLogout, observed.Add, opened.Add, default);
            throw new Exception("unconfirmed logout was accepted");
        }
        catch (UserOperationException ex) { Assert(ex.Message.Contains("未确认退出") && observed.Last()?.State == "signedIn", "logout failure lost provider status"); }

        using var unsafeLink = new StringReader("""{"stage":"login","actionUrl":"https://untrusted.example.test/"}""");
        try
        {
            await RemoteAgent.ReadAccountResultAsync(unsafeLink, observed.Add, opened.Add, default);
            throw new Exception("untrusted login URL was accepted");
        }
        catch (IOException) { Assert(opened.Count == 1, "untrusted browser URL was opened"); }
        Console.WriteLine("PASS verified browser login, explicit logout acknowledgment, and failed logout reporting");
    }
}
