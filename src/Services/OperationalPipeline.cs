using IPInfo.Configuration;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;

namespace IPInfo.Services;

internal static class OperationalPipeline
{
    public static void AddOperations(this IServiceCollection services)
    {
        services.AddMetrics();
        services.AddSingleton<DatabaseStatus>();
        services.AddSingleton<OperationMetrics>();
        services.AddHealthChecks().AddCheck<IpDatabaseHealthCheck>("ip-databases", tags: ["ready"]);
        services.AddRateLimiter();
        services.AddOptions<RateLimiterOptions>().Configure<IOptions<IpInfoOptions>>((options, settings) =>
        {
            var limits = settings.Value.RateLimiting;
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(_ =>
                RateLimitPartition.GetFixedWindowLimiter("global", _ => Window(limits.GlobalPerSecond)));
            options.AddPolicy("per-ip", context => RateLimitPartition.GetFixedWindowLimiter(
                Partition(context.Features.Get<ClientIpResolution>()?.Address, limits.IPv6PrefixLength),
                _ => Window(limits.PerIpPerSecond)));
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, token) =>
            {
                var http = context.HttpContext;
                http.RequestServices.GetRequiredService<OperationMetrics>().Rejected();
                var retry = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var delay)
                    ? Math.Max(1, (int)Math.Ceiling(delay.TotalSeconds)) : 1;
                http.Response.Headers.RetryAfter = retry.ToString(System.Globalization.CultureInfo.InvariantCulture);
                await Results.Problem(type: "https://tools.ietf.org/html/rfc6585#section-4",
                    title: "Too Many Requests", statusCode: 429,
                    detail: "Rate limit exceeded. Please try again later.").ExecuteAsync(http);
            };
        });
    }

    private static FixedWindowRateLimiterOptions Window(int permits) =>
        new() { PermitLimit = permits, Window = TimeSpan.FromSeconds(1), QueueLimit = 0 };

    internal static string Partition(IPAddress? address, int prefix)
    {
        if (address is null) return "unknown";
        if (address.AddressFamily != AddressFamily.InterNetworkV6 || prefix == 128) return address.ToString();
        Span<byte> bytes = stackalloc byte[16];
        address.TryWriteBytes(bytes, out _);
        var index = prefix / 8;
        if (prefix % 8 != 0)
            bytes[index++] &= (byte)(256 - (1 << (8 - prefix % 8)));
        bytes[index..].Clear();
        return new IPAddress(bytes).ToString();
    }

    public static void MapProbes(this WebApplication app)
    {
        foreach (var tag in new[] { "live", "ready" })
        {
            app.MapHealthChecks("/health/" + tag, new HealthCheckOptions
            {
                Predicate = registration => registration.Tags.Contains(tag),
                ResponseWriter = (context, report) =>
                    context.Response.WriteAsJsonAsync(new { status = report.Status.ToString() })
            }).DisableRateLimiting();
        }
    }
}
