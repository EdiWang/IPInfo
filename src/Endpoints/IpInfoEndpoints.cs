using IPInfo.Networking;
using IPInfo.Localization;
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

        ipGroup.MapGet("/", HandleSelfLookup);
        ipGroup.MapGet("/ip", HandleSelfLookup);
        ipGroup.MapGet("/ip/plain", (HttpContext ctx) =>
            ctx.Features.Get<ClientIpResolution>() is { } caller
                ? Results.Text(caller.Address.ToString(), "text/plain")
                : MissingCaller());
        ipGroup.MapGet("/ip/{ip}", HandleSpecificLookup);

        using var document = typeof(IpInfoEndpoints).Assembly.GetManifestResourceStream("IPInfo.Endpoints.openapi.json")
            ?? throw new InvalidOperationException("Missing OpenAPI document.");
        var json = new byte[document.Length];
        document.ReadExactly(json);
        app.MapGet("/openapi/v3.json", () => Results.Bytes(json, "application/json"));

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

    private static IResult HandleSelfLookup(HttpContext ctx, LanguageNegotiator languages, IpLookupService lookup) =>
        ctx.Features.Get<ClientIpResolution>() is { } caller
            ? Lookup(ctx, caller.Address, languages, lookup)
            : MissingCaller();

    private static IResult HandleSpecificLookup(string ip, HttpContext ctx, LanguageNegotiator languages,
        IpLookupService lookup) =>
        IpAddressParser.TryParse(ip, out var address)
            ? Lookup(ctx, address, languages, lookup)
            : Results.Problem(detail: "Expected an IPv4 or IPv6 address.", statusCode: 400);

    private static IResult Lookup(HttpContext ctx, IPAddress target, LanguageNegotiator languages, IpLookupService lookup)
    {
        var query = ctx.Request.Query;
        if (query["lang"].Count > 1 || query["provider"].Count > 1 || query["details"].Count > 1)
            return Results.Problem(detail: "Specify each lookup option only once.", statusCode: 400);

        var details = false;
        if (query["details"].FirstOrDefault() is { } value && !bool.TryParse(value, out details))
            return Results.Problem(detail: "Expected details=true or details=false.", statusCode: 400);

        var language = languages.Select(query["lang"].FirstOrDefault(), ctx.Request.Headers.AcceptLanguage.ToString());
        if (language is null)
            return Results.Problem(detail: "Unsupported lang. Use en, zh-CN or original.", statusCode: 400);

        var resolution = lookup.Lookup(target, query["provider"].FirstOrDefault());
        switch (resolution.Status)
        {
            case ResolutionStatus.InvalidProvider:
                return Results.Problem(detail: "Unknown or disabled provider.", statusCode: 400);
            case ResolutionStatus.Unsupported:
                return Results.Problem(detail: "No selected provider supports this IP version.", statusCode: 422);
            case ResolutionStatus.Unavailable:
                return Unavailable();
        }

        if (language.ContentLanguage is { } tag) ctx.Response.Headers.ContentLanguage = tag;
        if (language.VaryByAcceptLanguage) ctx.Response.Headers.Append("Vary", "Accept-Language");
        return Results.Json<object>(lookup.Render(target, resolution, language, details));
    }

    private static IResult MissingCaller() =>
        Results.Problem(detail: "Unable to resolve client IP address.", statusCode: 400);

    private static IResult Unavailable() => Results.Problem(
        title: "IP Database Unavailable", statusCode: 503,
        detail: "No suitable database is available.");
}
