using System.Text.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Integrations;
using DavidHome.Lensarr.Integrations.Tautulli;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class TautulliSystemIdentityTests
{
    [TestMethod]
    public async Task ProviderIdNotDisplayNameRecognizesOnlyTautullisReservedFallback()
    {
        using var client = new HttpClient(new ResponseHandler(request => request.RequestUri!.Query switch
        {
            var query when query.Contains("get_server_info") => """{"response":{"result":"success","data":{"pms_identifier":"pms","pms_version":"1"}}}""",
            var query when query.Contains("get_users") => """{"response":{"result":"success","data":[{"user_id":0,"friendly_name":"Renamed viewer","email":"unverified@example.test"},{"user_id":7,"friendly_name":"Local"}]}}""",
            _ => """{"response":{"result":"success","data":{"recordsFiltered":0,"data":[]}}}"""
        }));
        var connector = new TautulliConnector(new PlatformHttp(client, new PlainSecrets()));
        var snapshot = await connector.ReadAsync(new()
        {
            Id = "tautulli",
            Kind = ProviderKind.Tautulli,
            BaseUrl = "https://synthetic.test",
            MediaServerConnectionId = "plex"
        }, null, default);
        Assert.IsTrue(snapshot.Users.Single(user => user.ExternalId == "0").IsSystemIdentity);
        Assert.IsFalse(snapshot.Users.Single(user => user.ExternalId == "0").IdentityResolved);
        Assert.IsFalse(snapshot.Users.Single(user => user.ExternalId == "7").IsSystemIdentity);
        Assert.IsTrue(snapshot.Users.Single(user => user.ExternalId == "7").IdentityResolved);
        Assert.IsFalse(ProviderSystemIdentity.IsKnown(ProviderKind.Plex, "0"));
        Assert.IsFalse(ProviderSystemIdentity.IsKnown(ProviderKind.Jellyfin, "0"));
        await using var fixture = new TestFixture();
        await PrepareAsync(fixture);
        fixture.Tautulli.Snapshot = snapshot;
        await fixture.Sync.RefreshConnectionAsync("tautulli", "admin", default);
        var person = (await fixture.Store.ReadAllAsync<Person>()).Single();
        Assert.AreEqual("Local", person.Name);
        Assert.IsFalse(person.IsSystemIdentity || person.ReportEnabled || person.LibraryAccessConfirmed);
        Assert.AreEqual("7", (await fixture.Queries.AccountChoicesAsync(new())).Items.Single().ExternalId);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DirectoryAndHistoryOnlyImportsRetainAnonymousIndexedActivityWithoutCreatingAPerson(bool directory)
    {
        await using var fixture = new TestFixture();
        await PrepareAsync(fixture);
        fixture.Tautulli.Snapshot = Snapshot(fixture, directory);
        await fixture.Sync.RefreshConnectionAsync("tautulli", "admin", default);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<Person>()).Length);
        var account = (await fixture.Store.ReadAllAsync<ExternalUser>()).Single();
        Assert.IsTrue(account.IsSystemIdentity);
        Assert.IsFalse(account.IdentityResolved);
        Assert.AreEqual("", account.PersonId);
        var indexed = (await fixture.Queries.TitlesAsync(new())).Items.Single();
        Assert.AreEqual(1, indexed.Plays);
        Assert.AreEqual(0, indexed.UniqueViewers);
        Assert.IsNotNull(indexed.LastPlayedAt);
        Assert.AreEqual(0, (await fixture.Queries.PeopleAsync(new())).Items.Length);
        var snapshot = await fixture.Catalog.ReadAsync();
        Assert.AreEqual(1, AnalyticsService.SelectEvents(snapshot).Length);
        Assert.AreEqual(0, AnalyticsService.UserPersonMap(snapshot).Count);
        var cleanup = (await fixture.Queries.CleanupAsync(new() { IncludeNeverPlayed = true }, new() { ShowBlocked = true })).Items.Single();
        Assert.IsFalse(cleanup.Eligible, "Unidentified recent viewing must never turn into unwatched media.");
        Assert.IsNotNull(cleanup.Metrics.LastPlayedAt);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OldSystemOnlyAliasProfileIsRetainedButHiddenIncludingAlreadyUnresolvedAccount(bool unresolved)
    {
        await using var fixture = new TestFixture();
        await PrepareAsync(fixture);
        var accountId = Identity.For("tautulli", "0");
        var person = new Person
        {
            Id = unresolved ? Identity.For("person", accountId) : "retained",
            Name = "Reviewed label",
            Email = "reviewed@example.test",
            NameOverridden = true,
            EmailOverridden = true,
            ReportEnabled = true,
            LibraryAccessConfirmed = true,
            AllowedLibraryIds = ["plex:movies"]
        };
        await fixture.Store.WriteAsync(person);
        await fixture.Store.WriteAsync(new Person { Id = "alias", MergedIntoId = person.Id });
        await fixture.Store.WriteAsync(new ExternalUser
        {
            Id = accountId,
            ConnectionId = "tautulli",
            ExternalId = "0",
            PersonId = unresolved ? "" : "alias",
            Name = "Renamed viewer",
            IdentityResolved = !unresolved
        });
        var tautulli = (await fixture.Store.ReadAsync<Connection>("tautulli"))!;
        await fixture.Store.WriteAsync(tautulli with { DetailedHistoryFrom = DateTimeOffset.MinValue, PlaybackHistoryVersion = 1 });
        fixture.Tautulli.Snapshot = Snapshot(fixture, true);
        await fixture.Store.WriteAsync(fixture.Tautulli.Snapshot.Events.Single());
        // Simulate the pre-fix projected association, including an already-cleared canonical link.
        await using (var legacy = new SqliteConnection($"Data Source={fixture.DatabasePath}"))
        {
            await legacy.OpenAsync();
            await using var command = legacy.CreateCommand();
            command.CommandText = """
                INSERT OR REPLACE INTO reporting_accounts(connection,external,person,account) VALUES('tautulli','0',$person,$account);
                UPDATE reporting_events SET person=$person WHERE id='anonymous-play';
                UPDATE reporting_daily SET person=$person;
                UPDATE reporting_totals SET person=$person;
                """;
            command.Parameters.AddWithValue("$person", person.Id);
            command.Parameters.AddWithValue("$account", accountId);
            await command.ExecuteNonQueryAsync();
        }
        await fixture.Sync.RefreshConnectionAsync("tautulli", "admin", default);
        await using (var repaired = new SqliteConnection($"Data Source={fixture.DatabasePath}"))
        {
            await repaired.OpenAsync();
            await using var command = repaired.CreateCommand();
            command.CommandText = "SELECT person FROM reporting_events WHERE id='anonymous-play'";
            Assert.AreEqual(DBNull.Value, await command.ExecuteScalarAsync());
        }
        var retained = (await fixture.Store.ReadAsync<Person>(person.Id))!;
        Assert.IsTrue(retained.IsSystemIdentity);
        Assert.IsNotNull(retained.SystemIdentityInvalidatedAt);
        Assert.AreEqual(person.Name, retained.Name);
        Assert.AreEqual(person.Email, retained.Email);
        Assert.IsTrue(retained.NameOverridden && retained.EmailOverridden && retained.ReportEnabled && retained.LibraryAccessConfirmed);
        CollectionAssert.AreEqual(person.AllowedLibraryIds, retained.AllowedLibraryIds);
        Assert.AreEqual(0, (await fixture.Queries.PeopleAsync(new())).Items.Length);
        Assert.AreEqual(1, (await fixture.Queries.TitlesAsync(new())).Items.Single().Plays);
        await fixture.Store.WriteAsync(new Person { Id = "warm-real", Name = "Real" });
        await fixture.Store.WriteAsync(new ExternalUser { Id = "warm-account", ConnectionId = "plex", ExternalId = "55", PersonId = "warm-real", Name = "Real" });
        await using var database = new SqliteConnection($"Data Source={fixture.DatabasePath}");
        await database.OpenAsync();
        await using var probe = database.CreateCommand();
        probe.CommandText = """
            CREATE TRIGGER reject_repeat_accounts BEFORE DELETE ON reporting_accounts BEGIN SELECT RAISE(ABORT,'unexpected repeated account rebuild'); END;
            CREATE TRIGGER reject_repeat_identity BEFORE UPDATE ON documents WHEN old.type IN ('ExternalUser','Person') BEGIN SELECT RAISE(ABORT,'unexpected repeated identity write'); END;
            """;
        await probe.ExecuteNonQueryAsync();
        var before = JsonSerializer.Serialize((await fixture.Store.ReadAsync<ExternalUser>(accountId))!, ModelJson.Options);
        await fixture.Sync.RefreshConnectionAsync("tautulli", "admin", default);
        Assert.IsTrue((await fixture.Store.ReadAllAsync<SyncRun>()).All(run => run.Status == SyncRunStatus.Succeeded));
        Assert.AreEqual(before, JsonSerializer.Serialize((await fixture.Store.ReadAsync<ExternalUser>(accountId))!, ModelJson.Options));
        Assert.AreEqual(retained.SystemIdentityInvalidatedAt, (await fixture.Store.ReadAsync<Person>(person.Id))!.SystemIdentityInvalidatedAt);
    }

    [TestMethod]
    public async Task MixedSystemOnlyAndRestoredProfilesRecomputeFromRealAccountsWithoutLosingPreferences()
    {
        await using var fixture = new TestFixture();
        await PrepareAsync(fixture);
        var profile = new Person
        {
            Id = "reviewed",
            Name = "Reviewed Local",
            Email = "reviewed@example.test",
            NameOverridden = true,
            EmailOverridden = true,
            ReportEnabled = true,
            LibraryAccessConfirmed = true,
            AllowedLibraryIds = ["plex:movies"]
        };
        await fixture.Store.WriteManyAsync([profile, new Person { Id = "other", Name = "Other" }]);
        var real = new ExternalUser { Id = "real-zero", ConnectionId = "plex", ExternalId = "0", Name = "Local", PersonId = profile.Id };
        await fixture.Store.WriteManyAsync([
            real,
            new ExternalUser { Id = Identity.For("tautulli", "0"), ConnectionId = "tautulli", ExternalId = "0", Name = "Local", PersonId = profile.Id }
        ]);
        await fixture.Authentication.CreateUserAsync("local-login", "viewer", profile.Id);
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "local-login")], "test"))
        };
        fixture.Tautulli.Snapshot = Snapshot(fixture, true);
        await fixture.Sync.RefreshConnectionAsync("tautulli", "admin", default);
        Assert.IsFalse((await fixture.Store.ReadAsync<Person>(profile.Id))!.IsSystemIdentity);
        Assert.AreEqual(profile.Id, await fixture.CurrentPerson.PersonIdAsync(context, default));
        var choices = await fixture.Queries.AccountChoicesAsync(new());
        Assert.AreEqual(real.Id, choices.Items.Single().Id);
        Assert.AreEqual(1, (await fixture.Queries.PeopleAsync(new() { Search = "Reviewed Local" })).Items.Length);

        await fixture.Store.WriteAsync(real with { PersonId = "other" });
        await fixture.Sync.RefreshConnectionAsync("tautulli", "admin", default);
        var retired = (await fixture.Store.ReadAsync<Person>(profile.Id))!;
        Assert.IsTrue(retired.IsSystemIdentity);
        Assert.IsNull(await fixture.CurrentPerson.PersonIdAsync(context, default));
        Assert.AreEqual(0, (await fixture.Queries.PeopleAsync(new() { Search = "Reviewed Local" })).Items.Length);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Queries.PersonDetailsAsync(profile.Id, new()));
        var preferences = new PersonPreferenceService(fixture.Store, fixture.Gate);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => preferences.UpdateAsync([profile.Id], false, false, "admin", default));

        var links = new PersonAccountService(fixture.Store, fixture.Gate, fixture.Clock);
        await links.LinkAsync(real.Id, profile.Id, "other", "admin", default);
        var restored = (await fixture.Store.ReadAsync<Person>(profile.Id))!;
        Assert.IsFalse(restored.IsSystemIdentity);
        Assert.AreEqual(retired.SystemIdentityInvalidatedAt, restored.SystemIdentityInvalidatedAt);
        Assert.AreEqual(profile.Name, restored.Name);
        Assert.AreEqual(profile.Email, restored.Email);
        Assert.IsTrue(restored.ReportEnabled && restored.LibraryAccessConfirmed && restored.NameOverridden && restored.EmailOverridden);
        CollectionAssert.AreEqual(profile.AllowedLibraryIds, restored.AllowedLibraryIds);
        Assert.AreEqual(profile.Id, await fixture.CurrentPerson.PersonIdAsync(context, default));
        Assert.AreEqual(1, (await fixture.Queries.PeopleAsync(new() { Search = "Reviewed Local" })).Items.Length);
        Assert.IsFalse(AnalyticsService.UserPersonMap(await fixture.Catalog.ReadAsync()).ContainsKey(Identity.For("tautulli", "0")));
    }

    [TestMethod]
    public async Task MutationGuardsUseProviderProofBeforeMarkersAndCannotCountThePlaceholderAsARemainingAccount()
    {
        await using var fixture = new TestFixture();
        await PrepareAsync(fixture);
        await fixture.Store.WriteManyAsync([new Person { Id = "source", Name = "Source" }, new Person { Id = "target", Name = "Target" }]);
        var system = new ExternalUser { Id = "system", ConnectionId = "tautulli", ExternalId = "0", Name = "Renamed", PersonId = "source" };
        var real = new ExternalUser { Id = "real", ConnectionId = "plex", ExternalId = "0", Name = "Local", PersonId = "source" };
        await fixture.Store.WriteManyAsync([system, real]);
        var links = new PersonAccountService(fixture.Store, fixture.Gate);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => links.LinkAsync(system.Id, "target", "source", "admin", default));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => links.UnlinkAsync(system.Id, "source", "admin", default));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => links.UnlinkAsync(real.Id, "source", "admin", default));
        Assert.AreEqual("source", (await fixture.Store.ReadAsync<ExternalUser>(system.Id))!.PersonId);
        await links.LinkAsync(real.Id, "target", "source", "admin", default);
        Assert.AreEqual("target", (await fixture.Store.ReadAsync<ExternalUser>(real.Id))!.PersonId);
        Assert.AreEqual("", (await fixture.Store.ReadAsync<ExternalUser>(system.Id))!.PersonId);
    }

    [TestMethod]
    public async Task UnattributedZeroCounterPreservesLibraryAndServerScopedRecentActivity()
    {
        await using var fixture = new TestFixture();
        await PrepareAsync(fixture);
        var counter = new UsageCounter
        {
            Id = "anonymous-counter",
            ConnectionId = "plex",
            ExternalItemId = "1",
            ExternalUserId = "0",
            PlayCount = 0,
            LastPlayedAt = fixture.Now.AddMinutes(-10),
            HasResumePosition = true
        };
        await fixture.Store.WriteAsync(counter);
        fixture.Tautulli.Snapshot = Snapshot(fixture, true) with { Events = [] };
        await fixture.Sync.RefreshConnectionAsync("tautulli", "admin", default);
        Assert.AreEqual(counter, await fixture.Store.ReadAsync<UsageCounter>(counter.Id));
        foreach (var libraries in new[] { Array.Empty<string>(), new[] { "plex:movies" } })
        {
            var request = new ListingRequest { MediaServerId = "plex", ShowBlocked = true };
            var title = (await fixture.Queries.TitlesAsync(request)).Items.Single();
            Assert.AreEqual(0, title.ProviderPlayCount);
            Assert.IsTrue(Math.Abs((counter.LastPlayedAt!.Value - title.LastPlayedAt!.Value).TotalMilliseconds) < 2, "Indexed recency retains SQLite date precision.");
            Assert.AreEqual(0, title.UniqueViewers);
            var candidate = (await fixture.Queries.CleanupAsync(new() { IncludeNeverPlayed = true, LibraryIds = libraries }, request)).Items.Single();
            Assert.IsFalse(candidate.Eligible);
            Assert.IsTrue(Math.Abs((counter.LastPlayedAt!.Value - candidate.Metrics.LastPlayedAt!.Value).TotalMilliseconds) < 2, "Scoped indexed recency retains SQLite date precision.");
        }
    }

    [TestMethod]
    public async Task DuplicateGuardsAndQueriesCannotTreatAnUnmarkedSystemAccountAsARealProfile()
    {
        await using var fixture = new TestFixture();
        await PrepareAsync(fixture);
        await fixture.Store.WriteManyAsync([
            new Person { Id = "system-profile", Name = "Local", Email = "same@example.test", ReportEnabled = true },
            new Person { Id = "real-profile", Name = "Local", Email = "same@example.test" }
        ]);
        await fixture.Store.WriteManyAsync([
            new ExternalUser { Id = Identity.For("tautulli", "0"), ConnectionId = "tautulli", ExternalId = "0", PersonId = "system-profile", Name = "Local", Email = "same@example.test" },
            new ExternalUser { Id = "real", ConnectionId = "plex", ExternalId = "42", PersonId = "real-profile", Name = "Local", Email = "same@example.test" }
        ]);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Duplicates.MergeAsync("system-profile", "real-profile", null, "admin", default));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Duplicates.KeepSeparateAsync("system-profile", "real-profile", "same@example.test", "admin", default));
        fixture.Tautulli.Snapshot = Snapshot(fixture, true);
        await fixture.Sync.RefreshConnectionAsync("tautulli", "admin", default);
        Assert.AreEqual(0, (await fixture.DuplicateQueries.ReadAsync(new())).Items.Length);
        Assert.AreEqual("real", (await fixture.Queries.AccountChoicesAsync(new())).Items.Single().Id);
        Assert.AreEqual("real-profile", (await fixture.Queries.PersonChoicesAsync(new())).Items.Single().Id);
    }

    [TestMethod]
    public async Task RejectedClassificationCommitCannotPartiallyClearAnAccountOrRetireItsProfile()
    {
        await using var fixture = new TestFixture();
        await PrepareAsync(fixture);
        var person = new Person { Id = "retained", Name = "Reviewed", ReportEnabled = true, LibraryAccessConfirmed = true };
        var account = new ExternalUser { Id = Identity.For("tautulli", "0"), ConnectionId = "tautulli", ExternalId = "0", PersonId = person.Id, Name = "Local" };
        await fixture.Store.WriteAsync(person);
        await fixture.Store.WriteAsync(account);
        await using var database = new SqliteConnection($"Data Source={fixture.DatabasePath}");
        await database.OpenAsync();
        await using var probe = database.CreateCommand();
        probe.CommandText = """
            CREATE TRIGGER reject_classification BEFORE UPDATE ON documents
            WHEN old.type='Person' AND json_extract(new.json,'$.isSystemIdentity')=1
            BEGIN SELECT RAISE(ABORT,'synthetic classification rollback'); END;
            """;
        await probe.ExecuteNonQueryAsync();
        fixture.Tautulli.Snapshot = Snapshot(fixture, true);
        await Assert.ThrowsExceptionAsync<SqliteException>(() => fixture.Sync.RefreshConnectionAsync("tautulli", "admin", default));
        Assert.AreEqual(ModelJson.Change(person).Json, ModelJson.Change((await fixture.Store.ReadAsync<Person>(person.Id))!).Json);
        Assert.AreEqual(ModelJson.Change(account).Json, ModelJson.Change((await fixture.Store.ReadAsync<ExternalUser>(account.Id))!).Json);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<PlayEvent>()).Length);
        Assert.AreEqual(1, (await fixture.Queries.PeopleAsync(new())).Items.Length);
    }

    private static async Task PrepareAsync(TestFixture fixture)
    {
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync([
            fixture.Connection("plex") with { ServerIdentity = "pms" },
            fixture.Connection("tautulli", ProviderKind.Tautulli) with { MediaServerConnectionId = "plex" }
        ]);
        await fixture.SeedAsync(fixture.Movie("plex"));
    }

    private static ConnectorSnapshot Snapshot(TestFixture fixture, bool directory) => new()
    {
        Probe = new("pms", "1", [], []),
        Users = directory ? [new ExternalUser { Id = Identity.For("tautulli", "0"), ConnectionId = "tautulli", ExternalId = "0", Name = "Renamed viewer" }] : [],
        Events = [new PlayEvent
        {
            Id = "anonymous-play", ConnectionId = "tautulli", MediaServerConnectionId = "plex", ExternalItemId = "1", ExternalUserId = "0",
            ExternalEventId = "anonymous-play", StartedAt = fixture.Now.AddMinutes(-5), EndedAt = fixture.Now,
            ActiveSeconds = 300, Evidence = EvidenceKind.DetailedSession, Title = "A film",
            ContentIdentity = new() { Kind = MediaKind.Movie, Title = "A film", Year = 2020 }
        }],
        DetailedHistoryFrom = DateTimeOffset.MinValue
    };
}
