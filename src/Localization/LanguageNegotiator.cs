using IPInfo.Configuration;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace IPInfo.Localization;

internal sealed record LanguageChoice(string Language, bool VaryByAcceptLanguage)
{
    public string? ContentLanguage => Language == "original" ? null : Language;
}

internal sealed class LanguageNegotiator(IOptions<IpInfoOptions> options)
{
    private readonly LocalizationOptions _settings = options.Value.Localization;

    // A null result signals an invalid explicit option. A missing header still
    // varies by Accept-Language when a different request could select a language.
    public LanguageChoice? Select(string? explicitLanguage, string? header)
    {
        if (explicitLanguage is not null)
        {
            if (explicitLanguage.Equals("original", StringComparison.OrdinalIgnoreCase))
                return new("original", false);
            return Supported(explicitLanguage) is { } tag ? new(tag, false) : null;
        }

        var fallback = Supported(_settings.DefaultLanguage) ?? "en";
        if (!_settings.UseAcceptLanguageHeader) return new(fallback, false);
        if (string.IsNullOrWhiteSpace(header) ||
            !StringWithQualityHeaderValue.TryParseList([header], out var preferences))
            return new(fallback, true);

        var alternative = fallback == "en" ? "zh-CN" : "en";
        var wildcard = 0d;
        var fallbackListed = false;
        var alternativeListed = false;
        var best = -1d;
        var selected = fallback;
        foreach (var preference in preferences)
        {
            var quality = preference.Quality ?? 1;
            if (preference.Value == "*")
            {
                wildcard = Math.Max(wildcard, quality);
                continue;
            }

            var tag = Supported(preference.Value.ToString());
            if (tag is null) continue;
            fallbackListed |= tag == fallback;
            alternativeListed |= tag == alternative;
            if (quality <= 0 || quality <= best) continue;
            best = quality;
            selected = tag;
        }

        if (wildcard > Math.Max(0, best))
        {
            if (!fallbackListed) return new(fallback, true);
            if (!alternativeListed) return new(alternative, true);
        }

        if (best < 0 && fallbackListed && !alternativeListed)
            selected = alternative;
        return new(selected, true);
    }

    internal static string? Supported(string value)
    {
        if (value.Equals("en", StringComparison.OrdinalIgnoreCase) ||
            value.Length == 5 && value.StartsWith("en-", StringComparison.OrdinalIgnoreCase) &&
            char.IsAsciiLetter(value[3]) && char.IsAsciiLetter(value[4])) return "en";

        return value.ToLowerInvariant() switch
        {
            "zh" or "zh-cn" or "zh-hans" or "zh-hans-cn" or "zh-sg" or "zh-hans-sg" => "zh-CN",
            _ => null
        };
    }
}
