using IP2Region.Net.XDB;
using IPInfo.Services;
using System.Net;
using System.Net.Sockets;
using static System.Buffers.Binary.BinaryPrimitives;

namespace IPInfo.Providers;

internal sealed class Ip2RegionProvider : ICombinedProvider, IDisposable
{
    private readonly LocalDatabase<Searcher> _ipv4;
    private readonly LocalDatabase<Searcher> _ipv6;

    public Ip2RegionProvider(ProviderDefinition definition, ILogger logger, DatabaseStorage storage)
    {
        _ipv4 = Open(AddressFamily.InterNetwork);
        _ipv6 = Open(AddressFamily.InterNetworkV6);

        LocalDatabase<Searcher> Open(AddressFamily family) =>
            storage.Open(Id, definition.Files.Single(file => file.Family == family), ".xdb",
                path => OpenSearcher(path, family), logger);
    }

    public string Id => ProviderIds.Ip2Region;
    public bool Supports(AddressFamily family) =>
        family is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6;

    public bool IsAvailableFor(AddressFamily family) => family switch
    {
        AddressFamily.InterNetwork => _ipv4.IsAvailable,
        AddressFamily.InterNetworkV6 => _ipv6.IsAvailable,
        _ => false
    };

    public IReadOnlyList<DbFileInfo> GetFileInfos() => [_ipv4.Info, _ipv6.Info];

    public ProviderRecord LookupBoth(IPAddress address)
    {
        var database = address.AddressFamily == AddressFamily.InterNetwork ? _ipv4 : _ipv6;
        return Parse(database.Read(reader => reader.Search(address)));
    }

    internal static ProviderRecord Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new(null, null);
        var fields = raw.Split('|', StringSplitOptions.TrimEntries);
        if (fields.Length != 5) throw new InvalidDataException("Expected five ip2region fields.");

        static PlaceName? Name(string field) => field is "" or "0" ? null : new PlaceName(field);

        var code = fields[4];
        var location = new LocationRecord
        {
            Country = Name(fields[0]),
            Region = Name(fields[1]),
            City = Name(fields[2]),
            CountryCode = code.Length == 2 && code.All(char.IsAsciiLetter) ? code.ToUpperInvariant() : null
        };
        var hasLocation = location.CountryCode is not null || location.Country is not null ||
                          location.Region is not null || location.City is not null;
        return new(hasLocation ? location : null, fields[3] is "" or "0" ? null : new NetworkRecord(Isp: fields[3]));
    }

    internal static Searcher OpenSearcher(string path, AddressFamily family)
    {
        using var file = File.OpenRead(path);
        Validate(file, family == AddressFamily.InterNetwork ? 4 : 6);
        // Sharing a VectorIndex searcher races on its file position in 3.0.2.
        var reader = new Searcher(CachePolicy.Content, path);
        try
        {
            var probe = family == AddressFamily.InterNetwork ? "8.8.8.8" : "2001:4860:4860::8888";
            Parse(reader.Search(probe));
            return reader;
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    private static void Validate(Stream stream, int version)
    {
        const int headerSize = 256;
        const int vectorSize = 65536 * 8;
        const int dataStart = headerSize + vectorSize;
        var stride = version == 4 ? 14 : 38;
        Span<byte> header = stackalloc byte[headerSize];
        stream.ReadExactly(header);
        var first = ReadUInt32LittleEndian(header[8..]);
        var last = ReadUInt32LittleEndian(header[12..]);
        if (ReadUInt16LittleEndian(header) != 3 || ReadUInt16LittleEndian(header[16..]) != version ||
            ReadUInt16LittleEndian(header[18..]) != 4 || first <= dataStart || first > last ||
            (last - first) % stride != 0 || last + (long)stride != stream.Length || stream.Length > Array.MaxLength)
            throw new InvalidDataException("Invalid XDB header, family or segment range.");

        // Vectors use exclusive ends. The header points to the start of the last segment.
        Span<byte> buffer = stackalloc byte[8192];
        var hasVector = false;
        for (var remaining = vectorSize; remaining > 0; remaining -= buffer.Length)
        {
            stream.ReadExactly(buffer);
            for (var i = 0; i < buffer.Length; i += 8)
            {
                var start = ReadUInt32LittleEndian(buffer[i..]);
                var end = ReadUInt32LittleEndian(buffer[(i + 4)..]);
                if (start == 0 && end == 0) continue;
                hasVector = true;
                if (start < first || end <= start || end > stream.Length ||
                    (start - first) % stride != 0 || (end - first) % stride != 0)
                    throw new InvalidDataException("Invalid XDB vector.");
            }
        }

        if (!hasVector) throw new InvalidDataException("Empty XDB vector table.");
        stream.Position = first;
        while (stream.Position < stream.Length)
        {
            var count = (int)Math.Min(buffer.Length / stride * stride, stream.Length - stream.Position);
            stream.ReadExactly(buffer[..count]);
            for (var i = stride - 6; i < count; i += stride)
            {
                var length = ReadUInt16LittleEndian(buffer[i..]);
                var offset = ReadUInt32LittleEndian(buffer[(i + 2)..]);
                if (length == 0 || offset < dataStart || offset + (long)length > first)
                    throw new InvalidDataException("Invalid XDB data pointer.");
            }
        }
    }

    public void Dispose()
    {
        _ipv4.Dispose();
        _ipv6.Dispose();
    }
}
