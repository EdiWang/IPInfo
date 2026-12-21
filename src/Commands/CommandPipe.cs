using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace IPInfo.Commands;

internal sealed class CommandPipe(string? instance)
{
    private const int MaxMessage = 64 * 1024;
    public string Name { get; } = "ipinfo-" + Convert.ToHexStringLower(SHA256.HashData(
        Encoding.UTF8.GetBytes($"{Environment.UserName}|{AppContext.BaseDirectory}|{instance}")))[..24];

    public const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;

    public static async Task WriteAsync<T>(Stream stream, T value, CancellationToken token)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(value, JsonSerializerOptions.Web);
        if (data.Length > MaxMessage) throw new InvalidDataException();
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, data.Length);
        await stream.WriteAsync(header, token);
        await stream.WriteAsync(data, token);
    }

    public static async Task<T> ReadAsync<T>(Stream stream, CancellationToken token) where T : class
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, token);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is <= 0 or > MaxMessage) throw new InvalidDataException();
        var data = new byte[length];
        await stream.ReadExactlyAsync(data, token);
        return JsonSerializer.Deserialize<T>(data, JsonSerializerOptions.Web) ?? throw new InvalidDataException();
    }
}
