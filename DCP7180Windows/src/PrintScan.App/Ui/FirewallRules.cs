using System.Runtime.InteropServices;
using PrintScan.Core;

namespace PrintScan.App;
internal static class FirewallRules
{
    public static bool AllowsPanel(string printerIp)
    {
        object? policy = null, rules = null;
        try
        {
            string ip = Settings.ValidateIp(printerIp); policy = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2", true)!)!;
            dynamic p = policy; int profiles = p.CurrentProfileTypes; rules = p.Rules;
            foreach (dynamic rule in (dynamic)rules)
            {
                try
                {
                    if ((string)rule.Name != "PrintScan.Panel." + ip) continue;
                    string app = rule.ApplicationName ?? "", remotes = rule.RemoteAddresses ?? "", ports = rule.LocalPorts ?? "";
                    if ((bool)rule.Enabled && (int)rule.Direction == 1 && (int)rule.Action == 1 && (int)rule.Protocol == 17 && ((int)rule.Profiles & profiles) != 0 && ports == "54925" &&
                        app.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase) && remotes.Split(',').Any(x => x.Trim() == ip || x.Trim().StartsWith(ip + "/", StringComparison.Ordinal))) return true;
                }
                finally { if (Marshal.IsComObject(rule)) Marshal.ReleaseComObject(rule); }
            }
        }
        catch { return false; }
        finally { if (rules != null && Marshal.IsComObject(rules)) Marshal.ReleaseComObject(rules); if (policy != null && Marshal.IsComObject(policy)) Marshal.ReleaseComObject(policy); }
        return false;
    }
}
