using System.Net;
using DavidHome.MediaLibrary.Reporting.Integrations.Plex;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class PlexAccountClientTests
{
    [DataTestMethod]
    [DataRow("null")]
    [DataRow("{}")]
    [DataRow("{\"id\":12,\"code\":null}")]
    [DataRow("{\"id\":12,\"code\":\"malformed\"")]
    public async Task IncompatiblePinResponsesFailWithSafeErrors(string json)
    {
        using var handler = new ResponseHandler(_ => json);
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://plex.tv/api/v2/") };

        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => new PlexAccountClient(client).CreatePinAsync("connection", default));

        Assert.AreEqual(502, error.StatusCode);
        Assert.IsFalse(error.Message.Contains(json, StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task FailedNetworkAndHttpRequestsDoNotExposeProviderBodiesOrDisposeTheInjectedClient()
    {
        var calls = 0;
        using var handler = new TestHttpHandler((_, _) => ++calls switch
        {
            1 => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("private-provider-body") }),
            2 => Task.FromException<HttpResponseMessage>(new HttpRequestException("private-request-uri")),
            _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"id":12,"code":"ok"}""") })
        });
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://plex.tv/api/v2/") };
        var transport = new PlexAccountClient(client);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => transport.CreatePinAsync("connection", default));
            Assert.AreEqual(502, error.StatusCode);
            Assert.IsFalse(error.Message.Contains("private-"));
        }
        Assert.AreEqual(12L, (await transport.CreatePinAsync("connection", default)).Id);
        Assert.IsFalse(client.DefaultRequestHeaders.Any());
    }
}
