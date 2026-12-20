using IPInfo.Providers;

namespace IPInfo.Resolution;

// Exact identity comparisons only. Scope aliases by country and administrative
// level, keeping the original spelling and translations on the source record.
internal static class PlaceIdentity
{
    private static readonly Dictionary<(string Parent, string Name), string> Aliases = new()
    {
        [("CN", "浙江省")] = "Zhejiang", [("CN", "浙江")] = "Zhejiang",
        [("CN", "江苏省")] = "Jiangsu", [("CN", "江苏")] = "Jiangsu",
        [("CN", "山东省")] = "Shandong", [("CN", "山东")] = "Shandong",
        [("CN/Zhejiang", "杭州市")] = "Hangzhou", [("CN/Zhejiang", "杭州")] = "Hangzhou",
        [("CN/Jiangsu", "南京市")] = "Nanjing", [("CN/Jiangsu", "南京")] = "Nanjing",
        [("CN/Shandong", "济南市")] = "Jinan", [("CN/Shandong", "济南")] = "Jinan"
    };

    public static LocationRecord Identify(LocationRecord value)
    {
        if (value.Coordinates is { } pair &&
            !(pair.Latitude is >= -90 and <= 90 && pair.Longitude is >= -180 and <= 180))
            value = value with { Coordinates = null };

        // Only recognize entire country labels in free-form QQWry text.
        var name = value.Country?.Original ?? value.UnstructuredLocation;
        if (value.CountryCode is not null || name is null) return value;
        var country = name switch
        {
            "中国" or "China" => "CN",
            "美国" or "United States" => "US",
            "日本" or "Japan" => "JP",
            _ => null
        };
        return country is null ? value : value with { CountryCode = country, Country = value.Country ?? new(name) };
    }

    public static bool SameRegion(LocationRecord a, LocationRecord b)
    {
        if (a.RegionCode is not null && b.RegionCode is not null)
            return a.RegionCode == b.RegionCode;

        return SameName(a.CountryCode!, a.Region, b.Region);
    }

    public static bool SameCity(LocationRecord a, LocationRecord b)
    {
        var parent = a.Region is null ? a.RegionCode : Key(a.CountryCode!, a.Region);
        return SameName($"{a.CountryCode}/{parent}", a.City, b.City);
    }

    private static string Key(string parent, PlaceName name) =>
        Aliases.GetValueOrDefault((parent, name.Original), name.Original);

    private static bool SameName(string parent, PlaceName? a, PlaceName? b)
    {
        if (a is null || b is null) return false;
        return string.Equals(Key(parent, a), Key(parent, b), StringComparison.OrdinalIgnoreCase) ||
            a.Translations?.Values.Contains(b.Original, StringComparer.OrdinalIgnoreCase) == true ||
            b.Translations?.Values.Contains(a.Original, StringComparer.OrdinalIgnoreCase) == true;
    }
}
