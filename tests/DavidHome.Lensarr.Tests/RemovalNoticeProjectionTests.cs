using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class RemovalNoticeProjectionTests
{
    [TestMethod]
    public async Task ActivePlanWithTwoMoviesIncludesBothForConfirmedRecipient()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(new AppSettings { RequireNotices = true });
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        var poster = new CachedImage(new string('a', 64), new string('b', 64));
        var first = fixture.Movie("plex", "1", "101") with { Title = "First movie", PosterImage = poster };
        var second = fixture.Movie("plex", "2", "102") with { Title = "Second movie", Files = [new("/movies/second.mkv", 1000)] };
        await fixture.SeedAsync(first, second);
        var person = new Person { Id = "recipient", Name = "Recipient", ReportEnabled = true, LibraryAccessConfirmed = true, AllowedLibraryIds = ["plex:movies"] };
        await fixture.Store.WriteAsync(person);
        var snapshot = await fixture.Catalog.ReadAsync();
        var batch = await fixture.Cleanup.CreateAsync("Two movies", new CleanupPolicy { IncludeNeverPlayed = true }, snapshot.Titles.Select(title => title.Key).ToArray(), "admin", default);
        batch = await fixture.Workflow.StartNoticesAsync(batch.Id, "admin", default);
        Assert.AreEqual(BatchStatus.Notices, batch.Status);
        var direct = ReportService.Build(batch, person, snapshot);
        var page = await fixture.Queries.ReportsAsync(batch.Id, new ListingRequest());
        Assert.AreEqual(2, direct.Other.Length, "Full catalog report");
        Assert.AreEqual(2, page.Items.Single().Other.Length, "Indexed API report");
        var admin = (await fixture.Queries.AdminReportPreviewsAsync(batch.Id, new ListingRequest())).Items.Single();
        Assert.AreEqual(2, admin.Report.Other.Length);
        var firstReport = admin.Report.Other.Single(item => item.Title == "First movie");
        CollectionAssert.AreEqual(new[] { poster }, admin.Artwork[firstReport.ItemKey]);
        Assert.IsFalse(admin.Artwork.ContainsKey(admin.Report.Other.Single(item => item.Title == "Second movie").ItemKey));
        Assert.IsFalse(System.Text.Json.JsonSerializer.Serialize(page.Items.Single()).Contains(poster.Key, StringComparison.Ordinal));
        await using var rendering = new RazorRenderingFixture();
        var html = await rendering.Renderer.RenderAsync(page.Items.Single(), "https://local.test", default);
        var csv = ReportService.RenderCsv(page.Items.Single());
        StringAssert.Contains(html, "First movie");
        StringAssert.Contains(html, "Second movie");
        StringAssert.Contains(csv, "First movie");
        StringAssert.Contains(csv, "Second movie");
        await fixture.Store.WriteAsync(fixture.Connection("seerr", ProviderKind.Seerr));
        await fixture.Store.WriteAsync(new ExternalUser { Id = "seerr-user", ConnectionId = "seerr", ExternalId = "7", PersonId = person.Id });
        await fixture.Store.WriteAsync(new MediaRequest { Id = "request", ConnectionId = "seerr", ExternalUserId = "7", Kind = MediaKind.Movie, TmdbId = "101" });
        var mixed = (await fixture.Queries.ReportsAsync(batch.Id, new ListingRequest())).Items.Single();
        Assert.AreEqual(1, mixed.Requested.Length);
        Assert.AreEqual("First movie", mixed.Requested.Single().Title);
        Assert.AreEqual("Second movie", mixed.Other.Single().Title);
        person.AllowedLibraryIds = ["plex:private"];
        await fixture.Store.WriteAsync(person);
        var restricted = (await fixture.Queries.ReportsAsync(batch.Id, new ListingRequest())).Items.Single();
        Assert.AreEqual(0, restricted.Requested.Length + restricted.Other.Length);
        Assert.AreEqual(0, (await fixture.Queries.AdminReportPreviewsAsync(batch.Id, new ListingRequest())).Items.Single().Artwork.Count);
        Assert.IsTrue(restricted.Warnings.Any(warning => warning.Contains("confirmed access", StringComparison.Ordinal)));
        person.AllowedLibraryIds = ["plex:movies"];
        person.LibraryAccessConfirmed = false;
        await fixture.Store.WriteAsync(person);
        var unconfirmed = (await fixture.Queries.ReportsAsync(batch.Id, new ListingRequest())).Items.Single();
        Assert.AreEqual(0, unconfirmed.Requested.Length + unconfirmed.Other.Length);
        Assert.IsTrue(unconfirmed.Warnings.Any(warning => warning.Contains("synced permissions are unavailable", StringComparison.Ordinal)));
        person.LibraryAccessConfirmed = true;
        await fixture.Store.WriteAsync(person);
        batch.Targets[0].ItemKey = "unknown";
        batch.Targets[1].LibraryIds = ["plex:removed-copy"];
        await fixture.Store.WriteAsync(batch);
        var stale = (await fixture.Queries.ReportsAsync(batch.Id, new ListingRequest())).Items.Single();
        Assert.AreEqual(0, stale.Requested.Length + stale.Other.Length);
        Assert.IsTrue(stale.Warnings.Any(warning => warning.Contains("no longer available", StringComparison.Ordinal)));
        Assert.IsTrue(stale.Warnings.Any(warning => warning.Contains("selected library copies", StringComparison.Ordinal)));
    }
    [TestMethod]
    public void AliasAndSourceMustBothMatchTheSelectedEntitledCopy()
    {
        var selected = new SourceItem { Id = "selected", ConnectionId = "private-server", LibraryId = "movies", Kind = MediaKind.Movie, Available = true };
        var sibling = new SourceItem { Id = "sibling", ConnectionId = "public-server", LibraryId = "movies", Kind = MediaKind.Movie, Available = true };
        var person = new Person { Id = "recipient", Name = "Recipient", LibraryAccessConfirmed = true, AllowedLibraryIds = ["public-server:movies"] };
        var title = new CatalogTitle { Key = "canonical", Aliases = ["old"], Title = "Private title", Kind = MediaKind.Movie, Sources = [selected, sibling], LibraryIds = ["private-server:movies", "public-server:movies"] };
        var snapshot = new LibrarySnapshot([new() { Id = "private-server", Enabled = true }, new() { Id = "public-server", Enabled = true }],
            [selected, sibling], [title], [], [person], [], [], [], [], []);
        var batch = new CleanupBatch { Targets = [new() { ItemKey = "old", Title = "Private title", LibraryIds = ["private-server:movies"], SourceItemIds = ["selected"] }] };
        var restricted = ReportService.Build(batch, person, snapshot);
        Assert.AreEqual(0, restricted.Other.Length);
        Assert.IsFalse(string.Join(" ", restricted.Warnings).Contains("Private title", StringComparison.Ordinal));
        person.AllowedLibraryIds = ["private-server:movies"];
        var unrelated = ReportService.Build(batch, person, snapshot with { Titles = [title with { Key = "different", Aliases = [] }] });
        Assert.AreEqual(0, unrelated.Other.Length);
        Assert.IsTrue(unrelated.Warnings.Any(warning => warning.Contains("no longer available", StringComparison.Ordinal)));
        var entitled = ReportService.Build(batch, person, snapshot);
        Assert.AreEqual(0, entitled.Other.Length);
        Assert.IsTrue(entitled.Warnings.Any(warning => warning.Contains("could not be verified", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task FrozenWholeMovieFingerprintSurvivesReconciliationButRejectsChangedIdentity()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        var selectedPoster = new CachedImage(new string('e', 64), new string('f', 64));
        var siblingPoster = new CachedImage(new string('1', 64), new string('2', 64));
        var selected = fixture.Movie("plex", "selected", "101") with { Title = "Selected", PosterImage = selectedPoster };
        var sibling = fixture.Movie("plex", "sibling", "202") with { Title = "Sibling", PosterImage = siblingPoster, Files = [new("/movies/sibling.mkv", 1000)] };
        var valid = fixture.Movie("plex", "valid", "303") with { Title = "Valid movie", Files = [new("/movies/valid.mkv", 1000)] };
        await fixture.SeedAsync(selected, sibling, valid);
        var catalog = await fixture.Catalog.ReadCatalogAsync();
        var oldKey = catalog.Titles.Single(title => title.Sources.Any(source => source.Id == selected.Id)).Key;
        var otherKey = catalog.Titles.Single(title => title.Sources.Any(source => source.Id == sibling.Id)).Key;
        var validKey = catalog.Titles.Single(title => title.Sources.Any(source => source.Id == valid.Id)).Key;
        var otherIdentity = catalog.Identities.Single(identity => identity.Id == otherKey);
        otherIdentity.CreatedAt = fixture.Now.AddYears(-1);
        await fixture.Store.WriteAsync(otherIdentity);
        var batch = await fixture.Cleanup.CreateAsync("Frozen", new CleanupPolicy { IncludeNeverPlayed = true }, [oldKey, validKey], "admin", default);
        batch = await fixture.Workflow.StartNoticesAsync(batch.Id, "admin", default);
        var target = batch.Targets.Single(item => item.ItemKey == oldKey);
        await fixture.Store.WriteAsync(sibling with { ProviderIds = new() { ["tmdb"] = "101" } });
        await fixture.Catalog.ReconcileAsync();
        catalog = await fixture.Catalog.ReadCatalogAsync();
        var merged = catalog.Titles.Single(title => title.Aliases.Contains(oldKey));
        Assert.AreNotEqual(oldKey, merged.Key);
        CollectionAssert.Contains(merged.Aliases, oldKey);
        var frozenRoot = merged with { Key = oldKey };
        var roots = merged.Sources.Where(source => target.SourceItemIds.Contains(source.Id)).ToArray();
        var leaves = merged.Leaves.Where(source => target.SourceItemIds.Contains(source.Id)).ToArray();
        var rebuilt = CleanupScopes.Build(frozenRoot, roots, leaves, catalog.Connections, target.ScopeKind, target.SeasonNumber, target.EpisodeNumber);
        Assert.AreEqual(target.Fingerprint, rebuilt.Fingerprint, "Frozen key and exact selected sources must reproduce the original hash.");
        await fixture.Store.WriteAsync(selected with { ContentGuid = "recycled-item" });
        catalog = await fixture.Catalog.ReadCatalogAsync();
        merged = catalog.Titles.Single(title => title.Aliases.Contains(oldKey));
        roots = merged.Sources.Where(source => target.SourceItemIds.Contains(source.Id)).ToArray();
        leaves = merged.Leaves.Where(source => target.SourceItemIds.Contains(source.Id)).ToArray();
        rebuilt = CleanupScopes.Build(merged with { Key = oldKey }, roots, leaves, catalog.Connections, target.ScopeKind, target.SeasonNumber, target.EpisodeNumber);
        Assert.AreNotEqual(target.Fingerprint, rebuilt.Fingerprint, "Changed source identity must fail verification.");
        var person = new Person { Id = "recipient", Name = "Recipient", LibraryAccessConfirmed = true, AllowedLibraryIds = ["plex:movies"] };
        await fixture.Store.WriteAsync(person);
        var changed = ReportService.Build(batch, person, await fixture.Catalog.ReadAsync());
        Assert.AreEqual("Valid movie", changed.Other.Single().Title);
        Assert.IsTrue(changed.Warnings.Any(warning => warning.Contains("could not be verified", StringComparison.Ordinal)));
        Assert.ThrowsException<ReportingException>(() => ReportService.RenderCsv(changed));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Reports.RenderHtmlAsync(changed, "https://local.test", default));
        person.ReportEnabled = true;
        person.Email = "recipient@example.test";
        await fixture.Store.WriteAsync(person);
        await fixture.Store.WriteAsync(new AppSettings { RequireNotices = true, Smtp = new SmtpSettings { Host = "smtp.example.test" } });
        batch.NoticeRecipientIds = [person.Id];
        await fixture.Store.WriteAsync(batch);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Reports.QueueAsync(batch.Id, "admin", default));
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Length);
        Assert.AreEqual(0, fixture.Renderer.Calls);
        Assert.AreEqual(0, fixture.Sender.Calls);
        var unchanged = (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        Assert.AreEqual(batch.Revision, unchanged.Revision);
        Assert.AreEqual(target.Fingerprint, unchanged.Targets.Single(item => item.ItemKey == oldKey).Fingerprint);
        Assert.IsNull(unchanged.NoticesCompletedAt);
        await fixture.Store.WriteAsync(selected);
        var verifiedReport = ReportService.Build(batch, person, await fixture.Catalog.ReadAsync());
        Assert.AreEqual(2, verifiedReport.Other.Length);
        Assert.IsTrue(verifiedReport.Other.Any(item => item.Title == "Selected"));
        var indexed = await fixture.Queries.ReportsAsync(batch.Id, new ListingRequest(), person.Id);
        Assert.AreEqual(2, indexed.Items.Single().Other.Length);
        Assert.IsTrue(indexed.Items.Single().Other.Any(item => item.Title == "Selected"));
        var preview = (await fixture.Queries.AdminReportPreviewsAsync(batch.Id, new ListingRequest())).Items.Single();
        CollectionAssert.AreEqual(new[] { selectedPoster }, preview.Artwork[oldKey]);
        Assert.IsFalse(preview.Artwork.Values.SelectMany(images => images).Contains(siblingPoster));
        person.AllowedLibraryIds = ["plex:private"];
        await fixture.Store.WriteAsync(person);
        var restrictedAlias = (await fixture.Queries.ReportsAsync(batch.Id, new ListingRequest(), person.Id)).Items.Single();
        Assert.AreEqual(0, restrictedAlias.Requested.Length + restrictedAlias.Other.Length);
        Assert.IsFalse(string.Join(" ", restrictedAlias.Warnings).Contains("Selected", StringComparison.Ordinal));
        person.AllowedLibraryIds = ["plex:movies"];
        person.LibraryAccessConfirmed = false;
        await fixture.Store.WriteAsync(person);
        var unconfirmedAlias = (await fixture.Queries.ReportsAsync(batch.Id, new ListingRequest(), person.Id)).Items.Single();
        Assert.AreEqual(0, unconfirmedAlias.Requested.Length + unconfirmedAlias.Other.Length);
        person.LibraryAccessConfirmed = true;
        await fixture.Store.WriteAsync(person);
        await fixture.Store.WriteAsync(fixture.Connection("seerr", ProviderKind.Seerr));
        await fixture.Store.WriteAsync(new ExternalUser { Id = "alias-user", ConnectionId = "seerr", ExternalId = "7", PersonId = person.Id });
        await fixture.Store.WriteAsync(new MediaRequest { Id = "alias-request", ConnectionId = "seerr", ExternalUserId = "7", Kind = MediaKind.Movie, TmdbId = "101" });
        var mixed = (await fixture.Queries.ReportsAsync(batch.Id, new ListingRequest(), person.Id)).Items.Single();
        Assert.AreEqual("Selected", mixed.Requested.Single().Title);
        Assert.AreEqual("Valid movie", mixed.Other.Single().Title);
        var directMixed = ReportService.Build(batch, person, await fixture.Catalog.ReadAsync());
        Assert.AreEqual(System.Text.Json.JsonSerializer.Serialize(directMixed.Requested, ModelJson.Options), System.Text.Json.JsonSerializer.Serialize(mixed.Requested, ModelJson.Options));
        Assert.AreEqual(System.Text.Json.JsonSerializer.Serialize(directMixed.Other, ModelJson.Options), System.Text.Json.JsonSerializer.Serialize(mixed.Other, ModelJson.Options));
        await using var rendering = new RazorRenderingFixture();
        var html = await rendering.Renderer.RenderAsync(mixed, "https://local.test", default);
        var csv = ReportService.RenderCsv(mixed);
        StringAssert.Contains(html, "Selected");
        StringAssert.Contains(html, "Valid movie");
        StringAssert.Contains(csv, "Selected");
        StringAssert.Contains(csv, "Valid movie");
        var secondPerson = person with { Id = "second-recipient", Email = "second@example.test" };
        await fixture.Store.WriteAsync(secondPerson);
        batch.NoticeRecipientIds = [person.Id, secondPerson.Id];
        await fixture.Store.WriteAsync(batch);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        Assert.AreEqual(2, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Length);
        await fixture.Store.WriteAsync(selected with { ContentGuid = "recycled-after-queue" });
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Reports.SendQueuedAsync(default));
        Assert.AreEqual(0, fixture.Sender.Calls);
        Assert.IsTrue((await fixture.Store.ReadAllAsync<ReportDelivery>()).All(delivery => delivery.Status == DeliveryStatus.Queued));
        var blocked = (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        Assert.AreEqual(batch.Revision, blocked.Revision);
        Assert.AreEqual(target.Fingerprint, blocked.Targets.Single(item => item.ItemKey == oldKey).Fingerprint);
        Assert.IsNull(blocked.NoticesCompletedAt);
    }

    [TestMethod]
    public async Task AttemptedNoticesDoNotReauthorizeChangedRecipientsOrIdentities()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(new AppSettings { Smtp = new SmtpSettings { Host = "smtp.example.test" } });
        await fixture.Store.WriteAsync(new CleanupBatch
        {
            Id = "attempted",
            Revision = 1,
            Status = BatchStatus.Notices,
            NoticeRecipientIds = ["accepted", "uncertain", "sending"],
            Targets = [new CleanupTarget { ItemKey = "missing-identity" }]
        });
        await fixture.Store.WriteManyAsync(new[] { DeliveryStatus.Accepted, DeliveryStatus.Uncertain, DeliveryStatus.Sending }.Select(status => new ReportDelivery
        {
            Id = status.ToString(),
            BatchId = "attempted",
            BatchRevision = 1,
            PersonId = status.ToString().ToLowerInvariant(),
            Status = status
        }));

        await fixture.Reports.SendQueuedAsync(default);
        await fixture.Reports.SendQueuedAsync(default);

        Assert.AreEqual(0, fixture.Sender.Calls);
        var deliveries = await fixture.Store.ReadAllAsync<ReportDelivery>();
        Assert.AreEqual(DeliveryStatus.Accepted, deliveries.Single(delivery => delivery.Id == "Accepted").Status);
        Assert.AreEqual(DeliveryStatus.Uncertain, deliveries.Single(delivery => delivery.Id == "Uncertain").Status);
        Assert.AreEqual(DeliveryStatus.Uncertain, deliveries.Single(delivery => delivery.Id == "Sending").Status, "An ownerless historical Sending row must remain non-retryable and recover conservatively.");
        Assert.IsNull((await fixture.Store.ReadAsync<CleanupBatch>("attempted"))!.NoticesCompletedAt);
    }

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task InactiveQueuedRevisionIsCancelledBeforeIdentityVerification(bool cancelled)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(new AppSettings { Smtp = new SmtpSettings { Host = "smtp.example.test" } });
        await fixture.Store.WriteAsync(new CleanupBatch
        {
            Id = "inactive",
            Revision = cancelled ? 1 : 2,
            Status = BatchStatus.Notices,
            CancellationRequestedAt = cancelled ? fixture.Now : null,
            NoticeRecipientIds = ["missing-person"],
            Targets = [new CleanupTarget { ItemKey = "missing-identity" }]
        });
        await fixture.Store.WriteAsync(new ReportDelivery
        {
            Id = "queued",
            BatchId = "inactive",
            BatchRevision = 1,
            PersonId = "missing-person",
            Status = DeliveryStatus.Queued
        });

        await fixture.Reports.SendQueuedAsync(default);

        Assert.AreEqual(0, fixture.Sender.Calls);
        Assert.AreEqual(DeliveryStatus.Cancelled, (await fixture.Store.ReadAsync<ReportDelivery>("queued"))!.Status);
        Assert.IsNull((await fixture.Store.ReadAsync<CleanupBatch>("inactive"))!.NoticesCompletedAt);
    }

    [DataTestMethod]
    [DataRow(CleanupScopeKind.WholeTitle)]
    [DataRow(CleanupScopeKind.Season)]
    [DataRow(CleanupScopeKind.Episode)]
    public void RetainedTvAliasRequiresIdentityReview(CleanupScopeKind scope)
    {
        var source = new SourceItem { Id = "series", ConnectionId = "plex", LibraryId = "tv", Kind = MediaKind.Series, Available = true };
        var title = new CatalogTitle { Key = "current", Aliases = ["frozen"], Kind = MediaKind.Series, Sources = [source], LibraryIds = ["plex:tv"] };
        var batch = new CleanupBatch
        {
            Targets = [new CleanupTarget { ItemKey = "frozen", Title = "Private series", ScopeKind = scope, SourceItemIds = [source.Id], LibraryIds = ["plex:tv"], Fingerprint = "frozen-hash" }]
        };
        var person = new Person { LibraryAccessConfirmed = true, AllowedLibraryIds = ["plex:tv"] };
        var snapshot = new LibrarySnapshot([new Connection { Id = "plex", Enabled = true }], [source], [title], [], [person], [], [], [], [], []);

        var report = ReportService.Build(batch, person, snapshot);

        Assert.AreEqual(0, report.Requested.Length + report.Other.Length);
        Assert.IsTrue(report.IdentityVerificationFailed);
        Assert.IsTrue(report.Warnings.Any(warning => warning.Contains("could not be verified", StringComparison.Ordinal)));
        Assert.IsFalse(string.Join(" ", report.Warnings).Contains("Private series", StringComparison.Ordinal));
        Assert.ThrowsException<ReportingException>(() => ReportService.RenderCsv(report));
    }

}
