using PrintScan.Core;

namespace PrintScan.App;

internal sealed record WiaSelectedSource<T>(T Item, string Source, string Method, string? Category, int? RootSelection);

// The policy is independent of COM so both legacy and categorized driver trees
// can be exercised without a printer. The worker supplies the real WIA adapter.
internal static class WiaSourceSelection
{
    public const int HandlingCapabilities = 3086;
    public const int HandlingSelect = 3088;
    public const int ItemCategory = 4125;
    public const int PaperEmpty = unchecked((int)0x80210003);
    public const string FlatbedCategory = "FB607B1F-43F3-488B-855B-FB703EC342A6";
    public const string FeederCategory = "FE131934-F84C-42AD-8DA4-6129CDDD7288";

    public static string Name(string source) => source switch
    {
        "flatbed" => "平板玻璃",
        "feeder" => "自动进稿器",
        _ => throw new ArgumentException("扫描来源无效。")
    };

    public static WiaSelectedSource<T> Select<T>(T device, string source, Func<T, IEnumerable<T>> children,
        Func<T, int, object?> read, Func<T, int, int, bool, bool> write, bool allowFixedFlatbed = false) where T : class
    {
        string name = Name(source), wanted = source == "feeder" ? FeederCategory : FlatbedCategory;
        int expected = source == "feeder" ? 1 : 2;
        string? Category(T node) => Convert.ToString(read(node, ItemCategory))?.Trim('{', '}');
        bool IsSource(T node) => IsCategory(Category(node), FlatbedCategory) || IsCategory(Category(node), FeederCategory);
        int? RootMode() => read(device, HandlingSelect) is { } value ? Convert.ToInt32(value) : null;
        var items = children(device).ToList();
        int? rootMode = RootMode();
        // WIA 2 selects a source item, not FEEDER/FLATBED flags. A root exposing
        // those legacy source bits still needs its context reset on every scan.
        bool legacy = rootMode != null && (!items.Any(IsSource) || (rootMode.Value & 3) != 0);
        if (legacy)
        {
            if (!write(device, HandlingSelect, expected, true) || RootMode() is not { } actual || (actual & 3) != expected)
                throw new ScanFailureException(ScanFailureCode.Driver, $"扫描驱动未切换到{name}。请核对来源和扫描仪驱动后再扫描。");
            // A source change can replace or reorder the legacy child items.
            items = children(device).ToList();
            rootMode = RootMode();
        }
        T? item = items.FirstOrDefault(node => IsCategory(Category(node), wanted));
        if (item == null && legacy && !items.Any(IsSource)) item = items.FirstOrDefault();
        bool fixedFlatbed = false;
        // A legacy flatbed-only driver can omit a configurable source selector.
        if (item == null && allowFixedFlatbed && source == "flatbed" && rootMode == null &&
            items.Count == 1 && string.IsNullOrEmpty(Category(items[0])) && HasOnlyFlatbed(device, read))
        {
            item = items[0];
            fixedFlatbed = true;
        }
        if (item == null)
            throw new ScanFailureException(ScanFailureCode.Driver, $"扫描驱动没有提供{name}来源。请检查所选扫描仪和驱动。");
        if (!legacy && source == "feeder") write(item, HandlingSelect, 32, false); // WIA 2 FRONT_ONLY.
        var selected = new WiaSelectedSource<T>(item, source, legacy ? "legacy-root" : fixedFlatbed ? "fixed-flatbed" : "category-item", Category(item), rootMode);
        Verify(selected, device, read);
        return selected;
    }

    public static void Verify<T>(WiaSelectedSource<T> selected, T device, Func<T, int, object?> read) where T : class
    {
        string wanted = selected.Source == "feeder" ? FeederCategory : FlatbedCategory;
        string? category = Convert.ToString(read(selected.Item, ItemCategory))?.Trim('{', '}');
        bool wrongCategory = selected.Method == "category-item" ? !IsCategory(category, wanted)
            : (IsCategory(category, FlatbedCategory) || IsCategory(category, FeederCategory)) && !IsCategory(category, wanted);
        bool wrongRoot = selected.Method == "legacy-root" && (read(device, HandlingSelect) is not { } actual || (Convert.ToInt32(actual) & 3) != (selected.Source == "feeder" ? 1 : 2));
        bool fixedSourceChanged = selected.Method == "fixed-flatbed" &&
            (!HasOnlyFlatbed(device, read) || read(device, HandlingSelect) != null || !string.IsNullOrEmpty(category));
        if (wrongCategory || wrongRoot || fixedSourceChanged)
            throw new ScanFailureException(ScanFailureCode.Driver, $"扫描驱动的实际来源与所选{Name(selected.Source)}不一致。请检查扫描仪驱动后再扫描。");
    }

    static bool HasOnlyFlatbed<T>(T device, Func<T, int, object?> read) =>
        read(device, HandlingCapabilities) is { } value && (Convert.ToInt32(value) & 3) == 2;

    static bool IsCategory(string? actual, string wanted) => string.Equals(actual, wanted, StringComparison.OrdinalIgnoreCase);

    public static bool IsEndOfFeeder(string source, int pages, int hresult) => source == "feeder" && pages > 0 && hresult == PaperEmpty;

    public static string DescribeError(int hresult, string? source) => hresult switch
    {
        PaperEmpty when source == "feeder" => "自动进稿器没有原稿，请放好纸张后重试。",
        PaperEmpty when source == "flatbed" => "平板玻璃扫描失败：驱动返回进稿器缺纸（0x80210003）。请检查扫描来源和扫描仪驱动后重试。",
        unchecked((int)0x80210006) => "扫描仪忙碌，请等待设备空闲后重试。",
        unchecked((int)0x80210002) => "驱动报告卡纸。请检查进稿器和设备面板，清除卡纸后再扫描。",
        unchecked((int)0x80210005) => "扫描仪离线，请检查电源和连接。",
        unchecked((int)0x8021000A) => "无法与扫描仪通信。请确认设备已开机，并检查 USB 或网络连接后重试。",
        unchecked((int)0x8021000D) => "扫描仪正在被其他程序使用。请关闭使用扫描仪的窗口，或等当前任务完成后重试。",
        unchecked((int)0x80210016) => "扫描盖未关闭。",
        _ => $"{(source == null ? "查找扫描仪失败" : Name(source) + "扫描失败")}。请检查设备并在电脑上查看诊断（0x{hresult:X8}）。"
    };
}
