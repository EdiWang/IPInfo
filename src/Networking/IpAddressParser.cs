using System.Diagnostics.CodeAnalysis;
using System.Net;

namespace IPInfo.Networking;

internal static class IpAddressParser
{
    public static IPAddress Normalize(IPAddress address) =>
        address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    public static bool TryParse(ReadOnlySpan<char> value, [NotNullWhen(true)] out IPAddress? address)
    {
        address = null;
        // IPAddress accepts legacy numeric IPv4, bracketed endpoints and scope IDs.
        if (value.Length is < 2 or > 45 || value.ContainsAnyExcept("0123456789abcdefABCDEF.:"))
            return false;

        var lastColon = value.LastIndexOf(':');
        var tail = value[(lastColon + 1)..];
        if (lastColon < 0 || tail.Contains('.'))
        {
            var count = 0;
            foreach (var range in tail.Split('.'))
            {
                var part = tail[range];
                if (part.Length is < 1 or > 3 || (part.Length > 1 && part[0] == '0') ||
                    part.ContainsAnyExceptInRange('0', '9')) return false;
                count++;
            }
            if (count != 4) return false;
        }

        if (!IPAddress.TryParse(value, out var parsed)) return false;
        address = Normalize(parsed);
        return true;
    }

    public static bool TryNetwork(string value, out IPNetwork network)
    {
        network = default;
        var slash = value.IndexOf('/');
        if (slash < 0 || !TryParse(value.AsSpan(0, slash), out var ip) ||
            !IPNetwork.TryParse(value, out var parsed)) return false;

        var prefix = parsed.PrefixLength;
        if (parsed.BaseAddress.IsIPv4MappedToIPv6) prefix -= 96;
        if (prefix < 0) return false;
        network = new IPNetwork(ip, prefix);
        return true;
    }
}
