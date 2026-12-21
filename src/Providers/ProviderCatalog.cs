using IPInfo.Configuration;
using System.Net.Sockets;

namespace IPInfo.Providers;

internal static class ProviderIds
{
    public const string City = "dbip-city-lite";
    public const string Asn = "dbip-asn-lite";
    public const string Ip2Region = "ip2region";
    public const string Qqwry = "qqwry";
}

[Flags]
internal enum Capability { Location = 1, Isp = 2, Asn = 4 }

internal sealed record DatabaseFile(
    string Directory, string? FixedPath, string? DownloadUrl, AddressFamily Family)
{
    public bool IsManaged => FixedPath is null;
    public bool Supports(AddressFamily family) =>
        family is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6 &&
        (Family == AddressFamily.Unspecified || Family == family);
}

internal sealed record ProviderDefinition(
    string Id, Capability Capabilities, bool AutoUpdate, IReadOnlyList<DatabaseFile> Files)
{
    public bool Supports(AddressFamily family) => Files.Any(file => file.Supports(family));
}

internal sealed class ProviderCatalog
{
    public string DataDirectory { get; }
    public IReadOnlyList<ProviderDefinition> Enabled { get; }

    public ProviderCatalog(DatabaseOptions options)
    {
        var providers = options.Providers;
        var enabled = new List<ProviderDefinition>();
        DataDirectory = Path.GetFullPath(options.DataDirectory);

        Add(ProviderIds.City, Capability.Location, providers.DbIpCityLite);
        Add(ProviderIds.Asn, Capability.Asn, providers.DbIpAsnLite);

        var xdb = providers.Ip2Region;
        if (xdb.Enabled)
        {
            var dir = Path.Combine(DataDirectory, ProviderIds.Ip2Region);
            enabled.Add(new(ProviderIds.Ip2Region, Capability.Location | Capability.Isp, xdb.AutoUpdate,
            [
                new(Path.Combine(dir, "ipv4"), xdb.IPv4Path, xdb.IPv4DownloadUrl, AddressFamily.InterNetwork),
                new(Path.Combine(dir, "ipv6"), xdb.IPv6Path, xdb.IPv6DownloadUrl, AddressFamily.InterNetworkV6)
            ]));
        }

        Add(ProviderIds.Qqwry, Capability.Location | Capability.Isp, providers.Qqwry, AddressFamily.InterNetwork);
        Enabled = enabled.AsReadOnly();

        void Add(string id, Capability capabilities, DatabaseFileOptions file, AddressFamily family = AddressFamily.Unspecified)
        {
            if (file.Enabled)
            {
                enabled.Add(new(id, capabilities, file.AutoUpdate,
                    [new(Path.Combine(DataDirectory, id), file.Path, file.DownloadUrl, family)]));
            }
        }
    }
}
