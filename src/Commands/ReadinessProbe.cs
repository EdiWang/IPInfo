using System.Net;

namespace IPInfo.Commands;

internal static class ReadinessProbe
{
    internal static readonly Uri Endpoint = new("http://127.0.0.1:8080/health/ready");

    public static async Task<int> RunAsync()
    {
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(3)
        };
        return await CheckAsync(client);
    }

    internal static async Task<int> CheckAsync(HttpClient client)
    {
        try
        {
            using var response = await client.GetAsync(Endpoint, HttpCompletionOption.ResponseHeadersRead);
            return response.StatusCode == HttpStatusCode.OK ? 0 : 1;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            return 1;
        }
    }
}
