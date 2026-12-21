using IPInfo.Commands;
using IPInfo.Configuration;
using IPInfo.Endpoints;
using IPInfo.Services;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using System.Reflection;
using System.Threading.RateLimiting;

if (CommandRequest.IsCommand(args))
    return await CommandClient.RunAsync(args);

var version = typeof(Program).Assembly
    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
    ?.InformationalVersion ?? "unknown";
Console.WriteLine($"IPInfo v{version}");

var builder = WebApplication.CreateBuilder(args);

builder.Logging.AddSimpleConsole(options =>
{
    options.SingleLine = true;
    options.TimestampFormat = "yyyy-MM-dd HH:mm:ss ";
});

// ── IP Databases ─────────────────────────────────────────────────
builder.Services.AddIpInfoServices();
builder.Services.AddSingleton(sp => new CommandPipe(sp.GetRequiredService<IConfiguration>()["IPINFO_INSTANCE"]));
builder.Services.AddSingleton<DatabaseCommands>();
builder.Services.AddHostedService<CommandServer>();
builder.Services.AddHealthChecks()
    .AddCheck("self", () => Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy(), tags: ["live"])
    .AddCheck<IpDatabaseHealthCheck>("ip-databases", tags: ["ready"]);

// Resolve the peer once, even when hosting enables forwarded headers automatically.
builder.Services.PostConfigure<ForwardedHeadersOptions>(options =>
    options.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.None);

// ── Rate Limiting ────────────────────────────────────────────────
builder.Services.AddRateLimiter();
builder.Services.AddOptions<RateLimiterOptions>().Configure<IOptions<IpInfoOptions>>((options, settings) =>
{
    var limits = settings.Value.RateLimiting;
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, cancellationToken) =>
    {
        var retry = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var delay)
            ? Math.Max(1, (int)Math.Ceiling(delay.TotalSeconds)) : 1;
        context.HttpContext.Response.Headers.RetryAfter = retry.ToString(System.Globalization.CultureInfo.InvariantCulture);
        await Results.Problem(
            type: "https://tools.ietf.org/html/rfc6585#section-4",
            title: "Too Many Requests",
            statusCode: StatusCodes.Status429TooManyRequests,
            detail: "Rate limit exceeded. Please try again later.").ExecuteAsync(context.HttpContext);
    };

    // Global fixed-window limiter
    options.AddFixedWindowLimiter("global", opt =>
    {
        opt.PermitLimit = limits.GlobalPerSecond;
        opt.Window = TimeSpan.FromSeconds(1);
        opt.QueueLimit = 0;
    });

    // Per-IP fixed-window limiter
    options.AddPolicy("per-ip", context =>
    {
        var ip = context.Features.Get<ClientIpResolution>()?.Address.ToString() ?? "unknown";
        return RateLimitPartition.GetFixedWindowLimiter(ip, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = limits.PerIpPerSecond,
            Window = TimeSpan.FromSeconds(1),
            QueueLimit = 0
        });
    });
});

// ── Problem Details ──────────────────────────────────────────────
builder.Services.AddProblemDetails();

var app = builder.Build();
app.UseExceptionHandler();
app.UseStatusCodePages();

var settings = app.Services.GetRequiredService<IOptions<IpInfoOptions>>().Value;
var resolver = new ClientIpResolver(settings.ForwardedHeaders);
app.Use(async (context, next) =>
{
    context.Features.Set(resolver.ResolveClientIp(context));
    await next(context);
});
if (settings.RateLimiting.Enabled)
{
    app.UseRateLimiter();
}

app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = registration => registration.Tags.Contains("live")
});

app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = registration => registration.Tags.Contains("ready")
});

app.MapIpInfoEndpoints();

app.Run();
return 0;

public partial class Program;
