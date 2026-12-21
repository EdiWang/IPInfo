using System.Collections.Concurrent;
using System.Net;

namespace IPInfo.Tests;

internal sealed class FakeHttp : HttpMessageHandler, IHttpClientFactory
{
    public ConcurrentQueue<string> Requests { get; } = new();
    public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Respond { get; set; } =
        (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));

    public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken token)
    {
        Requests.Enqueue(message.RequestUri!.AbsoluteUri);
        return Respond(message, token);
    }
}
