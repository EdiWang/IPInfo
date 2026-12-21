using IPInfo.Localization;
using IPInfo.Providers;

namespace IPInfo.Resolution;

// Exact identity comparisons only. Scope aliases by country and administrative
// level, keeping the original spelling and translations on the source record.
internal static class PlaceIdentity
{
    public static LocationRecord Identify(LocationRecord value)
    {
        if (value.Coordinates is { } pair &&
            !(pair.Latitude is >= -90 and <= 90 && pair.Longitude is >= -180 and <= 180))
            value = value with { Coordinates = null };

        // Only recognize entire country labels in free-form QQWry text.
        var name = value.Country?.Original ?? value.UnstructuredLocation;
        if (value.CountryCode is null && name is not null && PlaceIndex.CountryByName(name) is { } country)
            value = value with { CountryCode = country.Code, Country = value.Country ?? new(name) };

        return value;
    }

    private static string? RegionId(LocationRecord value) =>
        value.RegionCode ?? PlaceIndex.Region(value.CountryCode, value.Region?.Original)?.Code;

    public static bool SameRegion(LocationRecord a, LocationRecord b)
    {
        if (RegionId(a) is { } left && RegionId(b) is { } right)
            return left == right;

        return SameName(a.Region, b.Region);
    }

    public static bool SameCity(LocationRecord a, LocationRecord b)
    {
        var city = PlaceIndex.City(RegionId(a), a.City?.Original);
        return city is not null && city == PlaceIndex.City(RegionId(b), b.City?.Original) ||
               SameName(a.City, b.City);
    }

    private static bool SameName(PlaceName? a, PlaceName? b)
    {
        if (a is null || b is null) return false;
        return string.Equals(a.Original, b.Original, StringComparison.OrdinalIgnoreCase) ||
            a.Translations?.Values.Contains(b.Original, StringComparer.OrdinalIgnoreCase) == true ||
            b.Translations?.Values.Contains(a.Original, StringComparer.OrdinalIgnoreCase) == true;
    }
}
