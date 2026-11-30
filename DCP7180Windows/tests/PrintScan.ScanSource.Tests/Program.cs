using PrintScan.App;
using PrintScan.Core;

string evidence = Path.GetFullPath(args.Single()); Directory.CreateDirectory(evidence);
var results = new List<object>(); int assertions = 0;
void Assert(bool value, string message) { assertions++; if (!value) throw new InvalidOperationException(message); }
void Test(string name, Action action) { action(); results.Add(new { name, result = "passed" }); Console.WriteLine("PASS " + name); }
void Rejected(Action action)
{
    try { action(); } catch (IOException) { assertions++; return; }
    throw new InvalidOperationException("Unsafe source was accepted");
}
WiaSelectedSource<Node> Select(Node root, string source, bool allowFixedFlatbed = false) => WiaSourceSelection.Select(root, source, n => n.Children, (n, id) => n.Properties.GetValueOrDefault(id), (n, id, value, required) => n.Write(id, value, required), allowFixedFlatbed);
Node Item(string source) => new(source) { Properties = { [4125] = "{" + (source == "feeder" ? WiaSourceSelection.FeederCategory : WiaSourceSelection.FlatbedCategory) + "}" } };

Test("WIA 2 两个来源往返切换，项目顺序与选择无关", () =>
{
    var root = new Node("root"); var flatbed = Item("flatbed"); var feeder = Item("feeder"); feeder.Properties[3088] = 4;
    root.Children.AddRange([feeder, flatbed]);
    foreach (string source in new[] { "flatbed", "feeder", "flatbed", "feeder", "flatbed" })
    {
        var selected = Select(root, source);
        Assert(selected.Item.Name == source && selected.Source == source && selected.Method == "category-item", source);
    }
    Assert(root.Writes.Count == 0 && Convert.ToInt32(feeder.Properties[3088]) == 32, "Modern source selection changed the root or left duplex enabled");
});
Test("通用 WIA 仅在驱动确认单一平板来源时使用旧式平板", () =>
{
    var root = new Node("root");
    root.Properties[WiaSourceSelection.HandlingCapabilities] = 2;
    root.Children.Add(new("flatbed-only"));
    var chosen = Select(root, "flatbed", allowFixedFlatbed: true);
    Assert(chosen.Method == "fixed-flatbed" && root.Writes.Count == 0, "fixed-bed scan did not use the single supported item");
    Rejected(() => Select(root, "feeder", allowFixedFlatbed: true));
    Rejected(() => Select(root, "flatbed"));
    root.Properties[WiaSourceSelection.HandlingCapabilities] = 3;
    Rejected(() => WiaSourceSelection.Verify(chosen, root, (n, key) => n.Properties.GetValueOrDefault(key)));
    Rejected(() => Select(root, "flatbed", allowFixedFlatbed: true));
});
Test("旧 Brother 绑定可继续在电脑扫描，重新选择 WIA 设备只更新电脑和手机入口", () =>
{
    string path = Path.Combine(evidence, "scan-binding.json");
    File.WriteAllText(path, """
      {"printerIp":"192.0.2.20","scannerId":"brother-id","scannerName":"Brother DCP-7180DN",
       "scannerBoundIp":"192.0.2.20","panelEnabled":true,"phoneEnabled":true}
      """);
    var settings = Json.Read<Settings>(path);
    Assert(settings.BrotherScannerBound && settings.SelectedDesktopScannerId == "brother-id" && settings.DesktopScan.PaperSize == "A4",
        "older scan settings lost their desktop target or page size");
    var phoneRequest = new ScanParameters(Source: "feeder", Color: "gray", Resolution: 600, Format: "jpeg");
    Assert(settings.HasDesktopScanner && settings.ForDesktopScanner(phoneRequest) == phoneRequest,
        "legacy phone scan lost its A4 mode");
    settings.DesktopScannerId = "generic-usb"; settings.DesktopScannerName = "USB WIA Test";
    Json.Save(path, settings);
    settings = Json.Read<Settings>(path);
    Assert(settings.SelectedDesktopScannerId == "generic-usb" && settings.SelectedDesktopScannerName == "USB WIA Test" && settings.DesktopScan.PaperSize == "device",
        "desktop selection failed to persist");
    Assert(settings.BrotherScannerBound && settings.ScannerId == "brother-id" && settings.PanelEnabled && settings.PhoneEnabled,
        "independent desktop choice broke the Brother binding or reception");
    settings.PrinterIp = "192.0.2.21";
    Assert(!settings.BrotherScannerBound && settings.HasDesktopScanner && settings.SelectedDesktopScannerId == "generic-usb",
        "Brother IP changes incorrectly affected independent desktop selection");
    Assert(settings.ForDesktopScanner(phoneRequest) == phoneRequest with { PaperSize = "device" },
        "phone scan did not inherit the desktop scan area or changed other requested options");
    settings.DesktopScannerId = null;
    Assert(settings.SelectedDesktopScannerId == "", "invalid legacy IP binding became a desktop target");
});
Test("旧驱动来源写入后读回，进稿器切回平板清除旧来源", () =>
{
    var root = new Node("root"); root.Properties[3088] = 1; root.Children.Add(new("legacy-item"));
    foreach (string source in new[] { "flatbed", "feeder", "flatbed", "feeder" })
    {
        var selected = Select(root, source);
        Assert(selected.RootSelection == (source == "feeder" ? 1 : 2) && selected.Method == "legacy-root", "Legacy context mismatch");
    }
    Assert(root.Writes.Select(x => x.value).SequenceEqual([2, 1, 2, 1]), "Source was not rewritten for each scan");
});
Test("兼容驱动同时暴露分类与旧根来源，切换时同时保持一致", () =>
{
    var root = new Node("root"); root.Properties[3088] = 1; root.Children.AddRange([Item("feeder"), Item("flatbed")]);
    foreach (string source in new[] { "flatbed", "feeder", "flatbed" })
    {
        var selected = Select(root, source);
        Assert(selected.Item.Name == source && selected.RootSelection == (source == "feeder" ? 1 : 2), "Hybrid root and item disagree");
    }
});
Test("WIA 2 根节点只有 FRONT_ONLY 模式时不写过时来源标志", () =>
{
    var root = new Node("root"); root.Properties[3088] = 32; root.Children.AddRange([Item("feeder"), Item("flatbed")]);
    Assert(Select(root, "flatbed").Item.Name == "flatbed" && root.Writes.Count == 0, "Overwrote modern root mode");
});
Test("旧驱动切换后重新枚举，使用新上下文项目", () =>
{
    var root = new Node("root"); root.Properties[3088] = 0; root.Children.Add(new("stale"));
    root.AfterWrite = (_, value) => { root.Children.Clear(); root.Children.Add(new(value == 1 ? "feeder-context" : "flatbed-context")); };
    Assert(Select(root, "flatbed").Item.Name == "flatbed-context", "Reused pre-switch item");
    Assert(Select(root, "feeder").Item.Name == "feeder-context", "Reused previous context");
});
Test("驱动忽略来源写入或返回双来源时停止，不继续扫描", () =>
{
    foreach (int actual in new[] { 1, 3 })
    {
        var root = new Node("root"); root.Properties[3088] = actual; root.Children.Add(new("legacy")); root.IgnoreWrites = true;
        Rejected(() => Select(root, "flatbed"));
    }
});
Test("现代驱动缺少所选来源时不回退到另一个来源", () =>
{
    foreach (string source in new[] { "flatbed", "feeder" })
    {
        var root = new Node("root"); root.Children.Add(Item(source == "feeder" ? "flatbed" : "feeder"));
        Rejected(() => Select(root, source)); Assert(root.Writes.Count == 0, "Modified unrelated source");
    }
});
Test("旧来源已写入但项目分类冲突时停止", () =>
{
    var root = new Node("root"); root.Properties[3088] = 1; root.Children.Add(Item("feeder"));
    Rejected(() => Select(root, "flatbed"));
});
Test("缺少来源能力、没有扫描项目以及写入异常均被拒绝", () =>
{
    var unknown = new Node("root"); unknown.Children.Add(new("unknown")); Rejected(() => Select(unknown, "flatbed"));
    var empty = new Node("root"); empty.Properties[3088] = 1; Rejected(() => Select(empty, "feeder"));
    var broken = new Node("root"); broken.Properties[3088] = 1; broken.Children.Add(new("legacy")); broken.AfterWrite = (_, _) => throw new IOException("fixture write failed");
    Rejected(() => Select(broken, "flatbed"));
});
Test("缺纸只在进稿器收到页面后表示正常收尾", () =>
{
    foreach (string source in new[] { "flatbed", "feeder" })
    foreach (int pages in new[] { 0, 1, 3 })
    {
        Assert(WiaSourceSelection.IsEndOfFeeder(source, pages, WiaSourceSelection.PaperEmpty) == (source == "feeder" && pages > 0), "Incorrect empty-paper completion");
        Assert(!WiaSourceSelection.IsEndOfFeeder(source, pages, unchecked((int)0x80210002)), "Paper jam was treated as completion");
    }
});
Test("设置其他扫描参数后来源被驱动改回时，传输前再次校验并停止", () =>
{
    var legacy = new Node("root"); legacy.Properties[3088] = 1; legacy.Children.Add(new("legacy"));
    var selected = Select(legacy, "flatbed"); legacy.Properties[3088] = 1;
    Rejected(() => WiaSourceSelection.Verify(selected, legacy, (n, key) => n.Properties.GetValueOrDefault(key)));
    var modern = new Node("root"); modern.Children.Add(Item("flatbed"));
    var categorized = Select(modern, "flatbed"); categorized.Item.Properties[4125] = WiaSourceSelection.FeederCategory;
    Rejected(() => WiaSourceSelection.Verify(categorized, modern, (n, key) => n.Properties.GetValueOrDefault(key)));
});
Test("平板缺纸异常明确来源和驱动冲突，进稿器缺纸才提示放纸", () =>
{
    string flatbed = WiaSourceSelection.DescribeError(WiaSourceSelection.PaperEmpty, "flatbed");
    string feeder = WiaSourceSelection.DescribeError(WiaSourceSelection.PaperEmpty, "feeder");
    Assert(flatbed.StartsWith("平板玻璃扫描失败") && flatbed.Contains("0x80210003") && !flatbed.Contains("请放好纸张"), "Misleading flatbed message");
    Assert(feeder == "自动进稿器没有原稿，请放好纸张后重试。", "Feeder empty message changed");
    Assert(WiaSourceSelection.DescribeError(unchecked((int)0x80210016), "flatbed") == "扫描盖未关闭。", "Wrong cover-open HRESULT");
    Assert(WiaSourceSelection.DescribeError(unchecked((int)0x8021000A), null).Contains("无法与扫描仪通信"), "Discovery lost communication recovery");
    Assert(WiaSourceSelection.DescribeError(unchecked((int)0x8021000D), "flatbed").Contains("正在被其他程序使用"), "Scan lost device-lock recovery");
});

foreach (string origin in new[] { "local", "phone", "panel" })
{
    var root = new Node("root"); root.Properties[3088] = 1; root.Children.Add(new("legacy"));
    var backend = new SourceBackend(root); var coordinator = new ScanCoordinator(Path.Combine(evidence, origin + "-ledger.json"), backend);
    foreach (string source in new[] { "flatbed", "feeder", "flatbed" })
    {
        var parameters = new ScanParameters(Source: source);
        var record = await coordinator.StartAsync(origin + "-" + Guid.NewGuid(), origin, parameters, evidence, () => Task.CompletedTask);
        Assert(record.Parameters.Source == source && record.Status == "failed" && backend.LastSelected == source, "Entry source was not preserved");
        Assert(record.Message.StartsWith(source == "feeder" ? "自动进稿器没有原稿" : "平板玻璃扫描失败"), "Entry message did not match its immutable request");
    }
    results.Add(new { name = origin + " 入口参数快照、来源选择与缺纸提示", result = "passed" });
}
var desktopRoot = new Node("generic-device");
desktopRoot.Children.AddRange([Item("feeder"), Item("flatbed")]);
var brotherRoot = new Node("DCP-7180DN");
brotherRoot.Children.AddRange([Item("feeder"), Item("flatbed")]);
var genericWia = new SourceBackend(desktopRoot);
var dedicatedWia = new SourceBackend(brotherRoot);
var routed = new ScanCoordinator(Path.Combine(evidence, "routing-ledger.json"), dedicatedWia, desktopBackend: genericWia);
var local = await routed.StartAsync("local-wia", "local", new ScanParameters(PaperSize: "device"), evidence, () => Task.CompletedTask);
Assert(genericWia.LastSelected == "flatbed" && dedicatedWia.LastSelected == null && local.Parameters.PaperSize == "device",
    "generic desktop request used the Brother backend or lost the driver page setting");
await routed.StartAsync("brother-panel", "panel", new ScanParameters(Source: "feeder"), evidence, () => Task.CompletedTask);
Assert(dedicatedWia.LastSelected == "feeder" && genericWia.LastSelected == "flatbed",
    "panel event followed the selected desktop scanner");
var phoneOptions = new ScanParameters(Source: "feeder", Color: "gray", Resolution: 600, Format: "jpeg");
var phoneSettings = new Settings { DesktopScannerId = "generic-device" };
var phone = await routed.StartAsync("phone-wia", "phone", phoneSettings.ForDesktopScanner(phoneOptions), evidence, () => Task.CompletedTask);
Assert(genericWia.LastSelected == "feeder" && dedicatedWia.LastSelected == "feeder" && phone.Parameters == phoneOptions with { PaperSize = "device" },
    "phone scan did not use the desktop backend or lost its request parameters");
await routed.StartAsync("brother-panel-next", "panel", new ScanParameters(), evidence, () => Task.CompletedTask);
Assert(dedicatedWia.LastSelected == "flatbed" && genericWia.LastSelected == "feeder", "phone route changed the independent Brother panel scanner");
results.Add(new { name = "电脑和手机共用 WIA，Brother 面板按独立绑定路由", result = "passed" });
Console.WriteLine("PASS desktop and phone share WIA; Brother panel remains independently routed");
Json.Save(Path.Combine(evidence, "result.json"), new { groups = results.Count, assertions, hardwareOperations = 0, results });
Console.WriteLine($"PASS {results.Count} groups, {assertions} assertions; no physical scanner access.");

sealed class Node(string name)
{
    public string Name { get; } = name;
    public Dictionary<int, object?> Properties { get; } = [];
    public List<Node> Children { get; } = [];
    public List<(int id, int value)> Writes { get; } = [];
    public bool IgnoreWrites { get; set; }
    public Action<int, int>? AfterWrite { get; set; }
    public bool Write(int id, int value, bool required)
    {
        if (!Properties.ContainsKey(id)) { if (required) throw new IOException("fixture missing property"); return false; }
        Writes.Add((id, value)); if (!IgnoreWrites) Properties[id] = value; AfterWrite?.Invoke(id, value); return true;
    }
}
sealed class SourceBackend(Node device) : IScanBackend
{
    public string? LastSelected { get; private set; }
    public Task<ScanResult> ScanAsync(string id, ScanParameters options, string outputFolder, Action<int> pageReceived, CancellationToken token)
    {
        var selection = WiaSourceSelection.Select(device, options.Source, n => n.Children, (n, key) => n.Properties.GetValueOrDefault(key), (n, key, value, required) => n.Write(key, value, required));
        LastSelected = selection.Source;
        return Task.FromResult(new ScanResult([], 0, WiaSourceSelection.DescribeError(WiaSourceSelection.PaperEmpty, options.Source)));
    }
}
