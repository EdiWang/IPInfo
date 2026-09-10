using System.Net;

namespace IPInfo.Services;

public static class ClientIpResolver
{
    public static ClientIpResolution? ResolveClientIp(HttpContext context)
    {
        var xff = context.Request.Headers["X-Forwarded-For"].FirstOrDefault();
        if (!string.IsNullOrEmpty(xff))
        {
            var leftmost = xff.Split(',', StringSplitOptions.TrimEntries)[0];
            if (IPAddress.TryParse(leftmost, out var parsed))
            {
                return ClientIpResolution.From(parsed);
            }
        }

        var remote = context.Connection.RemoteIpAddress;
        return remote is null ? null : ClientIpResolution.From(remote);
    }
}
