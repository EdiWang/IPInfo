using IPInfo.Commands;
using IPInfo.Configuration;
using IPInfo.Endpoints;
using IPInfo.Services;
using Microsoft.Extensions.Options;
using System.Reflection;

if (args is ["healthcheck"])
    return await ReadinessProbe.RunAsync();

if (CommandRequest.IsCommand(args))
    return await CommandClient.RunAsync(args);

var version = typeof(Program).Assembly
    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
    ?.InformationalVersion ?? "unknown";

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
if (builder.Environment.IsDevelopment() && Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") != "true")
    builder.Logging.AddSimpleConsole(o => o.SingleLine = true);
else
    builder.Logging.AddJsonConsole();

// Request URLs contain IP addresses. Use the explicit query log settings instead.
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
builder.Logging.AddFilter("Microsoft.Extensions.Diagnostics.HealthChecks", LogLevel.Critical);

// ── IP Databases ─────────────────────────────────────────────────
builder.Services.AddIpInfoServices();
builder.Services.AddSingleton(sp => new CommandPipe(sp.GetRequiredService<IConfiguration>()["IPINFO_INSTANCE"]));
builder.Services.AddSingleton<DatabaseCommands>();
builder.Services.AddHostedService<CommandServer>();
builder.Services.AddOperations();

// Resolve the peer once, even when hosting enables forwarded headers automatically.
builder.Services.PostConfigure<ForwardedHeadersOptions>(options =>
    options.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.None);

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

app.MapProbes();
app.Logger.LogInformation("Starting IPInfo {Version}", version);
app.Services.GetRequiredService<DatabaseStatus>().Read();
app.MapIpInfoEndpoints();

app.Run();
return 0;

public partial class Program;
