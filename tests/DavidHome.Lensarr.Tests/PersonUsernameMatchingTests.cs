using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class PersonUsernameMatchingTests
{
    [DataTestMethod]
    [DataRow("ddprince", "DD_Prince", true)]
    [DataRow("ddprince", "dd.prince", true)]
    [DataRow("ddprince", "dd-prince ", true)]
    [DataRow("ddprince", "ddprinc", true)]
    [DataRow("ddprince", "ddprinces", true)]
    [DataRow("ddprince", "ddpricne", true)]
    [DataRow("cinemalover", "cienmalovr", true)]
    [DataRow("alex", "alex", true)]
    [DataRow("alex", "alexx", false)]
    [DataRow("alex", "alec", false)]
    [DataRow("ddprince", "someoneelse", false)]
    [DataRow("ddprince", "ddprince123", false)]
    [DataRow("ddprince", "ddprince@example.test", false)]
    [DataRow("", "", false)]
    [DataRow("._- ", "._-", false)]
    public void OnlyExactOrConservativelySimilarUsernamesAreSuggested(string first, string second, bool matches)
    {
        Assert.AreEqual(matches, PersonUsername.Matches(PersonUsername.Normalize(first), PersonUsername.Normalize(second)));
    }

    [DataTestMethod]
    [DataRow(false, "ddprince", true)]
    [DataRow(false, "DD_Prince", true)]
    [DataRow(false, "ddprinc", false)]
    [DataRow(true, "ddprince", true)]
    [DataRow(true, "ddpricne", false)]
    public async Task SuggestionsExplainProfileOrLinkedAccountNamesWithoutChangingProfiles(bool useAccounts, string secondName, bool exact)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync([new Person { Id = "a", Name = useAccounts ? "Reviewed first profile" : "ddprince", Email = "first@example.test" },
            new Person { Id = "b", Name = useAccounts ? "Different display name" : secondName }]);
        if (useAccounts)
        {
            await fixture.Store.WriteAsync(fixture.Connection("plex"));
            await fixture.Store.WriteManyAsync([new ExternalUser { Id = "first-account", ConnectionId = "plex", ExternalId = "first", PersonId = "a", Name = "ddprince" },
                new ExternalUser { Id = "second-account", ConnectionId = "plex", ExternalId = "second", PersonId = "b", Name = secondName }]);
        }

        var suggestion = (await fixture.DuplicateQueries.ReadAsync(new() { Search = "ddprinc" })).Items.Single();

        Assert.IsNull(suggestion.Email);
        Assert.AreEqual(new PersonUsernameMatch(secondName, "ddprince", exact), suggestion.Username);
        Assert.AreEqual("b", suggestion.First.Id);
        Assert.AreEqual("a", suggestion.Second.Id);
        Assert.IsTrue((await fixture.Store.ReadAllAsync<Person>()).All(person => person.MergedIntoId is null));
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<AuditEntry>()).Length);
        await fixture.Store.InitializeAsync();
        Assert.AreEqual(suggestion.Username, (await fixture.DuplicateQueries.ReadAsync(new())).Items.Single().Username);
    }

    [TestMethod]
    public async Task RepeatedNamesAndEmailsProduceOneSuggestionAndDismissalPersistsForThePair()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync([new Person { Id = "a", Name = "ddprince" }, new Person { Id = "b", Name = "DD_Prince" }]);
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.Store.WriteManyAsync([new ExternalUser { Id = "one", ConnectionId = "plex", ExternalId = "one", PersonId = "a", Name = "ddprince" },
            new ExternalUser { Id = "two", ConnectionId = "plex", ExternalId = "two", PersonId = "a", Name = "ddprince" }]);
        var suggestion = (await fixture.DuplicateQueries.ReadAsync(new())).Items.Single();

        await fixture.Duplicates.KeepSeparateAsync("b", "a", null, "admin", default, suggestion.Username);
        await fixture.Store.WriteManyAsync([new Person { Id = "a", Name = "ddprince", Email = "same@example.test" },
            new Person { Id = "b", Name = "ddprince", Email = "same@example.test" }]);
        await fixture.Store.InitializeAsync();

        Assert.AreEqual(0, (await fixture.DuplicateQueries.ReadAsync(new())).Items.Length);
        var decision = (await fixture.Store.ReadAllAsync<PersonDuplicateDecision>()).Single();
        Assert.AreEqual("a", decision.FirstPersonId);
        Assert.AreEqual("b", decision.SecondPersonId);
        Assert.AreEqual("admin", decision.Actor);
        Assert.IsTrue((await fixture.Store.ReadAllAsync<Person>()).All(person => person.MergedIntoId is null));
        Assert.AreEqual("person.kept-separate", (await fixture.Store.ReadAllAsync<AuditEntry>()).Single().Action);
    }

    [TestMethod]
    public async Task UsernameSuggestionsRemainPagedAndCanFindAnotherPairAfterDismissal()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync(Enumerable.Range(0, 5).Select(index => new Person { Id = "person-" + index, Name = "ddprince" }));
        var first = await fixture.DuplicateQueries.ReadAsync(new() { PageSize = 2 });
        var second = await fixture.DuplicateQueries.ReadAsync(new() { PageSize = 2, Cursor = first.NextCursor });
        Assert.IsTrue(first.HasMore);
        Assert.IsFalse(second.HasMore);
        Assert.AreEqual(4, first.Items.Concat(second.Items).Select(match => match.First.Id).Distinct().Count());
        var suggestion = second.Items.Last();
        await fixture.Duplicates.KeepSeparateAsync(suggestion.First.Id, suggestion.Second.Id, null, "admin", default, suggestion.Username);
        var remaining = (await fixture.DuplicateQueries.ReadAsync(new())).Items.Single(match => match.First.Id == suggestion.First.Id);
        Assert.AreNotEqual(suggestion.Second.Id, remaining.Second.Id);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task StaleUsernameReviewsCannotMergeOrDismissChangedProfiles(bool dismiss)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync([new Person { Id = "a", Name = "ddprince" }, new Person { Id = "b", Name = "ddprinc" }]);
        var suggestion = (await fixture.DuplicateQueries.ReadAsync(new())).Items.Single();
        await fixture.Store.WriteAsync(new Person { Id = "b", Name = "Another person" });

        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => dismiss
            ? fixture.Duplicates.KeepSeparateAsync("a", "b", null, "admin", default, suggestion.Username)
            : fixture.Duplicates.MergeAsync("a", "b", null, "admin", default, suggestion.Username));

        Assert.AreEqual(409, error.StatusCode);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<PersonDuplicateDecision>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<AuditEntry>()).Length);
        Assert.IsTrue((await fixture.Store.ReadAllAsync<Person>()).All(person => person.MergedIntoId is null));
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ConfirmedUsernameMergeKeepsTheChosenProfileAndMovesAccountsInEitherDirection(bool keepFirst)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync([new Person { Id = "a", Name = "ddprince", ReportEnabled = true }, new Person { Id = "b", Name = "ddprinc" }]);
        await fixture.Store.WriteManyAsync([new ExternalUser { Id = "one", ConnectionId = "plex", ExternalId = "one", PersonId = "a", Name = "ddprince" },
            new ExternalUser { Id = "two", ConnectionId = "jellyfin", ExternalId = "two", PersonId = "b", Name = "ddprinc" }]);
        var suggestion = (await fixture.DuplicateQueries.ReadAsync(new())).Items.Single();
        var target = keepFirst ? suggestion.First : suggestion.Second;
        var source = keepFirst ? suggestion.Second : suggestion.First;

        await fixture.Duplicates.MergeAsync(source.Id, target.Id, null, "admin", default, suggestion.Username);

        Assert.AreEqual(target.Name, (await fixture.Store.ReadAsync<Person>(target.Id))!.Name);
        Assert.AreEqual(target.ReportEnabled, (await fixture.Store.ReadAsync<Person>(target.Id))!.ReportEnabled);
        Assert.AreEqual(target.Id, (await fixture.Store.ReadAsync<Person>(source.Id))!.MergedIntoId);
        Assert.IsTrue((await fixture.Store.ReadAllAsync<ExternalUser>()).All(account => account.PersonId == target.Id &&
            (account.PersonLinkOverridden || account.Id == (target.Id == "a" ? "one" : "two"))));
        Assert.AreEqual(0, (await fixture.DuplicateQueries.ReadAsync(new())).Items.Length);
    }
}
