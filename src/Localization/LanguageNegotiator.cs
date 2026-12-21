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
        var languages = new[] { fallback, alternative };
        var matches = new (int Specificity, double Quality, int Order)[languages.Length];
        Array.Fill(matches, (-1, 0, int.MaxValue));

        for (var index = 0; index < preferences.Count; index++)
        {
            var preference = preferences[index];
            var range = preference.Value.ToString();
            var tag = range == "*" ? null : Supported(range);
            if (range != "*" && tag is null) continue;
            var specificity = range == "*" ? 0 : 1 + range.Count(c => c == '-');
            for (var language = 0; language < languages.Length; language++)
            {
                if (range != "*" && tag != languages[language]) continue;
                if (specificity > matches[language].Specificity)
                    matches[language] = (specificity, preference.Quality ?? 1, index);
            }
        }

        // A specific range, including q=0, overrides a broader range.
        var selected = Enumerable.Range(0, languages.Length)
            .Where(i => matches[i].Specificity >= 0 && matches[i].Quality > 0)
            .OrderByDescending(i => matches[i].Quality)
            .ThenBy(i => matches[i].Order)
            .ThenBy(i => i)
            .Select(i => languages[i]).FirstOrDefault();
        if (selected is not null) return new(selected, true);

        // With no acceptable match, prefer an unlisted language if available.
        var unlisted = Enumerable.Range(0, languages.Length)
            .FirstOrDefault(i => matches[i].Specificity < 0, -1);
        return new(unlisted >= 0 ? languages[unlisted] : fallback, true);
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
