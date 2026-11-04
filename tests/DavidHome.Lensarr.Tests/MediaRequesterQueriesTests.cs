using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class MediaRequesterQueriesTests
{
    [TestMethod]
    public async Task RequestEventsUseTypedMediaIdsAndConnectionQualifiedAccountsWithCanonicalPeople()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync([fixture.Connection("plex"), Seerr(fixture, "first"), Seerr(fixture, "second")]);
        await fixture.SeedAsync(fixture.Movie("plex"));
        var title = (await fixture.Queries.TitlesAsync(new())).Items.Single().Item;
        await fixture.Store.WriteManyAsync([
            new Person { Id = "canonical", Name = "Reviewed name", NameOverridden = true },
            new Person { Id = "merged", Name = "Old name", MergedIntoId = "canonical" },
            new Person { Id = "second-person", Name = "Other requester" },
            new Person { Id = "plex-person", Name = "Must not match" }]);
        await fixture.Store.WriteManyAsync([
            new ExternalUser { Id = "first-account", ConnectionId = "first", ExternalId = "7", PersonId = "merged", Name = "Provider name" },
            new ExternalUser { Id = "second-account", ConnectionId = "second", ExternalId = "7", PersonId = "second-person", Name = "Provider name" },
            new ExternalUser { Id = "plex-account", ConnectionId = "plex", ExternalId = "8", PersonId = "plex-person", Name = "Must not match" }]);
        var request = Request("a", "first", fixture.Now);
        await fixture.Store.WriteManyAsync([request, request with { Id = "b", RequestedAt = fixture.Now.AddDays(-1) },
            request with { Id = "c", ConnectionId = "second" },
            request with { Id = "unmapped-id", ExternalUserId = "8", RequesterName = "Retained Seerr name" },
            request with { Id = "wrong-kind", Kind = MediaKind.Series },
            request with { Id = "unconfigured", ConnectionId = "removed" },
            request with { Id = "wrong-provider", ConnectionId = "plex" },
            request with { Id = "wrong-movie", TmdbId = "999" }]);

        var report = await new SqliteMediaRequesterQueries(fixture.DatabasePath).ReadAsync(title.Key, new());

        Assert.AreEqual(4, report.Requests.Items.Length);
        Assert.AreEqual(2, report.Requests.Items.Count(item => item.PersonId == "canonical"));
        Assert.IsTrue(report.Requests.Items.Where(item => item.PersonId == "canonical").All(item => item.Name == "Reviewed name"));
        Assert.AreEqual("second-person", report.Requests.Items.Single(item => item.Id == "c").PersonId);
        var unmapped = report.Requests.Items.Single(item => item.Id == "unmapped-id");
        Assert.IsNull(unmapped.PersonId);
        Assert.AreEqual("Retained Seerr name", unmapped.Name);
        Assert.AreEqual(RequesterIdentity.Unmapped, unmapped.Identity);
        Assert.AreEqual(2, report.Sources.Length);
        Assert.AreEqual(3, (await fixture.Store.ReadAllAsync<ExternalUser>()).Length, "Reading attribution must not create or merge accounts.");
        Assert.AreEqual("canonical", (await fixture.Store.ReadAsync<Person>("merged"))!.MergedIntoId);
    }

    [TestMethod]
    public async Task TvScopeUsesRootProviderIdsAndRetainsSpecialsRepeatRequestsAndUnknownScope()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync([fixture.Connection("plex"), Seerr(fixture, "seerr")]);
        var series = fixture.Movie("plex") with { Kind = MediaKind.Series, ProviderIds = new() { ["tvdb"] = "456", ["tmdb"] = "123" } };
        var episode = fixture.Movie("plex", "episode", "episode-only") with { Kind = MediaKind.Episode, SeriesExternalId = "1", SeasonNumber = 2, EpisodeNumber = 3 };
        await fixture.SeedAsync(series, episode);
        var title = (await fixture.Queries.TitlesAsync(new())).Items.Single().Item;
        var request = Request("season", "seerr", fixture.Now) with { Kind = MediaKind.Series, TmdbId = null, TvdbId = "456", Seasons = [2, 0, 2, -1], Is4K = true };
        await fixture.Store.WriteManyAsync([request, request with { Id = "scope-unknown", Seasons = [] },
            request with { Id = "episode-only", TmdbId = "episode-only", TvdbId = null },
            request with { Id = "conflicting-tmdb", TmdbId = "contradiction" },
            request with { Id = "conflicting-tvdb", TmdbId = "123", TvdbId = "contradiction" }]);

        var report = await new SqliteMediaRequesterQueries(fixture.DatabasePath).ReadAsync(title.Key, new());

        Assert.AreEqual(MediaKind.Series, report.Kind);
        Assert.IsTrue(report.HasProviderIds);
        Assert.AreEqual(2, report.Requests.Items.Length);
        CollectionAssert.AreEqual(new[] { 0, 2 }, report.Requests.Items.Single(item => item.Id == "season").Seasons);
        Assert.IsTrue(report.Requests.Items.Single(item => item.Id == "season").Is4K);
        Assert.AreEqual(0, report.Requests.Items.Single(item => item.Id == "scope-unknown").Seasons.Length);
        Assert.IsTrue(report.Requests.Items.All(item => item.Identity == RequesterIdentity.Unavailable && item.PersonId is null && item.Name is null));
    }

    [TestMethod]
    public async Task DetachedMissingAndUnresolvedAccountsDoNotFabricatePeopleLinks()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync([fixture.Connection("plex"), Seerr(fixture, "seerr")]);
        await fixture.SeedAsync(fixture.Movie("plex"));
        var title = (await fixture.Queries.TitlesAsync(new())).Items.Single().Item;
        await fixture.Store.WriteAsync(new Person { Id = "unresolved", Name = "Account 7" });
        await fixture.Store.WriteManyAsync([
            new ExternalUser { Id = "stub", ConnectionId = "seerr", ExternalId = "7", PersonId = "unresolved", Name = "Account 7", IdentityResolved = false },
            new ExternalUser { Id = "detached", ConnectionId = "seerr", ExternalId = "8", PersonId = "", Name = "Detached account", PersonLinkOverridden = true },
            new ExternalUser { Id = "deleted", ConnectionId = "seerr", ExternalId = "9", PersonId = "missing", Name = "Retained account" }]);
        var request = Request("stub-request", "seerr", fixture.Now);
        await fixture.Store.WriteManyAsync([request, request with { Id = "detached-request", ExternalUserId = "8" },
            request with { Id = "missing-profile", ExternalUserId = "9" },
            request with { Id = "no-id", ExternalUserId = "", RequesterName = "Name without account ID" }]);

        var items = (await new SqliteMediaRequesterQueries(fixture.DatabasePath).ReadAsync(title.Key, new())).Requests.Items;

        Assert.IsTrue(items.All(item => item.PersonId is null));
        Assert.AreEqual(RequesterIdentity.Unavailable, items.Single(item => item.Id == "stub-request").Identity);
        Assert.IsNull(items.Single(item => item.Id == "stub-request").Name);
        Assert.AreEqual("Detached account", items.Single(item => item.Id == "detached-request").Name);
        Assert.AreEqual(RequesterIdentity.Unmapped, items.Single(item => item.Id == "missing-profile").Identity);
        Assert.AreEqual("Name without account ID", items.Single(item => item.Id == "no-id").Name);
    }

    [TestMethod]
    public async Task PagingIsBoundedStableAndScopedAndRetainsUnknownDatesAndStatuses()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync([fixture.Connection("plex"), Seerr(fixture, "seerr")]);
        await fixture.SeedAsync(fixture.Movie("plex"));
        var title = (await fixture.Queries.TitlesAsync(new())).Items.Single().Item;
        var request = Request("", "seerr", fixture.Now);
        await fixture.Store.WriteManyAsync(Enumerable.Range(0, 39).Select(index => request with
        {
            Id = index.ToString("D3"),
            RequestedAt = index < 38 ? fixture.Now : null,
            Status = (index % 7).ToString()
        }).Concat(Enumerable.Range(0, 300).Select(index => request with { Id = "other-" + index, TmdbId = "other" })));
        var queries = new SqliteMediaRequesterQueries(fixture.DatabasePath);
        var items = new List<MediaRequester>();
        string? cursor = null;
        string? firstCursor = null;
        do
        {
            var report = await queries.ReadAsync(title.Key, new() { PageSize = 7, Cursor = cursor });
            Assert.IsTrue(report.Requests.Items.Length <= 7);
            items.AddRange(report.Requests.Items);
            cursor = report.Requests.NextCursor;
            firstCursor ??= cursor;
            Assert.AreEqual(items.Count < 39, report.Requests.HasMore);
        }
        while (cursor is not null);

        Assert.AreEqual(39, items.Select(item => item.Id).Distinct().Count());
        Assert.IsNull(items.Last().RequestedAt);
        CollectionAssert.IsSubsetOf(new[] { "Pending", "Approved", "Declined", "Failed", "Completed", "Status unavailable" }, items.Select(item => item.Status).Distinct().ToArray());
        await Assert.ThrowsExactlyAsync<ReportingException>(() => queries.ReadAsync(title.Key, new() { PageSize = 101 }));
        await Assert.ThrowsExactlyAsync<ReportingException>(() => queries.ReadAsync(title.Key, new() { Days = 30 }));
        await Assert.ThrowsExactlyAsync<ReportingException>(() => queries.ReadAsync(title.Key, new() { Cursor = firstCursor, PageSize = 12 }));
        await Assert.ThrowsExactlyAsync<ReportingException>(() => queries.ReadAsync("missing", new()));
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = fixture.DatabasePath }.ToString());
        await connection.OpenAsync();
        foreach (var provider in new[] { "tmdb", "tvdb" })
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"EXPLAIN QUERY PLAN SELECT id,json FROM documents WHERE type='MediaRequest' AND json_extract(json,'$.kind')='series' AND json_extract(json,'$.{provider}Id')='123'";
            await using var reader = await command.ExecuteReaderAsync();
            Assert.IsTrue(await reader.ReadAsync());
            StringAssert.Contains(reader.GetString(3), "reporting_request_" + provider);
        }
    }

    [TestMethod]
    public async Task SourcesExplainDisabledFailedNeverImportedIncompleteAndStaleEvidenceWithoutLeakingSecrets()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.SeedAsync(fixture.Movie("plex") with { ProviderIds = [] });
        var title = (await fixture.Queries.TitlesAsync(new())).Items.Single().Item;
        var queries = new SqliteMediaRequesterQueries(fixture.DatabasePath, new ManualTimeProvider(fixture.Now));
        Assert.AreEqual(0, (await queries.ReadAsync(title.Key, new())).Sources.Length);
        var healthy = Seerr(fixture, "current");
        await fixture.Store.WriteManyAsync([healthy,
            healthy with { Id = "disabled", Enabled = false },
            healthy with { Id = "failed", Error = "secret credential in provider error" },
            healthy with { Id = "never", LastSuccessfulSync = null },
            healthy with { Id = "incomplete", Warnings = ["Incomplete"] },
            healthy with { Id = "stale", LastSuccessfulSync = fixture.Now.AddDays(-2) },
            healthy with { Id = "missing-config", SecretCiphertext = "" }]);

        var report = await queries.ReadAsync(title.Key, new());

        Assert.IsFalse(report.HasProviderIds);
        Assert.AreEqual(0, report.Requests.Items.Length);
        var states = report.Sources.ToDictionary(source => source.ConnectionId, source => source.State);
        Assert.AreEqual(RequestImportState.Current, states["current"]);
        Assert.AreEqual(RequestImportState.Disabled, states["disabled"]);
        Assert.AreEqual(RequestImportState.Unavailable, states["failed"]);
        Assert.AreEqual(RequestImportState.NotImported, states["never"]);
        Assert.AreEqual(RequestImportState.Incomplete, states["incomplete"]);
        Assert.AreEqual(RequestImportState.Stale, states["stale"]);
        Assert.AreEqual(RequestImportState.Unavailable, states["missing-config"]);
        var json = System.Text.Json.JsonSerializer.Serialize(report, ModelJson.Options);
        Assert.IsFalse(json.Contains("secret", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(json.Contains("baseUrl", StringComparison.OrdinalIgnoreCase));
    }

    private static Connection Seerr(TestFixture fixture, string id) => fixture.Connection(id, ProviderKind.Seerr) with { SecretCiphertext = "isolated-fixture" };

    private static MediaRequest Request(string id, string connection, DateTimeOffset requested) => new()
    {
        Id = id,
        ConnectionId = connection,
        ExternalId = id,
        ExternalUserId = "7",
        Kind = MediaKind.Movie,
        TmdbId = "123",
        RequestedAt = requested,
        LastObservedAt = requested,
        Status = "2"
    };
}
