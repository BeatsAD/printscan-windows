using System.Buffers.Binary;
using System.Text;

namespace PrintScan.Core;
public sealed record PrinterStatus(string Model, string State, int QueuedJobs, int? Toner, bool AcceptingJobs);
public sealed class PrinterConnectionException(string message, Exception? inner = null) : IOException(message, inner);
public static class Ipp
{
    public static byte[] Request(string ip)
    {
        using var stream = new MemoryStream(); stream.Write([2, 0, 0, 11, 0, 0, 0, 1, 1]);
        void Attribute(byte tag, string name, string value)
        {
            var n = Encoding.UTF8.GetBytes(name); var v = Encoding.UTF8.GetBytes(value);
            stream.WriteByte(tag); stream.Write([(byte)(n.Length >> 8), (byte)n.Length]); stream.Write(n);
            stream.Write([(byte)(v.Length >> 8), (byte)v.Length]); stream.Write(v);
        }
        Attribute(0x47, "attributes-charset", "utf-8"); Attribute(0x48, "attributes-natural-language", "en");
        Attribute(0x45, "printer-uri", $"ipp://{ip}/ipp/print");
        var names = new[] { "printer-make-and-model", "printer-state", "queued-job-count", "marker-levels", "printer-is-accepting-jobs" };
        for (var i = 0; i < names.Length; i++) Attribute(0x44, i == 0 ? "requested-attributes" : "", names[i]);
        stream.WriteByte(3); return stream.ToArray();
    }
    public static Dictionary<string, byte[]> Parse(byte[] bytes)
    {
        if (bytes.Length < 9 || BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(2, 2)) >= 256 || BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(4, 4)) != 1)
            throw new IOException("打印机的 IPP 响应无效。");
        int offset = 8, depth = 0; string previous = ""; var values = new Dictionary<string, byte[]>();
        byte[] Field()
        {
            if (offset + 2 > bytes.Length) throw new FormatException("IPP 已截断。");
            int count = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(offset, 2)); offset += 2;
            if (count > bytes.Length - offset) throw new FormatException("IPP 已截断。");
            var v = bytes.AsSpan(offset, count).ToArray(); offset += count; return v;
        }
        while (offset < bytes.Length)
        {
            var tag = bytes[offset++]; if (tag == 3) return values;
            if (tag <= 15) { previous = ""; continue; }
            if (tag == 127) throw new FormatException("不支持的 IPP 扩展。");
            var name = Encoding.UTF8.GetString(Field()); var value = Field();
            if (tag == 0x34) { depth++; continue; } if (tag == 0x37) { depth = Math.Max(0, depth - 1); continue; } if (depth > 0) continue;
            if (name.Length > 0) previous = name;
            if (previous.Length > 0) values.TryAdd(previous, value);
        }
        throw new FormatException("IPP 缺少结束标记。");
    }
    public static async Task<PrinterStatus> StatusAsync(string host)
    {
        var ip = Settings.ValidateIp(host);
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(8) };
        using var body = new ByteArrayContent(Request(ip)); body.Headers.ContentType = new("application/ipp");
        byte[] data;
        try
        {
            using var response = await client.PostAsync($"http://{ip}:631/ipp/print", body);
            response.EnsureSuccessStatusCode();
            data = await response.Content.ReadAsByteArrayAsync();
        }
        catch (OperationCanceledException ex)
        { throw new PrinterConnectionException($"连接 {ip} 超时。请确认打印机已开机、电脑能访问打印机，并核对地址后重新检测。", ex); }
        catch (HttpRequestException ex) when (ex.StatusCode != null)
        { throw new PrinterConnectionException($"{ip} 的打印服务拒绝了检测。请核对打印机地址和设备的 IPP 设置。", ex); }
        catch (HttpRequestException ex)
        { throw new PrinterConnectionException($"无法连接打印机 {ip}。请检查打印机电源、网络和地址，再检测连接。", ex); }
        catch (IOException ex)
        { throw new PrinterConnectionException($"读取打印机 {ip} 的状态时连接中断。请检查设备与网络，再检测连接。", ex); }
        Dictionary<string, byte[]> values;
        try
        {
            if (data.Length > 1048576) throw new IOException("IPP 响应过长。");
            values = Parse(data);
        }
        catch (Exception ex) when (ex is IOException or FormatException)
        { throw new PrinterConnectionException($"{ip} 的打印服务响应不正确。请核对地址是否属于 Brother DCP-7180DN。", ex); }
        var model = values.TryGetValue("printer-make-and-model", out var m) ? Encoding.UTF8.GetString(m) : "未知型号";
        if (!model.Contains("DCP-7180DN", StringComparison.OrdinalIgnoreCase))
            throw new PrinterConnectionException($"{ip} 的设备型号为 {model}。请在设置中填写 Brother DCP-7180DN 的地址。");
        int Number(string key, int fallback) => values.TryGetValue(key, out var v) && v.Length == 4 ? BinaryPrimitives.ReadInt32BigEndian(v) : fallback;
        var toner = Number("marker-levels", -1);
        return new(model, Number("printer-state", 0) switch { 3 => "准备就绪", 4 => "正在打印", 5 => "已暂停", _ => "状态未知" }, Number("queued-job-count", 0), toner >= 0 ? toner : null,
            values.TryGetValue("printer-is-accepting-jobs", out var a) && a.Length == 1 && a[0] != 0);
    }
}
