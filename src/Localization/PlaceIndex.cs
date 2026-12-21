using System.Collections.Frozen;

namespace IPInfo.Localization;

internal sealed record Place(string Kind, string Code, string English, string Chinese);

// Keys include the level and parent. A duplicate alias in one scope fails
// index creation instead of letting file order decide which place wins.
internal static class PlaceIndex
{
    private static readonly FrozenDictionary<string, Place> Entries = Load();

    public static Place? Continent(string? code) => Find("continent", code);
    public static Place? Country(string? code) => Find("country", code);
    public static Place? CountryByName(string? name) => Find("countryName", name);
    public static Place? Region(string? country, string? name) =>
        country == "CN" ? Find("region", name) : null;
    public static Place? City(string? regionCode, string? name) =>
        regionCode is null ? null : Find(regionCode, name);

    private static Place? Find(string scope, string? name) =>
        name is null ? null : Entries.GetValueOrDefault($"{scope}:{name}");

    private static FrozenDictionary<string, Place> Load()
    {
        using var stream = typeof(PlaceIndex).Assembly.GetManifestResourceStream("IPInfo.Localization.Data.places.tsv")
            ?? throw new InvalidDataException("Missing embedded place index.");
        using var reader = new StreamReader(stream);
        var entries = new Dictionary<string, Place>(StringComparer.OrdinalIgnoreCase);
        while (reader.ReadLine() is { } line)
        {
            var cells = line.Split('\t');
            var place = new Place(cells[0], cells[1], cells[2], cells[3]);
            var scope = place.Kind switch
            {
                "country" => "countryName",
                "city" => place.Code,
                "region" or "municipality" => "region",
                "continent" => "continentName",
                _ => throw new InvalidDataException("Invalid place type.")
            };

            if (place.Kind != "city") Add(scope == "region" ? scope : place.Kind, place.Code);
            foreach (var label in cells.AsSpan(2))
            {
                Add(scope, label);
                if (place.Kind == "municipality") Add(place.Code, label);
            }
            if (place.Kind is "city" or "municipality" && place.Chinese.EndsWith('市'))
            {
                Add(place.Code, place.English + " Shi");
                Add(place.Code, place.English + " City");
            }

            void Add(string parent, string label)
            {
                var key = $"{parent}:{label}";
                if (!entries.TryAdd(key, place) && entries[key] != place)
                    throw new InvalidDataException($"Ambiguous place alias: {key}");
            }
        }
        return entries.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }
}
