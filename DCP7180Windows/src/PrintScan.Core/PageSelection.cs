using System.Globalization;

namespace PrintScan.Core;

public readonly record struct PageInterval(int First, int Last);
public sealed record PageSelection(IReadOnlyList<PageInterval> Intervals, long Count, string Canonical)
{
    public const int MaxInputLength = 4096;
    public static PageSelection Parse(string? text, int pageCount)
    {
        if (pageCount < 1) throw new ArgumentException("文档页数尚未就绪。");
        text = (text ?? "").Trim().Replace('，', ',');
        if (text is "" or "全部") return new(Array.AsReadOnly(new[] { new PageInterval(1, pageCount) }), pageCount, "全部");
        if (text.Length > MaxInputLength) throw new ArgumentException("页码范围过长，请简化输入。");
        var ranges = new List<PageInterval>();
        foreach (var part in text.Split(','))
        {
            var ends = part.Trim().Split('-');
            if (ends.Length is < 1 or > 2 || !Number(ends[0], out int first) ||
                !Number(ends[^1], out int last) || first < 1 || last < first || last > pageCount)
                throw new ArgumentException($"请输入 1–{pageCount} 页内的有效范围，例如 1-4, 6。");
            ranges.Add(new(first, last));
        }
        var merged = new List<PageInterval>();
        foreach (var range in ranges.OrderBy(x => x.First).ThenBy(x => x.Last))
        {
            if (merged.Count > 0 && (long)range.First <= (long)merged[^1].Last + 1)
                merged[^1] = new(merged[^1].First, Math.Max(merged[^1].Last, range.Last));
            else merged.Add(range);
        }
        long count = merged.Sum(x => (long)x.Last - x.First + 1);
        string canonical = string.Join(",", merged.Select(x => x.First == x.Last ? x.First.ToString(CultureInfo.InvariantCulture) : $"{x.First}-{x.Last}"));
        return new(merged.AsReadOnly(), count, canonical);
    }
    static bool Number(string text, out int value) => int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value);
    public string PrintArgument => Canonical == "全部" ? "" : Canonical;
}
