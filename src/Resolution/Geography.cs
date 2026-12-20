using IPInfo.Configuration;
using IPInfo.Providers;
using static IPInfo.Resolution.PlaceIdentity;

namespace IPInfo.Resolution;

internal static class Geography
{
    public static LocationRecord? Resolve(List<SourceRead> reads, ResolutionOptions policy, string? provider,
        Dictionary<string, string> fields)
    {
        var candidates = new Dictionary<string, LocationRecord>();
        foreach (var read in reads)
        {
            if (read.Location is null) continue;
            var location = Identify(read.Location);
            if (HasIdentity(location)) candidates.Add(read.Provider, location);
        }

        var countrySource = provider ?? policy.CountryCodePriority.FirstOrDefault(id =>
            candidates.GetValueOrDefault(id)?.CountryCode is not null);
        var country = countrySource is null ? null : candidates.GetValueOrDefault(countrySource)?.CountryCode;
        string[] priority = provider is not null ? [provider] :
            country is not null && policy.CountryOverrides.TryGetValue(country, out var order)
                ? order : policy.DefaultPriority;

        var primary = priority.FirstOrDefault(id => candidates.TryGetValue(id, out var candidate) &&
            (country is null || candidate.CountryCode == country));
        if (primary is null) return null;

        var result = candidates[primary];
        Track(result, primary, fields);
        if (provider is not null || policy.Mode == ResolutionMode.Fallback || result.CountryCode is null)
            return result;

        if (countrySource is not null) fields["countryCode"] = countrySource;
        foreach (var id in priority)
        {
            if (id == primary || !candidates.TryGetValue(id, out var other) ||
                other.CountryCode != result.CountryCode) continue;

            result = Complete(result, other, id, fields);
        }
        return result;
    }

    private static bool HasIdentity(LocationRecord record) =>
        record.CountryCode is not null || record.Country is not null ||
        HasRegion(record) || record.City is not null;

    private static bool HasRegion(LocationRecord value) => value.RegionCode is not null || value.Region is not null;

    private static void Track(LocationRecord record, string id, Dictionary<string, string> fields)
    {
        if (record.ContinentCode is not null) fields.TryAdd("continentCode", id);
        if (record.Continent is not null) fields.TryAdd("continent", id);
        if (record.CountryCode is not null) fields.TryAdd("countryCode", id);
        if (record.Country is not null) fields.TryAdd("country", id);
        if (record.RegionCode is not null) fields.TryAdd("regionCode", id);
        if (record.Region is not null) fields.TryAdd("region", id);
        if (record.City is not null) fields.TryAdd("city", id);
        if (record.Coordinates is not null)
        {
            fields.TryAdd("latitude", id);
            fields.TryAdd("longitude", id);
        }
    }

    private static LocationRecord Complete(LocationRecord current, LocationRecord other, string id,
        Dictionary<string, string> fields)
    {
        var result = current with { Country = current.Country ?? other.Country };
        if (current.ContinentCode is null && current.Continent is null ||
            current.ContinentCode is not null && current.ContinentCode == other.ContinentCode)
        {
            result = result with
            {
                ContinentCode = current.ContinentCode ?? other.ContinentCode,
                Continent = current.Continent ?? other.Continent
            };
        }

        // A city without a known parent cannot establish a region match.
        var importRegion = !HasRegion(current) && current.City is null && HasRegion(other);
        var sameRegion = importRegion || SameRegion(current, other);
        if (sameRegion)
        {
            result = result with
            {
                RegionCode = current.RegionCode ?? other.RegionCode,
                Region = current.Region ?? other.Region,
                City = current.City ?? other.City
            };
        }

        // Coordinates describe one level of one record. A more specific identity
        // invalidates the previous pair, even when only the city was missing.
        if (importRegion || current.City is null && result.City is not null)
        {
            result = result with { Coordinates = null };
            fields.Remove("latitude");
            fields.Remove("longitude");
        }

        if (result.Coordinates is null && other.Coordinates is not null &&
            (sameRegion || !HasRegion(result) && !HasRegion(other) && result.City is null) &&
            (result.City is null && other.City is null || SameCity(result, other)))
            result = result with { Coordinates = other.Coordinates };

        Track(result, id, fields);
        return result;
    }
}
