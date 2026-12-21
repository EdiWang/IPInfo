using System.Text;
using static System.Buffers.Binary.BinaryPrimitives;

namespace IPInfo.Tests;

// Small synthetic databases exercise the actual decoders without external data.
internal sealed class ReaderFixtures : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("IPInfo-");
    public string Root => _root.FullName;

    public string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(Root, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    public void Dispose() => _root.Delete(recursive: true);

    public static byte[] Xdb(int family, string text)
    {
        const int data = 256 + 65536 * 8;
        var bytes = Encoding.UTF8.GetBytes(text);
        var first = data + bytes.Length;
        var addressSize = family == 4 ? 4 : 16;
        var result = new byte[first + 2 * addressSize + 6];
        result[0] = 3;
        result[2] = 1;
        WriteInt32LittleEndian(result.AsSpan(8), first);
        WriteInt32LittleEndian(result.AsSpan(12), first);
        result[16] = (byte)family;
        result[18] = 4;
        for (var i = 256; i < data; i += 8)
        {
            WriteInt32LittleEndian(result.AsSpan(i), first);
            WriteInt32LittleEndian(result.AsSpan(i + 4), result.Length);
        }

        bytes.CopyTo(result, data);
        result.AsSpan(first + addressSize, addressSize).Fill(255);
        WriteUInt16LittleEndian(result.AsSpan(result.Length - 6), (ushort)bytes.Length);
        WriteInt32LittleEndian(result.AsSpan(result.Length - 4), data);
        return result;
    }

    public static byte[] XdbWithEmptyRange(int family, string text)
    {
        var original = Xdb(family, text);
        var addressSize = family == 4 ? 4 : 16;
        var stride = 2 * addressSize + 6;
        var first = ReadInt32LittleEndian(original.AsSpan(8));
        var result = new byte[original.Length + stride];
        original.CopyTo(result, 0);
        original.AsSpan(first, stride).CopyTo(result.AsSpan(first + stride));
        WriteInt32LittleEndian(result.AsSpan(12), first + stride);
        for (var i = 256; i < 256 + 65536 * 8; i += 8)
            WriteInt32LittleEndian(result.AsSpan(i + 4), result.Length);

        // Split the full address space into an empty lower half and a named upper half.
        if (family == 4)
        {
            result.AsSpan(first + addressSize, addressSize).Fill(255);
            result[first + 2 * addressSize - 1] = 127;
            result[first + stride] = 0;
            result[first + stride + addressSize - 1] = 128;
        }
        else
        {
            result.AsSpan(first + addressSize, addressSize).Fill(255);
            result[first + addressSize] = 127;
            result[first + stride] = 128;
            result.AsSpan(first + stride + 1, addressSize - 1).Clear();
        }
        WriteUInt16LittleEndian(result.AsSpan(first + 2 * addressSize), 0);
        WriteInt32LittleEndian(result.AsSpan(first + 2 * addressSize + 2), first);
        return result;
    }

    public static byte[] City(string type = "DBIP-City-Lite", int family = 6, bool hit = true,
        double latitude = 0, double longitude = -90)
    {
        var data = Map(
            ("continent", Map(("code", Text("AS")), ("names", Names("Asia", "亚洲")))),
            ("country", Map(("iso_code", Text("CN")), ("names", Names("China", "中国")))),
            ("subdivisions", ArrayOf(Map(("names", Names("Zhejiang", "浙江省"))),
                Map(("names", Names("District", "区"))))),
            ("city", Map(("names", Names("Hangzhou", "杭州市")))),
            ("location", Map(("latitude", Number(latitude)), ("longitude", Number(longitude)))));
        return Mmdb(type, family, data, hit);
    }

    public static byte[] Asn(string type = "DBIP-ASN-Lite (compat=GeoLite2-ASN)", bool hit = true) =>
        Mmdb(type, 6, Map(("autonomous_system_number", UInt32(uint.MaxValue)),
            ("autonomous_system_organization", Text("Test ISP"))), hit);

    private static byte[] Mmdb(string type, int family, byte[] data, bool hit)
    {
        // One 24-bit tree node, then the 16-byte separator. Pointer 1 means no record.
        byte pointer = hit ? (byte)17 : (byte)1;
        var metadata = Map(
            ("binary_format_major_version", UInt16(2)),
            ("binary_format_minor_version", UInt16(0)),
            ("build_epoch", [4, 2, 0x65, 0x53, 0xf1, 0]),
            ("database_type", Text(type)),
            ("description", Map(("en", Text("Synthetic fixture")))),
            ("ip_version", UInt16(family)),
            ("languages", ArrayOf(Text("en"), Text("zh-CN"))),
            ("node_count", UInt32(1)),
            ("record_size", UInt16(24)));
        return [0, 0, pointer, 0, 0, pointer, .. new byte[16], .. data,
            0xab, 0xcd, 0xef, .. "MaxMind.com"u8, .. metadata];
    }

    private static byte[] Text(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return bytes.Length < 29 ? [(byte)(0x40 + bytes.Length), .. bytes] :
            [0x5d, checked((byte)(bytes.Length - 29)), .. bytes];
    }

    private static byte[] UInt16(int value) => [0xa1, checked((byte)value)];

    private static byte[] UInt32(uint value)
    {
        var bytes = new byte[5];
        bytes[0] = 0xc4;
        WriteUInt32BigEndian(bytes.AsSpan(1), value);
        return bytes;
    }

    private static byte[] Number(double value)
    {
        var bytes = new byte[9];
        bytes[0] = 0x68;
        WriteDoubleBigEndian(bytes.AsSpan(1), value);
        return bytes;
    }

    private static byte[] Names(string en, string zh) => Map(("en", Text(en)), ("zh-CN", Text(zh)));

    private static byte[] ArrayOf(params byte[][] entries) =>
        [(byte)entries.Length, 4, .. entries.SelectMany(entry => entry)];

    private static byte[] Map(params (string Key, byte[] Value)[] entries)
    {
        var bytes = new List<byte> { (byte)(0xe0 + entries.Length) };
        foreach (var (key, value) in entries)
        {
            bytes.AddRange(Text(key));
            bytes.AddRange(value);
        }
        return bytes.ToArray();
    }
}
