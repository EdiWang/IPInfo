using IPInfo.Providers;

namespace IPInfo.Resolution;

internal enum ResolutionStatus { Success, InvalidProvider, Unsupported, Unavailable }

internal sealed record SourceRead(string Provider, string Status, LocationRecord? Location = null,
    NetworkRecord? Network = null)
{
    public bool Completed => Status is "found" or "notFound";
}

internal sealed record LookupResolution(
    ResolutionStatus Status,
    IReadOnlyList<SourceRead> Sources,
    LocationRecord? Location,
    NetworkRecord Network,
    IReadOnlyDictionary<string, string> FieldSources)
{
    public bool Found => Location is not null;

    public static LookupResolution Empty(ResolutionStatus status, IReadOnlyList<SourceRead>? sources = null) =>
        new(status, sources ?? [], null, new(), new Dictionary<string, string>());
}
