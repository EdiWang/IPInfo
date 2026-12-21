namespace IPInfo.Configuration;

internal sealed class IpInfoOptions
{
    public DatabaseOptions IpDatabases { get; } = new();
    public UpdateOptions DatabaseUpdate { get; } = new();
    public ResolutionOptions Resolution { get; } = new();
    public LocalizationOptions Localization { get; } = new();
    public ReadinessOptions HealthChecks { get; } = new();
    public ProxyOptions ForwardedHeaders { get; } = new();
    public LimitOptions RateLimiting { get; } = new();
    public QueryLogOptions QueryLogging { get; } = new();
}

internal sealed class DatabaseOptions
{
    public string DataDirectory { get; set; } = "/data";
    public ProviderOptions Providers { get; } = new();
}

internal sealed class ProviderOptions
{
    public DatabaseFileOptions DbIpCityLite { get; } = new();
    public DatabaseFileOptions DbIpAsnLite { get; } = new();
    public XdbOptions Ip2Region { get; } = new();
    public DatabaseFileOptions Qqwry { get; } = new() { Enabled = false, AutoUpdate = false };
}

internal class SourceOptions
{
    public bool Enabled { get; set; } = true;
    public bool AutoUpdate { get; set; } = true;
}

internal sealed class DatabaseFileOptions : SourceOptions
{
    public string? Path { get; set; }
    public string? DownloadUrl { get; set; }
}

internal sealed class XdbOptions : SourceOptions
{
    public string? IPv4Path { get; set; }
    public string? IPv6Path { get; set; }
    public string? IPv4DownloadUrl { get; set; }
    public string? IPv6DownloadUrl { get; set; }
}

internal sealed class UpdateOptions
{
    public bool Enabled { get; set; } = true;
    public bool Automatic { get; set; } = true;
    public int DefaultIntervalHours { get; internal set; } = 24;
    public int MaxConcurrentUpdates { get; internal set; } = 2;
    public int? StaleWarningDays { get; set; }
    public int? MaxAgeDays { get; set; }
}

internal enum ResolutionMode { Merge, Fallback }

internal sealed class ResolutionOptions
{
    public ResolutionMode Mode { get; set; }
    public string[] DefaultPriority { get; set; } = [];
    public string[] CountryCodePriority { get; set; } = [];
    public string[] IspPriority { get; set; } = [];
    public Dictionary<string, string[]> CountryOverrides { get; } = new(StringComparer.OrdinalIgnoreCase);
}

internal sealed class LocalizationOptions
{
    public string DefaultLanguage { get; set; } = "en";
    public bool UseAcceptLanguageHeader { get; set; } = true;
}

internal sealed class ReadinessOptions
{
    public string[] RequiredProviders { get; set; } = [];
    public int[] RequiredIpVersions { get; set; } = [];
}

internal enum ProxyMode { Trusted, Disabled, TrustAll }

internal sealed class ProxyOptions
{
    public ProxyMode Mode { get; set; }
    public string[] KnownProxies { get; set; } = [];
    public string[] KnownNetworks { get; set; } = [];
    public int ForwardLimit { get; set; } = 5;
}

internal sealed class LimitOptions
{
    public bool Enabled { get; set; } = true;
    public int PerIpPerSecond { get; set; } = 10;
    public int GlobalPerSecond { get; set; } = 100;
    public int IPv6PrefixLength { get; set; } = 64;
}

internal sealed class QueryLogOptions
{
    public bool Enabled { get; set; }
    public bool IncludeClientIp { get; set; }
    public bool IncludeQueryIp { get; set; } = true;
    public bool IncludeLocation { get; set; }
    public bool IncludeUserAgent { get; set; }
}
