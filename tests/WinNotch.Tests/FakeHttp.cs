using System.Net;
using System.Net.Http;

namespace WinNotch.Tests;

sealed class FakeHttp : HttpMessageHandler
{
    public HttpStatusCode Status = HttpStatusCode.OK;
    public string Body = "{}";
    public string? LastBody;
    public Uri? LastUrl;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        LastUrl = request.RequestUri;
        LastBody = request.Content == null ? null : await request.Content.ReadAsStringAsync(ct);
        return new(Status) { Content = new StringContent(Body) };
    }
}
