using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace IPInfo.Services;

internal sealed class IpDatabaseHealthCheck(DatabaseStatus databases) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new HealthCheckResult(databases.Read().Status));
}
