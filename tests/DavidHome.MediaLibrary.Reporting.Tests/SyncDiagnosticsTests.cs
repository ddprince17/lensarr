using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class SyncDiagnosticsTests
{
    [TestMethod]
    public async Task NetworkCausesAndCodesArePersistedAndLoggedWithTheImportIdWithoutCredentials()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        const string token = "configured api+\"token";
        const string owner = "configured-owner-token";
        await fixture.Store.WriteAsync(fixture.Connection("jellyfin", ProviderKind.Jellyfin) with
        {
            SecretCiphertext = token,
            PlexAccountSecretCiphertext = owner
        });
        fixture.Jellyfin.ReadFailure = new HttpRequestException(HttpRequestError.ConnectionError,
            $"Connection refused to https://url-user:url-password@media.test/System/Info?api_key={Uri.EscapeDataString(token)}#fragment-data. " +
            $"Credential: {token}; escaped: {JsonEncodedText.Encode(token)}; owner: {owner}; encoded: {WebUtility.UrlEncode(token)}; base64: {Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(token))}",
            new IOException("Transport closed. X-Api-Key: unknown-key-value", new SocketException((int)SocketError.ConnectionRefused)));

        await fixture.Sync.RefreshAsync();

        var run = (await fixture.Store.ReadAllAsync<SyncRun>()).Single();
        var details = run.TechnicalDetails!;
        StringAssert.Contains(details, "System.Net.Http.HttpRequestException");
        StringAssert.Contains(details, "Connection refused");
        StringAssert.Contains(details, "HTTP request error: ConnectionError");
        StringAssert.Contains(details, "System.IO.IOException");
        StringAssert.Contains(details, "Socket error: ConnectionRefused");
        StringAssert.Contains(details, "Stack trace:");
        StringAssert.Contains(details, "https://media.test/System/Info");
        Assert.IsFalse(details.Contains("/RiderProjects/", StringComparison.Ordinal));
        var logged = fixture.SyncLogger.Messages.Single();
        StringAssert.Contains(logged, run.Id);
        var diagnostic = fixture.SyncLogger.Exceptions.Single()!;
        Assert.AreNotSame(fixture.Jellyfin.ReadFailure, diagnostic);
        StringAssert.Contains(diagnostic.ToString(), details);
        Assert.IsNull(diagnostic.InnerException, "A sanitized snapshot must not retain the raw exception graph.");
        logged += diagnostic.ToString();
        foreach (var sensitive in new[] { token, JsonEncodedText.Encode(token).ToString(), owner, Uri.EscapeDataString(token), WebUtility.UrlEncode(token), "unknown-key-value", "url-user", "url-password", "fragment-data" })
        {
            Assert.IsFalse(details.Contains(sensitive, StringComparison.Ordinal), sensitive);
            Assert.IsFalse(JsonSerializer.Serialize(run).Contains(sensitive, StringComparison.Ordinal), sensitive);
            Assert.IsFalse(logged.Contains(sensitive, StringComparison.Ordinal), sensitive);
        }
        var page = await fixture.Queries.SyncHistoryAsync(null, null, new(), fixture.Now.AddDays(-1));
        Assert.IsNull(page.Items.Single().TechnicalDetails, "Listing summaries must not deserialize or return technical transcripts.");
        Assert.IsNull((await fixture.HistoryStore.LatestAsync(fixture.Now.AddDays(-1), default)).Single().TechnicalDetails);
    }

    [DataTestMethod]
    [DataRow("Request failed for /Items?api_key=unknown-value&userId=private-user", "unknown-value", "Request failed")]
    [DataRow("Connection closed. Authorization: Bearer private-header-value", "private-header-value", "Connection closed")]
    [DataRow("Connection closed. {\"password\": \"private password with spaces\"}", "private password with spaces", "Connection closed")]
    [DataRow("Connection closed. Token='private token with spaces'", "private token with spaces", "Connection closed")]
    public async Task SensitiveTextPatternsAreRedactedEvenWhenTheyAreNotConfiguredCredentials(string message, string sensitive, string expected)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        fixture.Plex.ReadFailure = new HttpRequestException(message);

        await fixture.Sync.RefreshAsync();

        var run = (await fixture.Store.ReadAllAsync<SyncRun>()).Single();
        StringAssert.Contains(run.TechnicalDetails!, expected);
        Assert.IsFalse(run.TechnicalDetails!.Contains(sensitive, StringComparison.Ordinal));
        Assert.IsFalse(string.Join('\n', fixture.SyncLogger.Messages.Concat(fixture.SyncLogger.Exceptions.Select(exception => exception?.ToString()))).Contains(sensitive, StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task LargeExceptionChainsAreBoundedAndExpireWithTheDiagnosticRecord()
    {
        await using var fixture = new TestFixture(retentionDays: 7);
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        Exception exception = new IOException(new string('x', 50_000));
        for (var index = 0; index < 10; index++)
        {
            exception = new IOException("Failure " + index, exception);
        }

        fixture.Plex.ReadFailure = exception;

        await fixture.Sync.RefreshAsync();

        var run = (await fixture.Store.ReadAllAsync<SyncRun>()).Single();
        Assert.IsTrue(run.TechnicalDetails!.Length <= 16_384);
        StringAssert.Contains(run.TechnicalDetails, "Additional exception details omitted");
        run.QueuedAt = fixture.Now.AddDays(-8);
        await fixture.Store.WriteAsync(run);
        Assert.AreEqual(1, await fixture.History.PruneAsync(default));
        Assert.IsNull(await fixture.Store.ReadAsync<SyncRun>(run.Id));
    }
}
