using IPInfo.Models;
using IPInfo.Providers;
using IPInfo.Resolution;

namespace IPInfo.Localization;

internal sealed record LocalizedLookup : LookupFields
{
    public required string Language { get; init; }
    public required IReadOnlyDictionary<string, string> FieldLanguages { get; init; }
    public required IReadOnlyDictionary<string, string> FieldSources { get; init; }
}

// Optional local name catalogs can supply additional translations for an
// already selected identity. They never participate in provider selection.
internal interface IAdditionalPlaceNames
{
    string? Find(LocationRecord location, string field, string language);
}

internal sealed class LookupLocalizer(IEnumerable<IAdditionalPlaceNames> additionalNames)
{
    public LocalizedLookup Render(LookupResolution resolution, LanguageChoice choice)
    {
        var geo = resolution.Location;
        var language = choice.Language;
        var languages = new Dictionary<string, string>();
        var sources = new Dictionary<string, string>(resolution.FieldSources);
        var region = PlaceIndex.Region(geo?.CountryCode, geo?.RegionCode ?? geo?.Region?.Original);
        var code = geo?.RegionCode ?? region?.Code;
        if (geo?.RegionCode is null && code is not null) CopySource("region", "regionCode");

        var city = PlaceIndex.City(region?.Code, geo?.City?.Original);
        if (region?.Kind == "municipality" && language != "original" && city is null)
        {
            city = region;
            CopySource("region", "city");
        }

        return new LocalizedLookup
        {
            Language = language,
            FieldLanguages = languages,
            FieldSources = sources,
            ContinentCode = geo?.ContinentCode,
            Continent = Display("continent", geo?.Continent, PlaceIndex.Continent(geo?.ContinentCode)),
            CountryCode = geo?.CountryCode,
            Country = Display("country", geo?.Country, PlaceIndex.Country(geo?.CountryCode)),
            RegionCode = code,
            Region = Display("region", geo?.Region, region),
            City = Display("city", geo?.City, city),
            Latitude = geo?.Coordinates?.Latitude,
            Longitude = geo?.Coordinates?.Longitude,
            Isp = resolution.Network.Isp,
            Asn = resolution.Network.Asn,
            Organization = resolution.Network.Organization
        };

        void CopySource(string from, string to)
        {
            if (sources.TryGetValue(from, out var id)) sources[to] = id;
        }

        string? Display(string field, PlaceName? name, Place? known)
        {
            if (geo is null) return null;
            if (language != "original")
            {
                if (name is null && known is not null && !sources.ContainsKey(field))
                    CopySource(field + "Code", field);
                if (known is not null)
                {
                    languages[field] = language;
                    return language == "en" ? known.English : known.Chinese;
                }
                if (name is null) return null;
                if (Translation(language) is { } preferred) return preferred;
                if (language != "en" && Translation("en") is { } english) return english;
            }
            if (name is null) return null;
            languages[field] = OriginalLanguage(name, known);
            return name.Original;

            string? Translation(string tag)
            {
                var text = name?.Translations?.GetValueOrDefault(tag);
                if (string.IsNullOrWhiteSpace(text))
                    text = name?.Translations?.FirstOrDefault(pair =>
                        LanguageNegotiator.Supported(pair.Key) == tag && !string.IsNullOrWhiteSpace(pair.Value)).Value;
                if (string.IsNullOrWhiteSpace(text))
                    text = additionalNames.Select(c => c.Find(geo, field, tag))
                        .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
                if (string.IsNullOrWhiteSpace(text)) return null;
                languages[field] = tag;
                return text.Trim();
            }
        }
    }

    private static string OriginalLanguage(PlaceName name, Place? known)
    {
        if (name.Original == known?.Chinese) return "zh-CN";
        if (name.Original == known?.English) return "en";
        if (name.Translations?.GetValueOrDefault("en") == name.Original) return "en";
        return name.Translations?.FirstOrDefault(p => p.Value == name.Original).Key ?? "unknown";
    }
}
