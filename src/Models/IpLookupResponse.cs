namespace IPInfo.Models;

public abstract record LookupFields
{
    public string? ContinentCode { get; init; }
    public string? Continent { get; init; }
    public string? CountryCode { get; init; }
    public string? Country { get; init; }
    public string? RegionCode { get; init; }
    public string? Region { get; init; }
    public string? City { get; init; }
    public double? Latitude { get; init; }
    public double? Longitude { get; init; }
    public string? Isp { get; init; }
    public uint? Asn { get; init; }
    public string? Organization { get; init; }
}

public record IpLookupResponse : LookupFields
{
    public required string Ip { get; init; }
    public required int IpVersion { get; init; }
    public required string IpType { get; init; }
    public required bool Found { get; init; }
}

public sealed record DetailedIpLookupResponse : IpLookupResponse
{
    public required string Language { get; init; }
    public required IReadOnlyDictionary<string, string> FieldLanguages { get; init; }
    public required IReadOnlyDictionary<string, string> FieldSources { get; init; }
    public required IReadOnlyList<LookupSource> Sources { get; init; }
}

public sealed record LookupSource(string Provider, string Status) : LookupFields
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? UnstructuredLocation { get; init; }
}
