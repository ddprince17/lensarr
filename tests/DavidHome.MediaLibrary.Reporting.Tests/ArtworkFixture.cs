using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Integrations;
using DavidHome.MediaLibrary.Reporting.Models;
using DavidHome.MediaLibrary.Reporting.Storage.Sqlite;

namespace DavidHome.MediaLibrary.Reporting.Tests;

internal sealed class ArtworkFixture : IDisposable
{
    public static byte[] Png => Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a1ioAAAAASUVORK5CYII=");
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "artwork-tests-" + Guid.NewGuid().ToString("N"));
    public string Key { get; } = Identity.For("test-image");
    public Connection Connection { get; } = new() { Id = "plex", Kind = ProviderKind.Plex, BaseUrl = "https://provider.example.test/base", SecretCiphertext = "private-key" };
    public ConcurrentQueue<string> Requests { get; } = new();
    public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } = _ => Image();
    public HttpClient Http { get; }
    public FileArtworkStore Files { get; }
    public ArtworkHttpClient Cache { get; }

    public ArtworkFixture()
    {
        Files = new FileArtworkStore(Path, NullLogger<FileArtworkStore>.Instance);
        Http = new HttpClient(new TestHttpHandler((request, _) =>
        {
            Requests.Enqueue(request.Method + " " + request.RequestUri!.AbsoluteUri);
            return Task.FromResult(Respond(request));
        }));
        Cache = new ArtworkHttpClient(Http, new PlainSecrets(), Files, NullLogger<ArtworkHttpClient>.Instance, FakeExceptionDiagnostics.Instance);
    }

    public static HttpResponseMessage Image(string? tag = null, DateTimeOffset? modified = null, byte[]? bytes = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes ?? Png) };
        if (tag is not null)
        {
            response.Headers.ETag = new EntityTagHeaderValue('"' + tag + '"');
        }

        response.Content.Headers.LastModified = modified;
        return response;
    }

    public void Dispose()
    {
        Http.Dispose();
        if (Directory.Exists(Path))
        {
            Directory.Delete(Path, true);
        }
    }
}
