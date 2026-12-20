using IPInfo.Configuration;
using IPInfo.Networking;
using IPInfo.Providers;
using Microsoft.Extensions.Options;
using System.Net;

namespace IPInfo.Resolution;

internal sealed class LookupResolver(
    IReadOnlyList<IDatabaseProvider> providers,
    IOptions<IpInfoOptions> settings,
    ILogger<LookupResolver> logger)
{
    private readonly ResolutionOptions _policy = settings.Value.Resolution;

    public LookupResolution Resolve(IPAddress address, string? provider = null)
    {
        var selected = provider is null ? providers : providers.Where(p => p.Id == provider).ToArray();
        if (selected.Count == 0) return LookupResolution.Empty(ResolutionStatus.InvalidProvider);

        address = IpAddressParser.Normalize(address);
        if (IpClassifier.Classify(address) != "public")
            return LookupResolution.Empty(ResolutionStatus.Success);

        return ResolvePublic(address, selected, provider);
    }

    // The existing HTTP handlers already validate and classify their targets.
    public LookupResolution ResolvePublic(IPAddress address) => ResolvePublic(address, providers, null);

    private LookupResolution ResolvePublic(IPAddress address, IReadOnlyList<IDatabaseProvider> selected, string? provider)
    {
        var reads = new List<SourceRead>(selected.Count);
        var supported = false;
        var completed = false;
        foreach (var source in selected)
        {
            var read = Read(source, address);
            reads.Add(read);
            // Only an explicit network request can succeed on a network read alone.
            if (provider is null && source is not ILocationProvider) continue;
            supported |= read.Status != "unsupported";
            completed |= read.Completed;
        }

        if (!supported) return LookupResolution.Empty(ResolutionStatus.Unsupported, reads);
        if (!completed) return LookupResolution.Empty(ResolutionStatus.Unavailable, reads);

        var fields = new Dictionary<string, string>();
        var location = Geography.Resolve(reads, _policy, provider, fields);
        var network = ResolveNetwork(reads, provider, fields);
        return new(ResolutionStatus.Success, reads, location, network, fields);
    }

    private SourceRead Read(IDatabaseProvider source, IPAddress address)
    {
        if (!source.Supports(address.AddressFamily)) return new(source.Id, "unsupported");
        try
        {
            if (!source.IsAvailableFor(address.AddressFamily)) return new(source.Id, "unavailable");
            var record = source switch
            {
                ICombinedProvider combined => combined.LookupBoth(address),
                ILocationProvider geo => new ProviderRecord(geo.LookupLocation(address), null),
                INetworkProvider network => new ProviderRecord(null, network.LookupNetwork(address)),
                _ => throw new InvalidOperationException("Missing lookup capability.")
            };
            var hit = record.Location is not null || record.Network is not null;
            return new(source.Id, hit ? "found" : "notFound", record.Location, record.Network);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning("Lookup failed for {Provider} ({ErrorType}).", source.Id, ex.GetType().Name);
            return new(source.Id, "error");
        }
    }

    private NetworkRecord ResolveNetwork(List<SourceRead> reads, string? provider, Dictionary<string, string> fields)
    {
        string? isp = null;
        foreach (var id in provider is null ? _policy.IspPriority : [provider])
        {
            isp = reads.Find(r => r.Provider == id)?.Network?.Isp;
            if (isp is null) continue;
            fields["isp"] = id;
            break;
        }

        var holder = reads.Find(r => r.Provider == ProviderIds.Asn)?.Network;
        if (holder?.Asn is not null) fields["asn"] = ProviderIds.Asn;
        if (holder?.Organization is not null) fields["organization"] = ProviderIds.Asn;
        return new(isp, holder?.Asn, holder?.Organization);
    }
}
