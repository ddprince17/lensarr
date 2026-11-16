using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class PersonEmailMatchingTests
{
    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AssociatedPlexAndTautulliReuseOneProfileInEitherImportOrderWithoutAddingOverlappingPlays(bool tautulliFirst)
    {
        await using var fixture = new TestFixture();
        await SetupAsync(fixture);
        fixture.Plex.Snapshot.Items.Add(fixture.Movie("plex"));
        var play = new PlayEvent
        {
            Id = "plex-play",
            ConnectionId = "plex",
            MediaServerConnectionId = "plex",
            ExternalUserId = "100",
            ExternalItemId = "1",
            ContentIdentity = new() { Kind = MediaKind.Movie, Title = "A film", Year = 2020 },
            StartedAt = fixture.Now.AddMinutes(-5),
            Evidence = EvidenceKind.NativeHistory
        };
        fixture.Plex.Snapshot.Events.Add(play);
        fixture.Tautulli.Snapshot.Events.Add(play with
        {
            Id = "tautulli-play",
            ConnectionId = "tautulli",
            ExternalUserId = "42",
            ActiveSeconds = 180,
            Evidence = EvidenceKind.DetailedSession
        });
        fixture.Tautulli.Snapshot = fixture.Tautulli.Snapshot with { DetailedHistoryFrom = fixture.Now.AddDays(-1) };
        await fixture.Sync.RefreshConnectionAsync("jellyfin", "admin", default);
        var first = tautulliFirst ? "tautulli" : "plex";
        var second = tautulliFirst ? "plex" : "tautulli";
        await fixture.Sync.RefreshConnectionAsync(first, "admin", default);
        var originalId = (await fixture.Store.ReadAllAsync<ExternalUser>()).Single(user => user.ConnectionId == first).PersonId;

        await fixture.Sync.RefreshConnectionAsync(second, "admin", default);

        var users = await fixture.Store.ReadAllAsync<ExternalUser>();
        Assert.AreEqual(originalId, users.Single(user => user.ConnectionId == second).PersonId);
        Assert.AreEqual(originalId, users.Single(user => user.ConnectionId == "jellyfin").PersonId);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<Person>()).Count(person => person.MergedIntoId is null));
        var import = (await fixture.Store.ReadAllAsync<SyncRun>()).Single(run => run.ConnectionId == second);
        Assert.AreEqual(0, import.Counts.NewPeople);
        var stats = fixture.Analytics.People(await fixture.Catalog.ReadAsync(), new(), fixture.Now).Single(person => person.Person.Id == originalId);
        Assert.AreEqual(1, stats.RecordedPlays, "Associated provider history enriches the same viewing rather than adding a second play.");
        var indexed = await fixture.Queries.PeopleAsync(new() { PageSize = 100 }, null);
        var indexedPerson = indexed.Items.Single(person => person.Person.Id == originalId);
        Assert.AreEqual(1, indexedPerson.RecordedPlays, "The indexed People page uses the same canonical identity and playback selection.");
        Assert.AreEqual(3, indexedPerson.Accounts.Length);
        Assert.AreEqual(0, (await fixture.DuplicateQueries.ReadAsync(new())).Items.Length);
    }

    [TestMethod]
    public async Task EmailsArrivingLaterRepairExistingDuplicatesAndPreserveReviewedProfileSettingsAndIdentityLinks()
    {
        await using var fixture = new TestFixture();
        await SetupAsync(fixture);
        fixture.Plex.Snapshot.Users[0].Email = null;
        fixture.Tautulli.Snapshot.Users[0].Email = null;
        await fixture.Sync.RefreshConnectionAsync("plex", "admin", default);
        await fixture.Sync.RefreshConnectionAsync("tautulli", "admin", default);
        var users = await fixture.Store.ReadAllAsync<ExternalUser>();
        var plexId = users.Single(user => user.ConnectionId == "plex").PersonId;
        var tautulliId = users.Single(user => user.ConnectionId == "tautulli").PersonId;
        Assert.AreNotEqual(plexId, tautulliId);
        await fixture.Store.WriteAsync((await fixture.Store.ReadAsync<Person>(plexId))! with
        {
            // The legacy profile API clears the explicit source before interpreting these saved legacy fields.
            LibraryAccess = null,
            Name = "Reviewed Alex",
            NameOverridden = true,
            Email = "notices@example.test",
            EmailOverridden = true,
            ReportEnabled = true,
            LibraryAccessConfirmed = true,
            AllowedLibraryIds = ["plex:movies"]
        });
        await fixture.Authentication.CreateUserAsync("viewer", personId: tautulliId);
        fixture.Tautulli.Snapshot.Users[0].Email = "alex@example.test";
        await fixture.Sync.RefreshConnectionAsync("tautulli", "admin", default);
        fixture.Plex.Snapshot.Users[0].Email = " ALEX@EXAMPLE.TEST ";

        await fixture.Sync.RefreshConnectionAsync("plex", "admin", default);
        await fixture.Sync.RefreshConnectionAsync("tautulli", "admin", default);

        var target = (await fixture.Store.ReadAsync<Person>(plexId))!;
        Assert.AreEqual("Reviewed Alex", target.Name);
        Assert.AreEqual("notices@example.test", target.Email);
        CollectionAssert.AreEqual(new[] { "plex:movies" }, target.AllowedLibraryIds);
        Assert.IsTrue(target.ReportEnabled);
        Assert.AreEqual(plexId, (await fixture.Store.ReadAsync<Person>(tautulliId))!.MergedIntoId);
        Assert.IsTrue((await fixture.Store.ReadAllAsync<ExternalUser>()).All(user => user.PersonId == plexId));
        fixture.Authentication.Context.User = await fixture.Authentication.SignIn.CreateUserPrincipalAsync((await fixture.Authentication.Users.FindByIdAsync("viewer"))!);
        Assert.AreEqual(plexId, await fixture.CurrentPerson.PersonIdAsync(fixture.Authentication.Context, default));
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "person.auto-merged"));
    }

    [DataTestMethod]
    [DataRow("missing", 2)]
    [DataRow("invalid", 2)]
    [DataRow("managed", 2)]
    [DataRow("unrelated", 1)]
    [DataRow("ambiguous", 3)]
    public async Task IncompleteManagedUnrelatedOrAmbiguousEmailsAreNotAutomaticallyMerged(string scenario, int expectedProfiles)
    {
        await using var fixture = new TestFixture();
        await SetupAsync(fixture);
        if (scenario is "missing" or "invalid")
        {
            fixture.Plex.Snapshot.Users[0].Email = scenario == "missing" ? null : "not-an-email";
            fixture.Tautulli.Snapshot.Users[0].Email = fixture.Plex.Snapshot.Users[0].Email;
        }
        if (scenario == "managed")
        {
            fixture.Plex.Snapshot.Users[0].IsManaged = true;
        }
        if (scenario == "unrelated")
        {
            await fixture.Store.WriteAsync(fixture.Connection("other-plex"));
            await fixture.Store.WriteAsync(fixture.Connection("tautulli", ProviderKind.Tautulli) with { MediaServerConnectionId = "other-plex" });
        }
        if (scenario == "ambiguous")
        {
            fixture.Tautulli.Snapshot.Users.Add(fixture.Tautulli.Snapshot.Users[0] with { Id = "another", ExternalId = "another" });
        }
        await fixture.Sync.RefreshConnectionAsync("plex", "admin", default);
        await fixture.Sync.RefreshConnectionAsync("tautulli", "admin", default);
        Assert.AreEqual(expectedProfiles, (await fixture.Store.ReadAllAsync<Person>()).Count(person => person.MergedIntoId is null));
    }

    [TestMethod]
    public async Task ExplicitlyUnlinkedAccountsStaySeparateAfterFurtherImportsAndAreNotSuggestedAgain()
    {
        await using var fixture = new TestFixture();
        await SetupAsync(fixture);
        await fixture.Sync.RefreshConnectionAsync("plex", "admin", default);
        await fixture.Sync.RefreshConnectionAsync("tautulli", "admin", default);
        var tautulli = (await fixture.Store.ReadAllAsync<ExternalUser>()).Single(user => user.ConnectionId == "tautulli");
        var separate = await new PersonAccountService(fixture.Store, fixture.Gate).UnlinkAsync(tautulli.Id, tautulli.PersonId, "admin", default);

        await fixture.Sync.RefreshConnectionAsync("plex", "admin", default);
        await fixture.Sync.RefreshConnectionAsync("tautulli", "admin", default);

        Assert.AreEqual(separate.Id, (await fixture.Store.ReadAsync<ExternalUser>(tautulli.Id))!.PersonId);
        Assert.IsTrue((await fixture.Store.ReadAsync<ExternalUser>(tautulli.Id))!.PersonLinkOverridden);
        Assert.AreEqual(2, (await fixture.Store.ReadAllAsync<Person>()).Count(person => person.MergedIntoId is null));
        Assert.AreEqual(0, (await fixture.DuplicateQueries.ReadAsync(new())).Items.Length);
    }

    [TestMethod]
    public async Task KeepSeparateReviewPreventsLaterAutomaticEmailReconciliation()
    {
        await using var fixture = new TestFixture();
        await SetupAsync(fixture);
        fixture.Plex.Snapshot.Users[0].Email = null;
        fixture.Tautulli.Snapshot.Users[0].Email = null;
        await fixture.Sync.RefreshConnectionAsync("plex", "admin", default);
        await fixture.Sync.RefreshConnectionAsync("tautulli", "admin", default);
        var users = await fixture.Store.ReadAllAsync<ExternalUser>();
        foreach (var user in users)
        {
            await fixture.Store.WriteAsync(user with { Email = "alex@example.test" });
        }
        await fixture.Duplicates.KeepSeparateAsync(users[0].PersonId, users[1].PersonId, "alex@example.test", "admin", default);
        fixture.Plex.Snapshot.Users[0].Email = "alex@example.test";
        fixture.Tautulli.Snapshot.Users[0].Email = "alex@example.test";

        await fixture.Sync.RefreshConnectionAsync("plex", "admin", default);
        await fixture.Sync.RefreshConnectionAsync("tautulli", "admin", default);

        Assert.AreEqual(2, (await fixture.Store.ReadAllAsync<Person>()).Count(person => person.MergedIntoId is null));
        Assert.AreEqual(0, (await fixture.DuplicateQueries.ReadAsync(new())).Items.Length);
        Assert.IsTrue((await fixture.Store.ReadAllAsync<ExternalUser>()).All(user => !user.PersonLinkOverridden));
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task UsernameMatchesOnlySuggestAndDismissedPairsStaySeparateWhenEmailsArrive(bool dismiss)
    {
        await using var fixture = new TestFixture();
        await SetupAsync(fixture);
        fixture.Plex.Snapshot.Users[0].Name = "ddprince";
        fixture.Plex.Snapshot.Users[0].Email = null;
        fixture.Tautulli.Snapshot.Users[0].Name = "ddprince";
        fixture.Tautulli.Snapshot.Users[0].Email = null;
        await fixture.Sync.RefreshConnectionAsync("plex", "admin", default);
        await fixture.Sync.RefreshConnectionAsync("tautulli", "admin", default);
        await fixture.Sync.RefreshConnectionAsync("plex", "admin", default);
        var suggestion = (await fixture.DuplicateQueries.ReadAsync(new())).Items.Single();
        Assert.IsTrue(suggestion.Username!.Exact);
        Assert.AreEqual(2, (await fixture.Store.ReadAllAsync<Person>()).Count(person => person.MergedIntoId is null));
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "person.auto-merged"));

        if (dismiss)
        {
            await fixture.Duplicates.KeepSeparateAsync(suggestion.First.Id, suggestion.Second.Id, null, "admin", default, suggestion.Username);
            fixture.Plex.Snapshot.Users[0].Email = "alex@example.test";
            fixture.Tautulli.Snapshot.Users[0].Email = "alex@example.test";
        }
        await fixture.Sync.RefreshConnectionAsync("plex", "admin", default);
        await fixture.Sync.RefreshConnectionAsync("tautulli", "admin", default);

        Assert.AreEqual(2, (await fixture.Store.ReadAllAsync<Person>()).Count(person => person.MergedIntoId is null));
        Assert.AreEqual(dismiss ? 0 : 1, (await fixture.DuplicateQueries.ReadAsync(new())).Items.Length);
    }

    private static async Task SetupAsync(TestFixture fixture)
    {
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync([fixture.Connection("plex"), fixture.Connection("jellyfin", ProviderKind.Jellyfin),
            fixture.Connection("tautulli", ProviderKind.Tautulli) with { MediaServerConnectionId = "plex" }]);
        fixture.Plex.Snapshot = new() { Users = [new ExternalUser { Id = Identity.For("plex", "100"), ConnectionId = "plex", ExternalId = "100", Name = "Alex", Email = "alex@example.test" }] };
        fixture.Tautulli.Snapshot = new() { Users = [new ExternalUser { Id = Identity.For("tautulli", "42"), ConnectionId = "tautulli", ExternalId = "42", Name = "Alex Tautulli", Email = " ALEX@EXAMPLE.TEST " }] };
        fixture.Jellyfin.Snapshot = new() { Users = [new ExternalUser { Id = Identity.For("jellyfin", "alex"), ConnectionId = "jellyfin", ExternalId = "alex", Name = "Alex Jellyfin", Email = "alex@example.test" }] };
    }
}
