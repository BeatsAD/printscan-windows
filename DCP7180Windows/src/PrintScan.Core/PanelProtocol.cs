using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace PrintScan.Core;

public static class PanelProtocol
{
    public const int Port = 54925;
    public const string RegisterOid = "1.3.6.1.4.1.2435.2.3.9.2.11.1.1.0", RemoveOid = "1.3.6.1.4.1.2435.2.3.9.2.11.1.2.0";
    public static byte[] Registration(string name, string host, int port = Port)
    {
        Settings.ValidateIp(host, allowLoopback: true);
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        if (string.IsNullOrWhiteSpace(name) || name.Length > 15 || name.Any(c => c < 32 || c > 126 || "\";\\=".Contains(c)))
            throw new ArgumentException("面板名称需为 1–15 个英文字符或数字，不可包含引号、分号、反斜线或等号。");
        return Encoding.ASCII.GetBytes($"TYPE=BR;BUTTON=SCAN;USER=\"{name}\";FUNC=FILE;HOST={host}:{port};APPNUM=4;DURATION=360;CC=0;");
    }
    public sealed record Event(bool Renew, string Fingerprint);
    public static Event ParseEvent(byte[] data)
    {
        if (data.Length is < 5 or > 256) throw new FormatException("面板报文长度无效。");
        var end = Array.IndexOf(data, (byte)0, 4);
        if (end >= 0) { if (data.AsSpan(end).ContainsAnyExcept((byte)0)) throw new FormatException("报文尾部无效。"); }
        else
        {
            if (BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(1, 2)) != data.Length + 1 || data[^1] != (byte)';') throw new FormatException("报文已截断。");
            end = data.Length;
        }
        var text = new UTF8Encoding(false, true).GetString(data, 4, end - 4);
        if (text.Any(c => c < 32 || c == 127)) throw new FormatException("报文字符无效。");
        var hash = Convert.ToHexString(SHA256.HashData(data));
        if (data[0] == 1 && data[3] is 1 or 2) return new(true, hash);
        if (data[0] != 2 || data[3] is not (0x20 or 0x30)) throw new FormatException("不支持的面板事件。");
        var apps = text.Split(';').Where(x => x.StartsWith("APPNUM=", StringComparison.Ordinal)).ToArray();
        if (apps.Length != 1 || apps[0] != "APPNUM=4") throw new FormatException("面板事件不属于文件扫描。");
        return new(false, hash);
    }
}

public static class Snmp
{
    public static byte[] Tlv(byte tag, byte[] value)
    {
        byte[] length = value.Length < 128 ? [(byte)value.Length] : value.Length <= 255 ? [0x81, (byte)value.Length] : [0x82, (byte)(value.Length >> 8), (byte)value.Length];
        return [tag, ..length, ..value];
    }
    static byte[] Integer(int value)
    {
        if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));
        var bytes = new List<byte>(); do { bytes.Insert(0, (byte)(value & 255)); value >>= 8; } while (value != 0);
        if (bytes[0] > 127) bytes.Insert(0, 0);
        return Tlv(2, bytes.ToArray());
    }
    static byte[] Oid(string text)
    {
        var parts = text.Split('.').Select(uint.Parse).ToArray();
        var bytes = new List<byte> { checked((byte)(parts[0] * 40 + parts[1])) };
        foreach (var part in parts.Skip(2)) { var v = part; var group = new List<byte> { (byte)(v & 127) }; while ((v >>= 7) > 0) group.Insert(0, (byte)((v & 127) | 128)); bytes.AddRange(group); }
        return bytes.ToArray();
    }
    public static byte[] Request(int id, string oid, byte[]? value, string community = "internal") => Tlv(0x30,
        [..Integer(0), ..Tlv(4, Encoding.ASCII.GetBytes(community)), ..Tlv(value == null ? (byte)0xa0 : (byte)0xa3,
        [..Integer(id), ..Integer(0), ..Integer(0), ..Tlv(0x30, Tlv(0x30, [..Tlv(6, Oid(oid)), ..Tlv(value == null ? (byte)5 : (byte)4, value ?? [])]))])]);
    public static void Check(byte[] data, int id, string oid, byte[]? value, string community = "internal")
    {
        if (data.Length > 4096) throw new FormatException("SNMP 报文过长。");
        var root = new Reader(data); var msg = new Reader(root.Take(0x30)); root.End();
        if (msg.Number() != 0 || !msg.Take(4).SequenceEqual(Encoding.ASCII.GetBytes(community))) throw new FormatException("SNMP 版本或群组不符。");
        var pdu = new Reader(msg.Take(0xa2)); msg.End();
        if (pdu.Number() != id) throw new FormatException("SNMP 请求编号不符。");
        var status = pdu.Number(); pdu.Number();
        if (status != 0) throw new IOException($"打印机拒绝面板操作（SNMP {status}）。");
        var bindings = new Reader(pdu.Take(0x30)); pdu.End(); var binding = new Reader(bindings.Take(0x30)); bindings.End();
        if (!binding.Take(6).SequenceEqual(Oid(oid))) throw new FormatException("SNMP OID 不符。");
        if (value != null) { if (!binding.Take(4).SequenceEqual(value)) throw new FormatException("打印机未确认本次注册内容。"); }
        else binding.Any();
        binding.End();
    }
    sealed class Reader(byte[] bytes)
    {
        int offset;
        public (byte Tag, byte[] Value) Any()
        {
            if (offset + 2 > bytes.Length) throw new FormatException("SNMP 已截断。");
            var tag = bytes[offset++]; int size = bytes[offset++];
            if ((size & 128) != 0)
            {
                var count = size & 127;
                if (count is < 1 or > 2 || offset + count > bytes.Length || bytes[offset] == 0) throw new FormatException("SNMP 长度无效。");
                size = 0; for (var i = 0; i < count; i++) size = (size << 8) | bytes[offset++];
                if (size < 128) throw new FormatException("SNMP 长度无效。");
            }
            if (size > bytes.Length - offset) throw new FormatException("SNMP 已截断。");
            var result = bytes.AsSpan(offset, size).ToArray(); offset += size; return (tag, result);
        }
        public byte[] Take(byte tag) { var result = Any(); return result.Tag == tag ? result.Value : throw new FormatException("SNMP 类型无效。"); }
        public int Number() { var data = Take(2); if (data.Length is < 1 or > 4 || data[0] > 127) throw new FormatException("SNMP 整数无效。"); return data.Aggregate(0, (n, b) => (n << 8) | b); }
        public void End() { if (offset != bytes.Length) throw new FormatException("SNMP 尾部无效。"); }
    }
}
