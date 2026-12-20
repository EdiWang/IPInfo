using IPInfo.Networking;
using IPInfo.Providers;
using IPInfo.Resolution;
using IPInfo.Services;
using System.Net;

namespace IPInfo.Endpoints;

public static class IpInfoEndpoints
{
    public static void MapIpInfoEndpoints(this WebApplication app)
    {
        var ipGroup = app.MapGroup("/")
            .RequireRateLimiting("global")
            .RequireRateLimiting("per-ip");

        ipGroup.Map("/", HandleSelfLookup);
        ipGroup.Map("/ip", HandleSelfLookup);
        ipGroup.MapGet("/ip/{ip}", HandleSpecificLookup);

        app.MapGet("/db-info", (IpDatabaseProviderCollection databases) =>
        {
            if (!databases.HasAnyAvailable) return Unavailable();
            return Results.Ok(new
            {
                databases = databases.GetFileInfos().Select(info => new
                {
                    fileName = Path.GetFileName(info.Path),
                    sizeMb = Math.Round(info.SizeBytes / 1024.0 / 1024.0, 2),
                    lastUpdatedUtc = info.LastUpdatedUtc,
                    available = info.IsAvailable
                })
            });
        });
    }

    private static IResult HandleSelfLookup(HttpContext ctx)
    {
        var caller = ctx.Features.Get<ClientIpResolution>();
        return caller is null
            ? Results.Problem(detail: "Unable to resolve client IP address.", statusCode: 400)
            : Lookup(ctx, caller.Address, caller);
    }

    private static IResult HandleSpecificLookup(string ip, HttpContext ctx) =>
        IpAddressParser.TryParse(ip, out var address)
            ? Lookup(ctx, address, ctx.Features.Get<ClientIpResolution>())
            : Results.Problem(detail: "Expected an IPv4 or IPv6 address.", statusCode: 400);

    private static IResult Lookup(HttpContext ctx, IPAddress address, ClientIpResolution? caller)
    {
        var services = ctx.RequestServices;
        if (IpClassifier.Classify(address) != "public")
        {
            var catalog = services.GetRequiredService<ProviderCatalog>();
            return Results.Ok(IpLookupService.CreateEmptyResult(catalog, address, caller));
        }

        var lookup = services.GetRequiredService<IpLookupService>();
        var resolution = lookup.Lookup(address);
        if (resolution.Status == ResolutionStatus.Unsupported)
            return Results.Problem(detail: "No location provider supports this IP version.", statusCode: 422);
        if (resolution.Status != ResolutionStatus.Success) return Unavailable();

        var logger = services.GetRequiredService<ILogger<Program>>();
        var result = lookup.ToLegacyResult(resolution, address, caller);
        logger.LogInformation("Lookup {ClientIp} -> {QueryIp}: {Country} {Area} {Isp} | UA: {UserAgent}",
            caller?.Address, result.QueryIp, string.Join(" | ", result.Country),
            string.Join(" | ", result.Area), string.Join(" | ", result.Isp),
            ctx.Request.Headers.UserAgent.ToString());
        return Results.Ok(result);
    }

    private static IResult Unavailable() => Results.Problem(
        title: "IP Database Unavailable", statusCode: 503,
        detail: "No suitable location database is available.");
}
