using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class PersonDuplicateVisibilityTests
{
    [DataTestMethod]
    [DataRow("Plex account", false, false)]
    [DataRow("Plex account", false, true)]
    [DataRow("Plex account", true, false)]
    [DataRow("Plex account", true, true)]
    [DataRow("Account", false, false)]
    [DataRow("Account", false, true)]
    [DataRow("Account", true, false)]
    [DataRow("Account", true, true)]
    public async Task GeneratedProfileLabelsNeverBecomeUsernameSuggestionsAndHistoryRemainsVisible(string prefix, bool resolved, bool hasHistory)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        var users = new[] { "100000113", "100000148" }.Select(id => new ExternalUser
        {
            Id = "account-" + id,
            ConnectionId = "plex",
            ExternalId = id,
            PersonId = "person-" + id,
            Name = prefix + " " + id,
            IdentityResolved = resolved
        }).ToArray();
        await fixture.Store.WriteManyAsync(users.Select(user => new Person { Id = user.PersonId, Name = user.Name }));
        await fixture.Store.WriteManyAsync(users);
        if (hasHistory)
        {
            await fixture.Store.WriteManyAsync(users.Select(user => new PlayEvent
            {
                Id = "history-" + user.ExternalId,
                ConnectionId = "plex",
                MediaServerConnectionId = "plex",
                ExternalUserId = user.ExternalId,
                ExternalItemId = "old-movie",
                StartedAt = fixture.Now.AddYears(-3),
                Evidence = EvidenceKind.NativeHistory
            }));
        }

        var people = await fixture.Queries.PeopleAsync(new() { Days = 30 });
        Assert.AreEqual(hasHistory ? 2 : 0, people.Items.Length);
        Assert.AreEqual(0, (await fixture.DuplicateQueries.ReadAsync(new())).Items.Length);
        await fixture.Store.InitializeAsync();
        Assert.AreEqual(0, (await fixture.DuplicateQueries.ReadAsync(new())).Items.Length);
        Assert.AreEqual(2, (await fixture.Store.ReadAllAsync<Person>()).Length);
        Assert.AreEqual(2, (await fixture.Store.ReadAllAsync<ExternalUser>()).Length);
        Assert.AreEqual(hasHistory ? 2 : 0, (await fixture.Store.ReadAllAsync<PlayEvent>()).Length);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task HiddenPeopleAreExcludedBeforeChoosingTheBestVisibleUsernameOrEmailMatch(bool sharedEmail)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        var email = sharedEmail ? "same@example.test" : null;
        await fixture.Store.WriteManyAsync([new Person { Id = "a-hidden", Name = "sameviewer" },
            new Person { Id = "b-visible", Name = "sameviewer", Email = email },
            new Person { Id = "c-visible", Name = "sameviewer", Email = email }]);
        await fixture.Store.WriteManyAsync(new[] { "a-hidden", "b-visible", "c-visible" }.Select(id => new ExternalUser
        {
            Id = "account-" + id,
            ConnectionId = "plex",
            ExternalId = id,
            PersonId = id,
            Name = "sameviewer",
            Email = email,
            IdentityResolved = id != "a-hidden"
        }));

        var people = await fixture.Queries.PeopleAsync(new());
        Assert.AreEqual(2, people.Items.Length);
        var suggestion = (await fixture.DuplicateQueries.ReadAsync(new())).Items.Single();
        Assert.AreEqual("c-visible", suggestion.First.Id);
        Assert.AreEqual("b-visible", suggestion.Second.Id);
        Assert.AreEqual(email, suggestion.Email);
    }

    [TestMethod]
    public async Task ResolvedAccountNamesStillSuggestWhenAProfileRetainsItsGeneratedLabel()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.Store.WriteManyAsync([new Person { Id = "a", Name = "Plex account 100000113" },
            new Person { Id = "b", Name = "DD_Prince" }]);
        await fixture.Store.WriteManyAsync([new ExternalUser { Id = "first", ConnectionId = "plex", ExternalId = "100000113", PersonId = "a", Name = "ddprince" },
            new ExternalUser { Id = "second", ConnectionId = "plex", ExternalId = "100000148", PersonId = "b", Name = "DD_Prince" }]);

        var suggestion = (await fixture.DuplicateQueries.ReadAsync(new())).Items.Single();
        Assert.AreEqual(new PersonUsernameMatch("DD_Prince", "ddprince", true), suggestion.Username);
        Assert.AreEqual(2, (await fixture.Queries.PeopleAsync(new())).Items.Length);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task GeneratedLinkedAccountLabelsCannotMatchReviewedProfilesOrBeUsedByStaleReviews(bool dismiss)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.Store.WriteManyAsync([new Person { Id = "a", Name = "Reviewed first profile", NameOverridden = true },
            new Person { Id = "b", Name = "Different display name", NameOverridden = true }]);
        var firstName = "Plex account 100000113";
        var secondName = "Plex account 100000148";
        await fixture.Store.WriteManyAsync([new ExternalUser { Id = "first", ConnectionId = "plex", ExternalId = "100000113", PersonId = "a", Name = firstName },
            new ExternalUser { Id = "second", ConnectionId = "plex", ExternalId = "100000148", PersonId = "b", Name = secondName }]);

        Assert.AreEqual(2, (await fixture.Queries.PeopleAsync(new())).Items.Length);
        Assert.AreEqual(0, (await fixture.DuplicateQueries.ReadAsync(new())).Items.Length);
        var stale = new PersonUsernameMatch(firstName, secondName, false);
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => dismiss
            ? fixture.Duplicates.KeepSeparateAsync("a", "b", null, "admin", default, stale)
            : fixture.Duplicates.MergeAsync("a", "b", null, "admin", default, stale));
        Assert.AreEqual(409, error.StatusCode);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<PersonDuplicateDecision>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<AuditEntry>()).Length);
        Assert.IsTrue((await fixture.Store.ReadAllAsync<Person>()).All(person => person.MergedIntoId is null));
    }
}
