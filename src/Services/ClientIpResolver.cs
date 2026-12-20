using IPInfo.Configuration;
using IPInfo.Networking;
using System.Net;

namespace IPInfo.Services;

internal sealed class ClientIpResolver(ProxyOptions options)
{
    private readonly HashSet<IPAddress> _proxies = options.KnownProxies
        .Select(ip => IpAddressParser.Normalize(IPAddress.Parse(ip))).ToHashSet();
    private readonly IPNetwork[] _networks = options.KnownNetworks.Select(value =>
        IpAddressParser.TryNetwork(value, out var network) ? network :
            throw new InvalidOperationException("Invalid trusted network.")).ToArray();

    public ClientIpResolution? ResolveClientIp(HttpContext context)
    {
        var peer = context.Connection.RemoteIpAddress;
        var current = peer is null ? null : IpAddressParser.Normalize(peer);
        var headers = context.Request.Headers["X-Forwarded-For"];
        if (options.Mode == ProxyMode.TrustAll && headers.Count > 0)
        {
            var first = headers[0].AsSpan();
            var comma = first.IndexOf(',');
            if (IpAddressParser.TryParse((comma < 0 ? first : first[..comma]).Trim(), out var ip))
                current = ip;
        }
        else if (options.Mode == ProxyMode.Trusted && current is not null)
        {
            // Preserve empty hops and header order. Never skip past an invalid hop.
            var remaining = options.ForwardLimit;
            for (var i = headers.Count - 1; i >= 0; i--)
            {
                var line = headers[i].AsSpan();
                while (true)
                {
                    if (remaining-- == 0 || !IsTrusted(current)) return ClientIpResolution.From(current);
                    var comma = line.LastIndexOf(',');
                    if (!IpAddressParser.TryParse(line[(comma + 1)..].Trim(), out var ip))
                        return ClientIpResolution.From(current);
                    current = ip;
                    if (comma < 0) break;
                    line = line[..comma];
                }
            }
        }
        return current is null ? null : ClientIpResolution.From(current);
    }

    private bool IsTrusted(IPAddress ip) =>
        _proxies.Contains(ip) || _networks.Any(network => network.Contains(ip));
}
