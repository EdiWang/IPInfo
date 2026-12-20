using System.Net;
using System.Net.Sockets;

namespace IPInfo.Networking;

internal static class IpClassifier
{
    // IANA IPv4/IPv6 special-purpose registries. First match wins, so list
    // globally reachable exceptions before the enclosing reserved prefixes.
    private static readonly (IPNetwork Range, string Type)[] V4 =
    [
        (IPNetwork.Parse("0.0.0.0/32"), "unspecified"),
        (IPNetwork.Parse("0.0.0.0/8"), "reserved"),
        (IPNetwork.Parse("10.0.0.0/8"), "private"),
        (IPNetwork.Parse("100.64.0.0/10"), "shared"),
        (IPNetwork.Parse("127.0.0.0/8"), "loopback"),
        (IPNetwork.Parse("169.254.0.0/16"), "linkLocal"),
        (IPNetwork.Parse("172.16.0.0/12"), "private"),
        (IPNetwork.Parse("192.0.0.9/32"), "public"),
        (IPNetwork.Parse("192.0.0.10/32"), "public"),
        (IPNetwork.Parse("192.0.0.0/24"), "reserved"),
        (IPNetwork.Parse("192.0.2.0/24"), "documentation"),
        (IPNetwork.Parse("192.88.99.0/24"), "reserved"),
        (IPNetwork.Parse("192.168.0.0/16"), "private"),
        (IPNetwork.Parse("198.18.0.0/15"), "reserved"),
        (IPNetwork.Parse("198.51.100.0/24"), "documentation"),
        (IPNetwork.Parse("203.0.113.0/24"), "documentation"),
        (IPNetwork.Parse("224.0.0.0/4"), "multicast"),
        (IPNetwork.Parse("255.255.255.255/32"), "broadcast"),
        (IPNetwork.Parse("240.0.0.0/4"), "reserved")
    ];

    private static readonly (IPNetwork Range, string Type)[] V6 =
    [
        (IPNetwork.Parse("::/128"), "unspecified"),
        (IPNetwork.Parse("::1/128"), "loopback"),
        (IPNetwork.Parse("64:ff9b::/96"), "public"),
        (IPNetwork.Parse("2001:1::1/128"), "public"),
        (IPNetwork.Parse("2001:1::2/128"), "public"),
        (IPNetwork.Parse("2001:1::3/128"), "public"),
        (IPNetwork.Parse("2001:3::/32"), "public"),
        (IPNetwork.Parse("2001:4:112::/48"), "public"),
        (IPNetwork.Parse("2001:20::/28"), "public"),
        (IPNetwork.Parse("2001:30::/28"), "public"),
        (IPNetwork.Parse("2001::/23"), "reserved"),
        (IPNetwork.Parse("2001:db8::/32"), "documentation"),
        (IPNetwork.Parse("2002::/16"), "reserved"),
        (IPNetwork.Parse("3fff::/20"), "documentation"),
        (IPNetwork.Parse("2000::/3"), "public"),
        (IPNetwork.Parse("fc00::/7"), "private"),
        (IPNetwork.Parse("fe80::/10"), "linkLocal"),
        (IPNetwork.Parse("ff00::/8"), "multicast")
    ];

    public static string Classify(IPAddress address)
    {
        address = IpAddressParser.Normalize(address);
        var ipv4 = address.AddressFamily == AddressFamily.InterNetwork;
        foreach (var (range, type) in ipv4 ? V4 : V6)
            if (range.Contains(address)) return type;

        return ipv4 ? "public" : "reserved";
    }
}
