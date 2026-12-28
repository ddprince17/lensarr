using System.Diagnostics;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Integrations;
using DavidHome.Lensarr.Integrations.Jellyfin;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class JellyfinVerificationHttpTests
{
    [TestMethod]
    public async Task TwoMoviesUseSixRealHttpReadsEvenOnSearchMiss()
    {
        using var fixture = new JellyfinDeletionContractFixture
        {
            UnrelatedItems = 10000,
            SearchFindsItem = true,
            AdditionalItemId = "66666666666666666666666666666666"
        };
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        long bytes = 0;
        app.MapGet("/{**path}", async (HttpContext context) =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "http://fixture.invalid" + context.Request.Path + context.Request.QueryString);
            request.Headers.TryAddWithoutValidation("Authorization", context.Request.Headers.Authorization.ToString());
            using var response = await fixture.RespondAsync(request, context.RequestAborted);
            var body = await response.Content.ReadAsByteArrayAsync(context.RequestAborted);
            bytes += body.Length;
            context.Response.StatusCode = (int)response.StatusCode;
            context.Response.ContentType = "application/json";
            await context.Response.Body.WriteAsync(body, context.RequestAborted);
        });
        await app.StartAsync();
        using var client = new HttpClient();
        var connector = new JellyfinConnector(new PlatformHttp(client, new PlainSecrets()), NullLogger<JellyfinConnector>.Instance, FakeExceptionDiagnostics.Instance);
        var connection = fixture.Connection with
        {
            BaseUrl = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()
        };
        foreach (var search in new[] { true, false })
        {
            fixture.SearchFindsItem = search;
            for (var run = 0; run < 2; run++)
            {
                fixture.Requests.Clear();
                bytes = 0;
                var timer = Stopwatch.StartNew();
                var other = fixture.Captured with { ExternalId = fixture.AdditionalItemId! };
                if (search)
                {
                    var first = (await connector.ReadForDeletionAsync(connection, fixture.Captured, default)).Items.ToArray();
                    var second = (await connector.ReadForDeletionAsync(connection, other, default)).Items.ToArray();
                    Assert.AreNotEqual(first.Single().Files.Single().Path, second.Single().Files.Single().Path);
                }
                else
                {
                    await Assert.ThrowsExceptionAsync<ReportingException>(() => connector.ReadForDeletionAsync(connection, fixture.Captured, default));
                    await Assert.ThrowsExceptionAsync<ReportingException>(() => connector.ReadForDeletionAsync(connection, other, default));
                }
                timer.Stop();
                Assert.AreEqual(6, fixture.Requests.Count);
                Assert.IsTrue(bytes < 10000);
                Console.WriteLine($"Two-movie inventory verification; searchable={search}; run={run}; requests={fixture.Requests.Count}; responseBytes={bytes}; elapsedMs={timer.Elapsed.TotalMilliseconds:F1}; debugger={Debugger.IsAttached}");
            }
        }
    }
}
