using IPInfo.Localization;
using IPInfo.Networking;
using IPInfo.Providers;
using Microsoft.Extensions.Options;
using System.Net.Sockets;
using static IPInfo.Providers.ProviderIds;

namespace IPInfo.Configuration;

internal static class IpInfoConfiguration
{
    public static IServiceCollection AddIpInfoConfiguration(this IServiceCollection services)
    {
        services.AddOptions<IpInfoOptions>()
            .Configure<IConfiguration, ILogger<IpInfoOptions>>(Bind)
            .ValidateOnStart();
        services.AddSingleton(sp => new ProviderCatalog(sp.GetRequiredService<IOptions<IpInfoOptions>>().Value.IpDatabases));
        return services;
    }

    private static void Bind(IpInfoOptions options, IConfiguration config, ILogger<IpInfoOptions> logger)
    {
        foreach (var provider in config.GetSection("IpDatabases:Providers").GetChildren())
        {
            if (!string.IsNullOrEmpty(provider.Value))
                throw Invalid(provider.Path, "Use a named provider configuration.");
        }
        BindSection(nameof(options.IpDatabases), options.IpDatabases);
        BindUpdateOptions(config.GetSection(nameof(options.DatabaseUpdate)), options.DatabaseUpdate, logger);
        BindSection(nameof(options.Resolution), options.Resolution);
        BindSection(nameof(options.Localization), options.Localization);
        BindSection(nameof(options.HealthChecks), options.HealthChecks);
        BindSection(nameof(options.ForwardedHeaders), options.ForwardedHeaders);
        BindSection(nameof(options.RateLimiting), options.RateLimiting);
        BindSection(nameof(options.QueryLogging), options.QueryLogging);

        var language = LanguageNegotiator.Supported(options.Localization.DefaultLanguage);
        if (language is null)
        {
            logger.LogWarning("Invalid Localization:DefaultLanguage, using en");
        }
        options.Localization.DefaultLanguage = language ?? "en";

        // Apply defaults after binding so user priority lists replace the defaults.
        var resolution = options.Resolution;
        if (!config.GetSection("Resolution:DefaultPriority").Exists())
            resolution.DefaultPriority = [City, Ip2Region, Qqwry];
        if (!config.GetSection("Resolution:CountryCodePriority").Exists())
            resolution.CountryCodePriority = [City, Ip2Region, Qqwry];
        if (!config.GetSection("Resolution:IspPriority").Exists())
            resolution.IspPriority = [Ip2Region, Qqwry];
        resolution.CountryOverrides.TryAdd("CN", [Ip2Region, City, Qqwry]);

        Validate(options);

        void BindSection(string key, object target)
        {
            try
            {
                config.GetSection(key).Bind(target, binder => binder.ErrorOnUnknownConfiguration = true);
            }
            catch (InvalidOperationException)
            {
                // Binding exceptions can include private configuration values.
                throw Invalid(key);
            }
        }
    }

    private static void BindUpdateOptions(IConfigurationSection section, UpdateOptions options, ILogger logger)
    {
        foreach (var setting in section.GetChildren())
        {
            switch (setting.Key.ToLowerInvariant())
            {
                case "enabled":
                    options.Enabled = bool.TryParse(setting.Value, out var enabled) ? enabled : throw Invalid(setting.Path);
                    break;
                case "automatic":
                    options.Automatic = bool.TryParse(setting.Value, out var automatic) ? automatic : throw Invalid(setting.Path);
                    break;
                case "defaultintervalhours":
                    options.DefaultIntervalHours = Positive(setting, options.DefaultIntervalHours,
                        (int)(TimeSpan.MaxValue.TotalHours / 1.1));
                    break;
                case "maxconcurrentupdates":
                    options.MaxConcurrentUpdates = Positive(setting, options.MaxConcurrentUpdates);
                    break;
                case "stalewarningdays":
                    options.StaleWarningDays = ReadAge(setting);
                    break;
                case "maxagedays":
                    options.MaxAgeDays = ReadAge(setting);
                    break;
                default:
                    throw Invalid(setting.Path);
            }
        }

        int Positive(IConfigurationSection setting, int fallback, int max = int.MaxValue)
        {
            if (int.TryParse(setting.Value, out var value) && value > 0 && value <= max) return value;
            logger.LogWarning("Invalid {OptionKey}, using {Fallback}", setting.Path, fallback);
            return fallback;
        }

        static int? ReadAge(IConfigurationSection setting)
        {
            if (setting.Value is null) return null;
            if (int.TryParse(setting.Value, out var days) && days > 0) return days;
            throw Invalid(setting.Path);
        }
    }

    private static void Validate(IpInfoOptions options)
    {
        var databases = options.IpDatabases;
        if (string.IsNullOrWhiteSpace(databases.DataDirectory) || File.Exists(databases.DataDirectory))
            throw Invalid("IpDatabases:DataDirectory");

        ProviderCatalog catalog;
        try
        {
            catalog = new ProviderCatalog(databases);
            ValidateFiles(catalog);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw Invalid("IpDatabases");
        }

        if (!catalog.Enabled.Any(p => p.Capabilities.HasFlag(Capability.Location)))
            throw Invalid("IpDatabases:Providers", "Enable at least one location provider.");

        var resolution = options.Resolution;
        if (!Enum.IsDefined(resolution.Mode)) throw Invalid("Resolution:Mode");
        ValidatePriority("DefaultPriority", resolution.DefaultPriority);
        ValidatePriority("CountryCodePriority", resolution.CountryCodePriority);
        ValidatePriority("IspPriority", resolution.IspPriority, ispOnly: true);
        foreach (var (country, priority) in resolution.CountryOverrides)
        {
            if (country.Length != 2 || !country.All(char.IsAsciiLetter)) throw Invalid("Resolution:CountryOverrides");
            ValidatePriority($"CountryOverrides:{country}", priority);
        }

        foreach (var id in options.HealthChecks.RequiredProviders)
        {
            if (!catalog.Enabled.Any(p => p.Id == id)) throw Invalid("HealthChecks:RequiredProviders");
        }
        foreach (var version in options.HealthChecks.RequiredIpVersions)
        {
            var family = version == 4 ? AddressFamily.InterNetwork : AddressFamily.InterNetworkV6;
            if (version is not (4 or 6) || !catalog.Enabled.Any(p => p.Capabilities.HasFlag(Capability.Location) && p.Supports(family)))
                throw Invalid("HealthChecks:RequiredIpVersions");
        }

        var proxy = options.ForwardedHeaders;
        if (!Enum.IsDefined(proxy.Mode)) throw Invalid("ForwardedHeaders:Mode");
        if (proxy.ForwardLimit <= 0) throw Invalid("ForwardedHeaders:ForwardLimit");
        if (proxy.KnownProxies.Any(ip => !IpAddressParser.TryParse(ip, out _))) throw Invalid("ForwardedHeaders:KnownProxies");
        if (proxy.KnownNetworks.Any(cidr => !IpAddressParser.TryNetwork(cidr, out _))) throw Invalid("ForwardedHeaders:KnownNetworks");

        var limits = options.RateLimiting;
        if (limits.PerIpPerSecond <= 0) throw Invalid("RateLimiting:PerIpPerSecond");
        if (limits.GlobalPerSecond <= 0) throw Invalid("RateLimiting:GlobalPerSecond");
        if (limits.IPv6PrefixLength is < 1 or > 128) throw Invalid("RateLimiting:IPv6PrefixLength");
    }

    private static void ValidatePriority(string key, string[] ids, bool ispOnly = false)
    {
        if (ids.Length == 0 || ids.Distinct().Count() != ids.Length ||
            ids.Any(id => id is not (Ip2Region or Qqwry) && (ispOnly || id != City)))
            throw Invalid($"Resolution:{key}", "Use unique provider IDs with the required capability.");
    }

    private static void ValidateFiles(ProviderCatalog catalog)
    {
        var files = catalog.Enabled.SelectMany(provider => provider.Files).ToArray();
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var paths = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (file.DownloadUrl is { } url && (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                uri.Scheme is not ("https" or "http")))
                throw Invalid("IpDatabases:Providers", "Download URLs must use HTTP or HTTPS.");

            if (file.FixedPath is not { } path) continue;
            if (string.IsNullOrWhiteSpace(path) || Path.EndsInDirectorySeparator(path) || Directory.Exists(path) ||
                Path.GetFileName(path) is "." or "..")
                throw Invalid("IpDatabases:Providers", "A fixed path must name a database file.");

            var full = Path.GetFullPath(path);
            if (catalog.Enabled.Any(p => p.Id == Qqwry && p.Files.Single().IsManaged) &&
                full.Equals(Path.Combine(catalog.DataDirectory, "qqwry.dat"), comparison))
                throw Invalid("IpDatabases:Providers", "A fixed path overlaps the managed QQWry file.");
            if (!paths.Add(full) || catalog.DataDirectory.Equals(full, comparison) ||
                files.Any(other => other.IsManaged &&
                (full.Equals(other.Directory, comparison) || full.StartsWith(other.Directory + Path.DirectorySeparatorChar, comparison))))
                throw Invalid("IpDatabases:Providers", "Database paths overlap.");
        }
    }

    private static OptionsValidationException Invalid(string key, string reason = "Check the option names and values.") =>
        new(Options.DefaultName, typeof(IpInfoOptions), [$"Invalid {key}. {reason}"]);
}
