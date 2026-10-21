using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.AI.OpenAI;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class OpenAiTitleSelectorTests
{
    [TestMethod]
    public async Task EveryCatalogEntryIsConsideredInBoundedSlicesWithoutExposingKeysOrPlaybackData()
    {
        var seen = new ConcurrentBag<string>();
        var calls = 0;
        var active = 0;
        var peak = 0;
        using var handler = new TestHttpHandler(async (request, ct) =>
        {
            Interlocked.Increment(ref calls);
            var concurrent = Interlocked.Increment(ref active);
            Interlocked.Exchange(ref peak, Math.Max(peak, concurrent));
            try
            {
                Assert.AreEqual("Bearer", request.Headers.Authorization!.Scheme);
                Assert.AreEqual("private-key", request.Headers.Authorization.Parameter);
                using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                Assert.IsFalse(payload.RootElement.GetProperty("store").GetBoolean());
                Assert.AreEqual("configured-custom-model", payload.RootElement.GetProperty("model").GetString());
                Assert.IsTrue(payload.RootElement.GetProperty("text").GetProperty("format").GetProperty("strict").GetBoolean());
                var input = payload.RootElement.GetProperty("input").GetString()!;
                Assert.IsTrue(input.Length < 84000);
                Assert.IsFalse(input.Contains("canonical-key"));
                Assert.IsFalse(input.Contains("activeSeconds"));
                Assert.IsFalse(input.Contains("filePath"));
                using var data = JsonDocument.Parse(input);
                var catalog = data.RootElement.GetProperty("catalog");
                Assert.IsTrue(catalog.GetArrayLength() <= 200);
                foreach (var title in catalog.EnumerateArray())
                {
                    seen.Add(title.GetProperty("title").GetString()!);
                }

                var allowed = payload.RootElement.GetProperty("text").GetProperty("format").GetProperty("schema").GetProperty("properties")
                    .GetProperty("selections").GetProperty("items").GetProperty("properties").GetProperty("candidateIndex").GetProperty("enum");
                Assert.AreEqual(catalog.GetArrayLength(), allowed.GetArrayLength());
                await Task.Delay(10, ct);
                return Response(new
                {
                    selections = catalog.EnumerateArray().Where(title => title.GetProperty("genres").EnumerateArray().Any(genre => genre.GetString() == "Family"))
                        .Select(title => new { candidateIndex = title.GetProperty("candidateIndex").GetInt32(), reason = "Imported family metadata" }),
                    explanation = "Selected family titles; review content ratings.",
                    unresolvedTerms = Array.Empty<string>()
                });
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        });
        using var http = new HttpClient(handler);
        var candidates = Enumerable.Range(0, 405).Select(index => Candidate(index) with { Genres = index % 7 == 0 ? ["Family"] : ["Drama"] }).ToArray();
        var draft = await new OpenAiTitleSelector(http, new PlainSecrets()).SelectAsync("Preserve movies for children", candidates, Settings(), default);
        Assert.AreEqual(3, calls);
        Assert.AreEqual(405, seen.Count);
        Assert.AreEqual(405, seen.Distinct().Count());
        Assert.IsTrue(peak <= 2);
        CollectionAssert.AreEquivalent(candidates.Where((_, index) => index % 7 == 0).Select(candidate => candidate.Key).ToArray(), draft.Selections.Select(choice => choice.ItemKey).ToArray());
        Assert.IsNull(http.DefaultRequestHeaders.Authorization);
    }

    [TestMethod]
    public async Task MetadataHeavyLibrariesHaveBoundedRequestsAndNoDroppedCandidates()
    {
        var seen = 0;
        using var handler = new TestHttpHandler(async (request, ct) =>
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var input = body.RootElement.GetProperty("input").GetString()!;
            Assert.IsTrue(input.Length < 84000);
            using var data = JsonDocument.Parse(input);
            Interlocked.Add(ref seen, data.RootElement.GetProperty("catalog").GetArrayLength());
            return Response(new
            {
                selections = Array.Empty<object>(),
                explanation = "No matches",
                unresolvedTerms = Array.Empty<string>()
            });
        });
        using var http = new HttpClient(handler);
        var labels = Enumerable.Repeat(new string('x', 400), 24).ToArray();
        var candidates = Enumerable.Range(0, 9).Select(index => Candidate(index) with { Genres = labels, Tags = labels, Collections = labels, Ratings = labels }).ToArray();
        await new OpenAiTitleSelector(http, new PlainSecrets()).SelectAsync("Keep family movies", candidates, Settings(), default);
        Assert.AreEqual(9, seen);
    }

    [DataTestMethod]
    [DataRow("{}")]
    [DataRow("{\"selections\":[{\"candidateIndex\":1,\"reason\":\"Wrong index\"}],\"explanation\":\"Review\",\"unresolvedTerms\":[]}")]
    [DataRow("{\"selections\":[{\"candidateIndex\":-1,\"reason\":\"Wrong index\"}],\"explanation\":\"Review\",\"unresolvedTerms\":[]}")]
    [DataRow("{\"selections\":[{\"candidateIndex\":0,\"reason\":\"A\"},{\"candidateIndex\":0,\"reason\":\"B\"}],\"explanation\":\"Review\",\"unresolvedTerms\":[]}")]
    [DataRow("{\"selections\":[{\"candidateIndex\":0,\"reason\":\"\"}],\"explanation\":\"Review\",\"unresolvedTerms\":[]}")]
    [DataRow("{\"selections\":[{\"reason\":\"Missing index\"}],\"explanation\":\"Review\",\"unresolvedTerms\":[]}")]
    [DataRow("{\"selections\":null,\"explanation\":\"Review\",\"unresolvedTerms\":[]}")]
    [DataRow("{\"selections\":[],\"explanation\":\"\",\"unresolvedTerms\":[]}")]
    public async Task InvalidSelectionsCannotEscapeLocalCatalogValidation(string text)
    {
        using var handler = new ResponseHandler(_ => Envelope(text));
        using var http = new HttpClient(handler);
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => new OpenAiTitleSelector(http, new PlainSecrets()).SelectAsync("Keep family movies", [Candidate(0)], Settings(), default));
        Assert.AreEqual(502, error.StatusCode);
        Assert.IsFalse(error.Message.Contains("private-key"));
    }

    [DataTestMethod]
    [DataRow("{\"status\":\"incomplete\"}")]
    [DataRow("{\"status\":\"completed\",\"output\":[{\"content\":[{\"type\":\"refusal\"}]}]}")]
    [DataRow("null")]
    public async Task RefusedIncompleteAndEmptyResponsesDoNotBecomePartialSelections(string response)
    {
        using var handler = new ResponseHandler(_ => response);
        using var http = new HttpClient(handler);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => new OpenAiTitleSelector(http, new PlainSecrets()).SelectAsync("Keep family movies", [Candidate(0)], Settings(), default));
    }

    [TestMethod]
    public async Task CancellationStopsTheCatalogOperation()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new TestHttpHandler(async (_, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return Response(new
            {
            });
        });
        using var http = new HttpClient(handler);
        using var cancellation = new CancellationTokenSource();
        var work = new OpenAiTitleSelector(http, new PlainSecrets()).SelectAsync("Keep family movies", [.. Enumerable.Range(0, 405).Select(Candidate)], Settings(), cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        try
        {
            await work;
            Assert.Fail("The AI operation must be cancelled.");
        }
        catch (OperationCanceledException)
        {
            Assert.IsTrue(cancellation.IsCancellationRequested);
        }
    }

    [TestMethod]
    public async Task TypedClientUsesTheCurrentCredentialAndLeavesHttpLifetimeToTheFactory()
    {
        var calls = 0;
        using var handler = new TestHttpHandler((request, _) =>
        {
            calls++;
            Assert.AreEqual("key-" + calls, request.Headers.Authorization!.Parameter);
            return Task.FromResult(Response(new
            {
                selections = new[] { new { candidateIndex = 0, reason = "Family film" } },
                explanation = "Review",
                unresolvedTerms = Array.Empty<string>()
            }));
        });
        var services = new ServiceCollection();
        services.AddSingleton<ISecretProtector, PlainSecrets>();
        services.AddOpenAiExceptionRules();
        services.Configure<HttpClientFactoryOptions>(typeof(IExceptionTitleSelector).Name, options => options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = handler));
        await using var provider = services.BuildServiceProvider();
        var selector = provider.GetRequiredService<IExceptionTitleSelector>();
        foreach (var key in new[] { "key-1", "key-2" })
        {
            var result = await selector.SelectAsync("Keep family movies", [Candidate(0)], Settings() with
            {
                AiKeyCiphertext = key
            }, default);
            Assert.AreEqual("canonical-key-0", result.Selections.Single().ItemKey);
        }
        Assert.IsInstanceOfType<OpenAiTitleSelector>(selector);
        Assert.AreEqual(2, calls);
    }

    [TestMethod]
    public async Task EmptyCatalogAndInvalidConfigurationNeverSendAnHttpRequest()
    {
        using var handler = new TestHttpHandler((_, _) => throw new InvalidOperationException("No HTTP request expected"));
        using var http = new HttpClient(handler);
        var selector = new OpenAiTitleSelector(http, new PlainSecrets());
        Assert.AreEqual(0, (await selector.SelectAsync("Keep family movies", [], Settings(), default)).Selections.Length);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => selector.SelectAsync("Keep family movies", [Candidate(0)], Settings() with { AiEnabled = false }, default));
    }

    private static AppSettings Settings() => new() { AiEnabled = true, AiModel = "configured-custom-model", AiKeyCiphertext = "private-key" };
    private static TitleSelectionCandidate Candidate(int index) => new("canonical-key-" + index, "Title " + index, index % 2 == 0 ? MediaKind.Movie : MediaKind.Series, 2000, ["Drama"], [], [], ["PG"]);
    private static string Envelope(string text) => JsonSerializer.Serialize(new { status = "completed", output = new[] { new { type = "message", content = new[] { new { type = "output_text", text } } } } });
    private static HttpResponseMessage Response(object draft) => new(HttpStatusCode.OK) { Content = new StringContent(Envelope(JsonSerializer.Serialize(draft)), Encoding.UTF8, "application/json") };
}
