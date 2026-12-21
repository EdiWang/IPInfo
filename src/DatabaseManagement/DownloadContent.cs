using IPInfo.Providers;
using IPInfo.Services;
using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;

namespace IPInfo.DatabaseManagement;

internal static class DownloadContent
{
    internal const long DownloadLimit = 256L << 20;
    internal const long ExpandedLimit = 512L << 20;

    public static async Task<byte[]> MetadataAsync(HttpContent content, CancellationToken token)
    {
        using var output = new MemoryStream();
        await CopyHttpAsync(content, output, 1 << 20, token);
        return output.ToArray();
    }

    public static async Task SaveAsync(HttpContent content, string path, bool gzip, CancellationToken token)
    {
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (!gzip)
        {
            await CopyHttpAsync(content, output, DownloadLimit, token);
            return;
        }

        // GZipStream can return EOF for a missing footer. Check ISIZE explicitly
        // in addition to the decoder's CRC check. No archive paths are extracted.
        await using var compressed = new FileStream(path + ".gz", FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        await CopyHttpAsync(content, compressed, DownloadLimit, token);
        if (compressed.Length < 18) throw new InvalidDataException();
        compressed.Seek(-4, SeekOrigin.End);
        var footer = new byte[4];
        await compressed.ReadExactlyAsync(footer, token);
        var expected = BinaryPrimitives.ReadUInt32LittleEndian(footer);
        if (expected == 0 || expected > ExpandedLimit) throw new InvalidDataException();
        compressed.Position = 0;
        await using var decoder = new GZipStream(compressed, CompressionMode.Decompress, leaveOpen: true);
        if (await CopyAsync(decoder, output, ExpandedLimit, token) != expected)
            throw new InvalidDataException("Incomplete gzip stream.");
    }

    private static async Task CopyHttpAsync(HttpContent content, Stream output, long limit, CancellationToken token)
    {
        var length = content.Headers.ContentLength;
        if (length > limit) throw new InvalidDataException("Content too large.");
        await using var input = await content.ReadAsStreamAsync(token);
        var received = await CopyAsync(input, output, limit, token);
        if (received == 0 || length.HasValue && received != length.Value) throw new InvalidDataException();
    }

    internal static async Task<long> CopyAsync(Stream input, Stream output, long limit, CancellationToken token)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(65536);
        long total = 0;
        try
        {
            int count;
            while ((count = await input.ReadAsync(buffer.AsMemory(), token)) > 0)
            {
                total += count;
                if (total > limit) throw new InvalidDataException("Size limit exceeded.");
                await output.WriteAsync(buffer.AsMemory(0, count), token);
            }
            return total;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public static async Task<string> HashAsync(string path, string? sha1, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        if (sha1 is not null)
        {
            // DB-IP publishes SHA-1 of the uncompressed MMDB.
            var digest = await SHA1.HashDataAsync(stream, token);
            if (!Convert.ToHexString(digest).Equals(sha1, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Publisher checksum mismatch.");
            stream.Position = 0;
        }
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, token));
    }

    public static long Validate(UpdateTarget target, string path)
    {
        if (target.Monthly)
        {
            using var reader = DbIpProvider.Open(path, target.Provider);
            return reader.Metadata.BuildDate.Ticks;
        }
        if (target.Provider == ProviderIds.Ip2Region)
        {
            using var reader = Ip2RegionProvider.OpenSearcher(path, target.File.Family);
            using var file = File.OpenRead(path);
            Span<byte> header = stackalloc byte[8];
            file.ReadExactly(header);
            return BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        }

        if (new FileInfo(path).Length < QqwryDbProvider.MinValidFileSizeBytes) throw new InvalidDataException();
        var db = new QqwryDb(path);
        db.ValidateIndex();
        db.Query(IPAddress.Parse("8.8.8.8"));
        return 0;
    }
}
