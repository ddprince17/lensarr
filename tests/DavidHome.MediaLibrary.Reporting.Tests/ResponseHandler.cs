using System.Net;
using System.Text;

namespace DavidHome.MediaLibrary.Reporting.Tests;

internal sealed class ResponseHandler(Func<HttpRequestMessage, string> respond) : HttpMessageHandler
{
    public List<string> Paths { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Paths.Add(request.RequestUri!.AbsolutePath);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(respond(request), Encoding.UTF8, "application/json")
        });
    }
}
