using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class PublicNoticeAliasTests
{
    [TestMethod]
    public async Task FrozenSafeMovieAliasIsPubliclyReadableButRecycledIdentityFailsClosed()
    {
        await using var fixture = new TestFixture(applicationUrl: "https://local.test", emailItemLimit: 1);
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.Store.WriteAsync(new AppSettings { Smtp = new SmtpSettings { Host = "smtp.example.test" } });
        var selected = fixture.Movie("plex", "selected", "101") with { Title = "Selected movie" };
        var sibling = fixture.Movie("plex", "sibling", "202") with { Title = "Sibling", Files = [new("/movies/sibling.mkv", 1000)] };
        var valid = fixture.Movie("plex", "valid", "303") with { Title = "Current movie", Files = [new("/movies/current.mkv", 1000)] };
        await fixture.SeedAsync(selected, sibling, valid);
        var person = new Person { Id = "recipient", Name = "Recipient", Email = "recipient@example.test", ReportEnabled = true, LibraryAccessConfirmed = true, AllowedLibraryIds = ["plex:movies"] };
        await fixture.Store.WriteAsync(person);
        var catalog = await fixture.Catalog.ReadCatalogAsync();
        var oldKey = catalog.Titles.Single(title => title.Sources.Any(source => source.Id == selected.Id)).Key;
        var siblingKey = catalog.Titles.Single(title => title.Sources.Any(source => source.Id == sibling.Id)).Key;
        var currentKey = catalog.Titles.Single(title => title.Sources.Any(source => source.Id == valid.Id)).Key;
        var siblingIdentity = catalog.Identities.Single(identity => identity.Id == siblingKey);
        siblingIdentity.CreatedAt = fixture.Now.AddYears(-1);
        await fixture.Store.WriteAsync(siblingIdentity);
        var batch = await fixture.Cleanup.CreateAsync("Aliased notice", new CleanupPolicy { IncludeNeverPlayed = true }, [oldKey, currentKey], "admin", default);
        batch = await fixture.Workflow.StartNoticesAsync(batch.Id, "admin", default);
        await fixture.Store.WriteAsync(sibling with { ProviderIds = new() { ["tmdb"] = "101" } });
        await fixture.Catalog.ReconcileAsync();
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var token = PublicNoticeTestPlan.Token(fixture, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single());
        var page = await fixture.PublicNotices.PageAsync(token, null, null, 10, default);
        Assert.AreEqual(2, page.Total);
        Assert.AreEqual(2, page.Items.Length);
        Assert.IsTrue(page.Items.Any(item => item.Title == "Selected movie"));
        Assert.IsTrue(page.Items.Any(item => item.Title == "Current movie"));
        await fixture.Store.WriteAsync(selected with { ContentGuid = "recycled-after-mail", Title = "Private replacement" });
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.PublicNotices.PageAsync(token, null, null, 10, default));
        Assert.AreEqual(404, error.StatusCode);
        Assert.IsFalse(error.Message.Contains("Private replacement", StringComparison.Ordinal));
        Assert.AreEqual(0, fixture.Sender.Calls);
    }
}
