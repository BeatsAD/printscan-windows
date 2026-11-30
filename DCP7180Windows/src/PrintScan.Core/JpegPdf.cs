using System.Globalization;
using System.Text;

namespace PrintScan.Core;
public sealed record JpegPage(byte[] Bytes, int Width, int Height);
// Image-only PDF, embedding 24-bit JPEGs without a native PDF dependency.
public static class JpegPdf
{
    public static void Save(string path, IReadOnlyList<JpegPage> pages)
    {
        if (pages.Count == 0) throw new ArgumentException("没有可保存的页面。");
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var offsets = new List<long> { 0 };
        void Text(string s) => output.Write(Encoding.ASCII.GetBytes(s));
        void Obj(int number, string s) { offsets.Add(output.Position); Text($"{number} 0 obj\n{s}\nendobj\n"); }
        Text("%PDF-1.4\n%"); output.Write([0xe2, 0xe3, 0xcf, 0xd3]); Text("\n");
        Obj(1, "<< /Type /Catalog /Pages 2 0 R >>");
        Obj(2, $"<< /Type /Pages /Count {pages.Count} /Kids [" + string.Join(" ", Enumerable.Range(0, pages.Count).Select(i => $"{3 + i * 3} 0 R")) + "] >>");
        for (var i = 0; i < pages.Count; i++)
        {
            var p = pages[i]; if (p.Width <= 0 || p.Height <= 0) throw new ArgumentException("图像尺寸无效。");
            int n = 3 + i * 3;
            Obj(n, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595.276 841.89] /Resources << /XObject << /Im0 {n + 1} 0 R >> >> /Contents {n + 2} 0 R >>");
            offsets.Add(output.Position); Text($"{n + 1} 0 obj\n<< /Type /XObject /Subtype /Image /Width {p.Width} /Height {p.Height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {p.Bytes.Length} >>\nstream\n"); output.Write(p.Bytes); Text("\nendstream\nendobj\n");
            double scale = Math.Min(595.276 / p.Width, 841.89 / p.Height), width = p.Width * scale, height = p.Height * scale;
            var content = FormattableString.Invariant($"q {width:0.###} 0 0 {height:0.###} {(595.276 - width) / 2:0.###} {(841.89 - height) / 2:0.###} cm /Im0 Do Q\n");
            Obj(n + 2, $"<< /Length {Encoding.ASCII.GetByteCount(content)} >>\nstream\n{content}endstream");
        }
        long xref = output.Position; Text($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
        foreach (var offset in offsets.Skip(1)) Text(offset.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
        Text($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n"); output.Flush(true);
    }
}
