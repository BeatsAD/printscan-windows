using System.Collections;
using System.ComponentModel;
using System.Net;
using PrintScan.App;
using PrintScan.Core;

internal static partial class Program
{
    static async Task CheckPhoneReconnect()
    {
        var clock = new PhoneTestClock();
        var recovery = new PhoneReconnect(clock);
        int attempts = 0;
        Task<bool> Offline() { attempts++; return Task.FromResult(false); }
        await recovery.CheckAsync(Offline);
        await recovery.CheckAsync(Offline);
        Assert(attempts == 1 && recovery.RetryAt == clock.Now.AddSeconds(2), "offline startup did not schedule a single retry");
        clock.Now = clock.Now.AddSeconds(2);
        await recovery.CheckAsync(Offline);
        Assert(attempts == 2 && recovery.RetryAt == clock.Now.AddSeconds(4), "repeat failure did not back off");
        var active = new TaskCompletionSource<bool>();
        var resumed = recovery.CheckAsync(() => { attempts++; return active.Task; }, wake: true);
        await recovery.CheckAsync(Offline, wake: true);
        Assert(attempts == 3, "network wake started two concurrent connections");
        active.SetResult(true);
        await resumed;
        Assert(recovery.RetryAt == null, "successful reconnect did not reset backoff");

        const string origin = "https://printer-scan.example.ts.net";
        var handler = new PhoneEndpointFixture();
        using var client = new HttpClient(handler);
        handler.Reply = _ => new(HttpStatusCode.BadGateway) { Content = new StringContent("{}") };
        Assert(!await RemoteAgent.ProbePublicUrlAsync(client, origin, default), "relay failure was accepted");
        handler.Reply = _ => new(HttpStatusCode.OK) { Content = new StringContent("<html>proxy</html>") };
        Assert(!await RemoteAgent.ProbePublicUrlAsync(client, origin, default), "proxy HTML was accepted");
        handler.Reply = _ => new(HttpStatusCode.Found) { Content = new StringContent("{\"ok\":true}") };
        Assert(!await RemoteAgent.ProbePublicUrlAsync(client, origin, default), "redirect was accepted");
        handler.Reply = _ => new(HttpStatusCode.OK) { Content = new StringContent("{\"ok\":true}") };
        Assert(await RemoteAgent.ProbePublicUrlAsync(client, origin, default), "original URL did not recover");
        Assert(handler.Paths.All(p => p == origin + "/health"), "recovery probed a different URL");
        Console.WriteLine("PASS offline startup backoff, single network wake, and original HTTPS health recovery");
    }

    static void CheckPhonePairingStability(string folder)
    {
        Directory.CreateDirectory(folder);
        Json.Save(Path.Combine(folder, "settings.json"), new Settings { PhoneEnabled = true });
        using var form = new MainForm(false, folder);
        var shown = typeof(Form).GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).Single(f => f.Name.Equals("s_shownEvent", StringComparison.OrdinalIgnoreCase));
        var events = (EventHandlerList)typeof(Component).GetProperty("Events", Instance)!.GetValue(form)!;
        var key = shown.GetValue(null)!; events.RemoveHandler(key, events[key]);
        ((System.Windows.Forms.Timer)typeof(MainForm).GetField("ticker", Instance)!.GetValue(form)!).Stop();
        form.ShowInTaskbar = false; form.Size = new Size(800, 700); form.Show(); Application.DoEvents();
        ((NavigationList)typeof(MainForm).GetField("navigation", Instance)!.GetValue(form)!).SelectedIndex = 3;
        var page = (Control)((IDictionary)typeof(MainForm).GetField("pages", Instance)!.GetValue(form)!)[3]!;
        var remote = (RemoteAgent)typeof(MainForm).GetField("remote", Instance)!.GetValue(form)!;
        Set(remote, "lifetime", new CancellationTokenSource());
        Set(remote, "connected", true);
        void Property(string name, object? value) => typeof(RemoteAgent).GetProperty(name)!.SetValue(remote, value);
        void Refresh() { Invoke(form, "RefreshViews"); Application.DoEvents(); }
        try
        {
            Property("LinkHealthy", true);
            Property("PairingUrl", "https://printer-scan.example.ts.net#ticket=fixture-one");
            Property("PairingExpires", DateTimeOffset.Now.AddSeconds(90));
            remote.Phones.AddRange([new("a", "Phone A"), new("b", "Phone B")]);
            Refresh();
            var card = Descendants(page).OfType<PairingCard>().Single();
            var rowB = Descendants(page).OfType<FileCard>().Single(c => c.NameLabel.Text == "Phone B");
            var phoneGroup = rowB.Parent!;
            var qrBounds = card.Bounds; var phoneBounds = phoneGroup.Bounds; var image = card.Qr.Image;
            Assert(image != null && card.ShowQr, "pairing fixture did not show a QR");
            var countdown = (Action)typeof(MainForm).GetField("updatePhoneCountdown", Instance)!.GetValue(form)!;
            remote.Phones.Reverse();
            Property("PairingExpires", DateTimeOffset.Now.AddSeconds(-1));
            countdown(); Refresh();
            Assert(card.Expiry.Text.Contains("过期") && ReferenceEquals(card.Qr.Image, image), "expiration replaced the QR image");
            Assert(ReferenceEquals(rowB.Parent, phoneGroup) && card.Bounds == qrBounds && phoneGroup.Bounds == phoneBounds, "poll order moved or rebuilt existing devices");
            Property("LinkHealthy", false); Refresh();
            Assert(!card.ShowQr && card.Bounds == qrBounds && phoneGroup.Bounds == phoneBounds, "outage resized the pairing area");
            Property("PairingUrl", "https://printer-scan.example.ts.net#ticket=fixture-two");
            Property("PairingExpires", DateTimeOffset.Now.AddSeconds(90));
            Property("LinkHealthy", true); Refresh();
            Assert(card.ShowQr && card.Bounds == qrBounds && !ReferenceEquals(card.Qr.Image, image), "rotating the code changed layout or kept the old image");
            Assert(Descendants(page).Count(c => c.Text == "解除配对…" && c.Visible) == 2, "each phone needs a separate revoke button");
            remote.Phones.RemoveAll(p => p.Id == "a"); Refresh();
            Assert(ReferenceEquals(rowB, Descendants(page).OfType<FileCard>().Single(c => c.NameLabel.Text == "Phone B")), "revoking A rebuilt B");
            Console.WriteLine("PASS countdown, expiry, outage and code change preserve the pairing layout; each phone has a revoke action");
        }
        finally { ((Task)Invoke(form, "Quit")!).GetAwaiter().GetResult(); }
    }

    static async Task CheckPhoneRevoke(string folder)
    {
        Directory.CreateDirectory(folder);
        var handler = new PhoneEndpointFixture();
        using var client = new HttpClient(handler);
        var agent = new RemoteAgent(new ScanCoordinator(Path.Combine(folder, "ledger.json"), new ForbiddenBackend()), () => new(), () => Task.CompletedTask, folder, client);
        Set(agent, "baseUrl", "http://127.0.0.1:1"); Set(agent, "admin", "fixture-token"); Set(agent, "lifetime", new CancellationTokenSource());
        handler.Reply = request => new(HttpStatusCode.OK)
        {
            Content = new StringContent(request.RequestUri!.AbsolutePath switch
            {
                "/control/pairings" => "[]",
                "/control/sessions" => "[{\"id\":\"b\",\"name\":\"Phone B\"}]",
                _ => "{}"
            })
        };
        agent.Phones.AddRange([new("a", "Phone A"), new("b", "Phone B")]);
        await agent.RevokePhoneAsync("a");
        Assert(handler.Paths[0].EndsWith("/control/sessions/a/revoke") && agent.Phones.Single().Id == "b", "desktop did not revoke only the selected phone");
        await agent.StopAsync();
        Console.WriteLine("PASS desktop revokes the selected session ID and retains the other row");
    }

    sealed class PhoneTestClock : TimeProvider
    {
        internal DateTimeOffset Now = new(2026, 11, 26, 8, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    sealed class PhoneEndpointFixture : HttpMessageHandler
    {
        internal Func<HttpRequestMessage, HttpResponseMessage> Reply { get; set; } = _ => throw new InvalidOperationException();
        internal List<string> Paths { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Paths.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(Reply(request));
        }
    }
}
