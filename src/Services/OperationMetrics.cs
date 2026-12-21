using IPInfo.Configuration;
using IPInfo.Models;
using Microsoft.Extensions.Options;
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace IPInfo.Services;

internal sealed class OperationMetrics
{
    private readonly Counter<long> _lookups;
    private readonly Histogram<double> _duration;
    private readonly Counter<long> _failures;
    private readonly Counter<long> _rejections;

    public OperationMetrics(IMeterFactory factory, DatabaseStatus databases)
    {
        var meter = factory.Create("IPInfo");
        _lookups = meter.CreateCounter<long>("ipinfo.lookups");
        _duration = meter.CreateHistogram<double>("ipinfo.lookup.duration", "s");
        _failures = meter.CreateCounter<long>("ipinfo.update.failures");
        _rejections = meter.CreateCounter<long>("ipinfo.rate_limit.rejections");
        meter.CreateObservableGauge("ipinfo.database.available", databases.Measurements);
    }

    public void UpdateFailed(string key) => _failures.Add(1, new KeyValuePair<string, object?>("database", key));
    public void Rejected() => _rejections.Add(1);
    public void Lookup(int status, long start)
    {
        var tag = new KeyValuePair<string, object?>("status", status);
        _lookups.Add(1, tag);
        _duration.Record(Stopwatch.GetElapsedTime(start).TotalSeconds, tag);
    }
}

internal sealed class LookupObserver(OperationMetrics metrics, IOptions<IpInfoOptions> settings,
    ILogger<LookupObserver> logger) : IEndpointFilter
{
    private readonly QueryLogOptions _options = settings.Value.QueryLogging;

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var start = Stopwatch.GetTimestamp();
        var status = 500;
        try
        {
            var result = await next(context);
            status = (result as IStatusCodeHttpResult)?.StatusCode ?? 200;
            if (_options.Enabled && result is IValueHttpResult { Value: IpLookupResponse response })
            {
                var http = context.HttpContext;
                logger.LogInformation("Lookup found={Found} client={ClientIp} target={QueryIp} country={Country} region={Region} city={City} agent={UserAgent}",
                    response.Found,
                    _options.IncludeClientIp ? http.Features.Get<ClientIpResolution>()?.Address.ToString() : null,
                    _options.IncludeQueryIp ? response.Ip : null,
                    _options.IncludeLocation ? response.Country : null,
                    _options.IncludeLocation ? response.Region : null,
                    _options.IncludeLocation ? response.City : null,
                    _options.IncludeUserAgent ? http.Request.Headers.UserAgent.ToString() : null);
            }
            return result;
        }
        finally
        {
            metrics.Lookup(status, start);
        }
    }
}
