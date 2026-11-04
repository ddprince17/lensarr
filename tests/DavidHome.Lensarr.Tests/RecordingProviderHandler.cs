using System.Net;
using System.Text;

namespace DavidHome.Lensarr.Tests;

internal sealed class RecordingProviderHandler(Func<HttpRequestMessage, string> respond) : HttpMessageHandler
{
    internal List<(HttpMethod Method, string Path, string Body)> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Add((request.Method, request.RequestUri!.PathAndQuery, request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct)));
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(respond(request), Encoding.UTF8, "application/json") };
    }
}
