using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class PersonImportTests
{
    [TestMethod]
    public async Task VerifiedPlexOwnerAliasKeepsObservedAndNativePlaysOnOnePerson()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.SeedAsync(fixture.Movie("plex"));
        var owner = new ExternalUser { Id = Identity.For("plex", "1"), ConnectionId = "plex", ExternalId = "1", PersonId = "owner", Name = "Owner", ProviderAccountId = "100" };
        var oldStub = new ExternalUser { Id = Identity.For("plex", "100"), ConnectionId = "plex", ExternalId = "100", PersonId = "old-stub", Name = "Account 100" };
        await fixture.Store.WriteManyAsync([owner, oldStub]);
        await fixture.Store.WriteManyAsync([new Person { Id = "owner", Name = "Owner" }, new Person { Id = "old-stub", Name = "Account 100" }]);
        var native = new PlayEvent
        {
            Id = "native",
            ConnectionId = "plex",
            MediaServerConnectionId = "plex",
            ExternalUserId = "1",
            ExternalItemId = "1",
            StartedAt = fixture.Now.AddMinutes(-1),
            ExternalEventId = "native",
            Evidence = EvidenceKind.NativeHistory
        };
        await fixture.Store.WriteManyAsync([
            native, native with { Id = "observed", ExternalEventId = "observed", ExternalUserId = "100",
            Evidence = EvidenceKind.ObservedSession, ActiveSeconds = 180, StartedAt = fixture.Now.AddMinutes(-3), EndedAt = fixture.Now }
        ]);
        var snapshot = await fixture.Catalog.ReadAsync();
        var people = fixture.Analytics.People(snapshot, new(), fixture.Now);
        Assert.AreEqual(1, people.Length);
        Assert.AreEqual("Owner", people.Single().Person.Name);
        Assert.AreEqual(1, people.Single().RecordedPlays);
        Assert.AreEqual(0, people.Single().NativeHistoryPlays, "The native record overlapping the verified owner's observation is replaced.");
        Assert.AreEqual(1, fixture.Analytics.Titles(snapshot, new(), fixture.Now).Single().RecordedPlays);
        fixture.Plex.Observations = [new PlaybackObservation("live", "1", "100", 10, false, 10)];
        await fixture.Sync.SampleAsync(default);
        Assert.AreEqual("1", (await fixture.Store.ReadAllAsync<SessionSample>()).Single().ExternalUserId);
        Assert.AreEqual(2, (await fixture.Store.ReadAllAsync<ExternalUser>()).Length, "No additional cloud-owner profile should be created.");
    }

    [TestMethod]
    public async Task DirectoryRefreshRepairsExistingBlankProfilesAndPreservesAdministratorEditsAndClearedEmails()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        var original = new ExternalUser { Id = Identity.For("plex", "1"), ConnectionId = "plex", ExternalId = "1", PersonId = "blank", Name = "" };
        var edited = original with
        {
            Id = Identity.For("plex", "42"),
            ExternalId = "42",
            PersonId = "edited",
            Name = "Old source name",
            Email = "old@example.test"
        };
        var cleared = original with
        {
            Id = Identity.For("plex", "43"),
            ExternalId = "43",
            PersonId = "cleared",
            Name = "Kids"
        };
        var automatic = original with
        {
            Id = Identity.For("plex", "44"),
            ExternalId = "44",
            PersonId = "automatic",
            Name = "Old display name"
        };
        await fixture.Store.WriteManyAsync([original, edited, cleared, automatic]);
        await fixture.Store.WriteManyAsync([
            new Person { Id = "blank", Name = "" },
            new Person { Id = "edited", Name = "Reviewed display name", Email = "reviewed@example.test", NameOverridden = true, EmailOverridden = true },
            new Person { Id = "cleared", Name = "Kids", EmailOverridden = true },
            new Person { Id = "automatic", Name = "Old display name" }
        ]);
        fixture.Plex.Snapshot = new ConnectorSnapshot
        {
            Users = [original with { Name = "Owner", Email = "owner@example.test" },
                edited with { Name = "New source name", Email = "new@example.test" },
                cleared with { Email = "should-stay-cleared@example.test" },
                automatic with { Name = "Current display name", Email = "current@example.test" }]
        };
        await fixture.Sync.RefreshAsync();
        await fixture.Sync.RefreshAsync();
        Assert.AreEqual(4, (await fixture.Store.ReadAllAsync<Person>()).Length);
        var repaired = (await fixture.Store.ReadAsync<Person>("blank"))!;
        Assert.AreEqual("Owner", repaired.Name);
        Assert.AreEqual("owner@example.test", repaired.Email);
        var reviewed = (await fixture.Store.ReadAsync<Person>("edited"))!;
        Assert.AreEqual("Reviewed display name", reviewed.Name);
        Assert.AreEqual("reviewed@example.test", reviewed.Email);
        Assert.IsNull((await fixture.Store.ReadAsync<Person>("cleared"))!.Email);
        Assert.AreEqual("Current display name", (await fixture.Store.ReadAsync<Person>("automatic"))!.Name);
        Assert.AreEqual("current@example.test", (await fixture.Store.ReadAsync<Person>("automatic"))!.Email);
        Assert.AreEqual("blank", (await fixture.Store.ReadAsync<ExternalUser>(original.Id))!.PersonId);
    }

    [TestMethod]
    public async Task UnidentifiedPeopleWithOldHistoryRemainVisibleOutsideTheReportWindowAndReviewedProfilesAreRetained()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        var user = new ExternalUser { Id = Identity.For("plex", "88"), ConnectionId = "plex", ExternalId = "88", Name = "Plex account 88", PersonId = "historical", IdentityResolved = false };
        await fixture.Store.WriteManyAsync([
            user, user with { Id = Identity.For("plex", "99"), ExternalId = "99", PersonId = "empty", Name = "Plex account 99" },
            user with { Id = Identity.For("plex", "55"), ExternalId = "55", PersonId = "reviewed", Name = "" }
        ]);
        await fixture.Store.WriteManyAsync([
            new Person { Id = "historical", Name = "" }, new Person { Id = "empty", Name = "" },
            new Person { Id = "reviewed", Name = "Reviewed inactive profile", NameOverridden = true }
        ]);
        await fixture.Store.WriteAsync(new PlayEvent
        {
            Id = "history",
            ConnectionId = "plex",
            MediaServerConnectionId = "plex",
            ExternalUserId = "88",
            ExternalItemId = "7",
            ExternalEventId = "history",
            StartedAt = fixture.Now.AddYears(-3),
            Evidence = EvidenceKind.NativeHistory
        });
        var people = fixture.Analytics.People(await fixture.Catalog.ReadAsync(), new(), fixture.Now, 30);
        Assert.AreEqual(2, people.Length);
        Assert.AreEqual("Plex account 88", people.Single(person => person.Person.Id == "historical").Person.Name);
        Assert.AreEqual(0, people.Single(person => person.Person.Id == "historical").RecordedPlays);
        Assert.IsTrue(people.Any(person => person.Person.Name == "Reviewed inactive profile"));
        Assert.AreEqual(3, (await fixture.Store.ReadAllAsync<Person>()).Length, "Hiding an empty stub must not delete retained identities.");
    }

    [TestMethod]
    public async Task FailedFullHistoryRescanPreservesTheIncrementalCursorAndEarlierEvidence()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var connection = fixture.Connection("plex");
        await fixture.Store.WriteAsync(connection);
        await fixture.Store.WriteAsync(new PlayEvent { Id = "old-history", ConnectionId = "plex", StartedAt = fixture.Now.AddYears(-4) });
        fixture.Plex.ReadFailure = new HttpRequestException("unavailable-private-uri");
        await fixture.Sync.RefreshConnectionAsync("plex", "admin", default, fullHistory: true);
        Assert.AreEqual(connection.LastSuccessfulSync, (await fixture.Store.ReadAsync<Connection>("plex"))!.LastSuccessfulSync);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<PlayEvent>()).Length);
        var run = (await fixture.Store.ReadAllAsync<SyncRun>()).Single();
        Assert.AreEqual("full-history", run.Trigger);
        Assert.AreEqual("all-retained", run.HistoryScope);
        Assert.AreEqual(SyncRunStatus.Failed, run.Status);
        Assert.IsNull(run.HistorySince);
    }
}
