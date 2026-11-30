using System.Text.Json;
using PrintScan.App;

int assertions = 0;
void Check(bool condition) { assertions++; if (!condition) throw new Exception("Connection protocol assertion failed"); }
foreach (var url in new[] { "https://printer-scan.example.ts.net", "https://printer-scan-2.example.ts.net" })
    Check(PhoneConnectionEvent.Parse(JsonSerializer.Serialize(new { publicUrl = url })).PublicUrl == url);
foreach (var url in new[] { "https://login.tailscale.com/a/example", "https://login.tailscale.com/f/funnel?node=example", "https://tailscale.com/s/https" })
    Check(PhoneConnectionEvent.Parse(JsonSerializer.Serialize(new { actionUrl = url, stage = "login" })).ActionUrl == url);
foreach (var (key, value) in new[] {
    ("publicUrl", "http://printer-scan.example.ts.net"), ("publicUrl", "https://evil.test"),
    ("publicUrl", "https://evil.ts.net.attacker.test"), ("publicUrl", "https://user@printer-scan.example.ts.net"),
    ("publicUrl", "https://printer-scan.example.ts.net:444"), ("publicUrl", "https://printer-scan.example.ts.net/app.js"),
    ("publicUrl", "https://printer-scan.example.ts.net/?token=secret"), ("publicUrl", "https://printer-scan.example.ts.net/#ticket=secret"),
    ("actionUrl", "http://login.tailscale.com/a/x"), ("actionUrl", "https://login.tailscale.com.evil.test/a/x"),
    ("actionUrl", "https://user@login.tailscale.com/a/x"), ("actionUrl", "https://login.tailscale.com:444/a/x"),
    ("actionUrl", "file:///C:/test.exe"), ("actionUrl", "https://login.tailscale.com/a/x#secret") })
{
    bool rejected = false;
    try { PhoneConnectionEvent.Parse(JsonSerializer.Serialize(new Dictionary<string, string> { [key] = value })); }
    catch (IOException) { rejected = true; }
    Check(rejected);
}
var error = PhoneConnectionEvent.Parse("{\"error\":\"config_failed\"}");
Check(error.Error == "config_failed");
Check(PhoneConnectionEvent.ErrorMessage("unexpected secret from provider") == PhoneConnectionEvent.ErrorMessage("unknown"));
Check(!PhoneConnectionEvent.ErrorMessage("unexpected secret from provider").Contains("secret"));
Console.WriteLine($"Phone connection protocol: {assertions} assertions passed");
