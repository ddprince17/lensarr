using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class SharedAssetNoticeTests
{
    [DataTestMethod]
    [DataRow("changed-selected")]
    [DataRow("mixed-copy")]
    [DataRow("size-conflict")]
    [DataRow("different-file")]
    [DataRow("missing-file")]
    [DataRow("missing-proof")]
    [DataRow("tampered-proof")]
    [DataRow("unreviewed-mapping")]
    public void IncompleteOrChangedPhysicalImpactCannotWidenNoticeAccess(string change)
    {
        var connections = new[] { new Connection { Id = "plex", SharedMediaGroupId = "reviewed" }, new Connection { Id = "jellyfin", SharedMediaGroupId = "reviewed" } };
        var selected = new SourceItem { Id = "selected", ConnectionId = "plex", LibraryId = "movies", Kind = MediaKind.Movie, Files = [new("/plex/feature.mkv", 100)] };
        var copy = selected with { Id = "copy", ConnectionId = "jellyfin", Files = [new("/jellyfin/feature.mkv", 100)] };
        var title = new CatalogTitle { Key = "movie", Kind = MediaKind.Movie, Sources = [selected, copy], Leaves = [selected, copy], LibraryIds = ["plex:movies", "jellyfin:movies"] };
        var frozen = CleanupScopes.Build(title, [selected], [selected], connections, CleanupScopeKind.WholeTitle, null, null);
        var target = new CleanupTarget { ItemKey = title.Key, Title = "Private planned title", Fingerprint = frozen.Fingerprint, AssetKeys = frozen.AssetKeys, LibraryIds = ["plex:movies"], SourceItemIds = [selected.Id] };
        switch (change)
        {
            case "changed-selected":
                selected = selected with { ContentGuid = "replacement" };
                break;
            case "mixed-copy":
                copy = copy with { Files = [.. copy.Files, new("/jellyfin/private.mkv", 100)] };
                break;
            case "size-conflict":
                copy = copy with { Files = [new("/jellyfin/feature.mkv", 200)] };
                break;
            case "different-file":
                copy = copy with { Files = [new("/jellyfin/private.mkv", 100)] };
                break;
            case "missing-file":
                copy = copy with { Files = [] };
                break;
            case "missing-proof":
                target.AssetKeys = [];
                break;
            case "tampered-proof":
                target.AssetKeys = ["not-the-selected-asset"];
                break;
            case "unreviewed-mapping":
                connections = [.. connections.Select(connection => connection with { SharedMediaGroupId = null })];
                break;
        }
        var person = new Person { LibraryAccessConfirmed = true, AllowedLibraryIds = ["jellyfin:movies"] };
        var snapshot = new LibrarySnapshot(connections, [selected, copy], [title], [], [person], [], [], [], [], []);
        var report = ReportService.Build(new() { Targets = [target] }, person, snapshot);
        Assert.AreEqual(0, report.Requested.Length + report.Other.Length);
        Assert.IsFalse(string.Join(" ", report.Warnings).Contains(target.Title, StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task FrozenSharedImpactMatchesIndexedHtmlEmailAndNewPublicItemsWithoutChangingDeletionSelection()
    {
        await using var fixture = new TestFixture(applicationUrl: "https://local.test", emailItemLimit: 1);
        var (batch, person, copies) = await PrepareAsync(fixture);
        var poster = new CachedImage(new string('a', 64), new string('b', 64));
        await fixture.SeedAsync(copies.Select(copy => copy with { PosterImage = poster }).ToArray());
        var snapshot = await fixture.Catalog.ReadAsync();
        var direct = ReportService.Build(batch, person, snapshot);
        var indexed = (await fixture.Queries.ReportsAsync(batch.Id, new ListingRequest(), person.Id)).Items.Single();
        Assert.AreEqual(2, direct.Other.Length);
        CollectionAssert.AreEquivalent(direct.Other.Select(item => item.ItemKey).ToArray(), indexed.Other.Select(item => item.ItemKey).ToArray());
        Assert.AreEqual(0, direct.Requested.Length);
        Assert.IsTrue(direct.Warnings.Any(warning => warning.Contains("No enabled Seerr", StringComparison.Ordinal)));
        Assert.IsTrue(direct.Other.All(item => item.AuthorizedLibraryIds.SequenceEqual(["jellyfin:movies"])));
        var preview = (await fixture.Queries.AdminReportPreviewsAsync(batch.Id, new ListingRequest())).Items.Single();
        Assert.AreEqual(2, preview.Artwork.Count);
        Assert.IsTrue(preview.Artwork.Values.All(images => images.SequenceEqual([poster])));
        await using var rendering = new RazorRenderingFixture();
        var html = await rendering.Renderer.RenderAsync(indexed, "https://local.test", default);
        foreach (var target in batch.Targets)
        {
            StringAssert.Contains(html, target.Title);
            StringAssert.Contains(ReportService.RenderCsv(indexed), target.Title);
        }
        var email = NoticeEmail.Create(indexed, 1, "https://local.test/notice/#synthetic");
        Assert.AreEqual(2, email.Total);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var delivery = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single();
        var token = PublicNoticeTestPlan.Token(fixture, delivery);
        var frozen = await fixture.Store.ReadAllAsync<PublicNoticeItem>();
        Assert.AreEqual(2, frozen.Length);
        Assert.IsTrue(frozen.All(item => item.Target.AssetKeys.Length == 0 && item.Target.NoticeAssetFingerprint.Length == 64));
        var page = await fixture.PublicNotices.PageAsync(token, null, null, 10, default);
        Assert.AreEqual(2, page.Items.Length);
        var unchanged = (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        Assert.IsTrue(unchanged.Targets.All(target => target.LibraryIds.SequenceEqual(["plex:movies"]) && target.SourceItemIds.Length == 1));
        Assert.AreEqual(BatchStatus.Notices, unchanged.Status);
        Assert.IsNull(unchanged.NoticesCompletedAt);
        Assert.AreEqual(0, fixture.Sender.Calls);
        var selected = (await fixture.Store.ReadAsync<SourceItem>(batch.Targets[0].SourceItemIds.Single()))!;
        await fixture.Store.WriteAsync(selected with { ContentGuid = "changed-after-issue" });
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.PublicNotices.PageAsync(token, null, null, 10, default));
        Assert.AreEqual(404, error.StatusCode);
    }

    [TestMethod]
    public async Task AlreadyQueuedMailAndOldPublicSnapshotsDoNotGainNewSharedImpact()
    {
        await using var fixture = new TestFixture(applicationUrl: "https://local.test", emailItemLimit: 1);
        var (batch, person, copies) = await PrepareAsync(fixture);
        var before = ReportService.Build(batch, person, await fixture.Catalog.ReadAsync());
        Assert.AreEqual(0, before.Other.Length);
        var old = fixture.PublicNotices.Issue(batch, person, before);
        await fixture.Store.CommitAsync([ModelJson.Change(old.Grant), .. old.Items.Select(ModelJson.Change)]);
        var delivery = new ReportDelivery
        {
            Id = Identity.For(batch.Id, batch.Revision.ToString(), person.Id),
            BatchId = batch.Id,
            BatchRevision = batch.Revision,
            PersonId = person.Id,
            Recipient = person.Email!,
            Status = DeliveryStatus.Queued,
            NoticePreferenceFingerprint = NoticeTokens.Preferences(person),
            NoticeContentCiphertext = fixture.NoticeProtection.ProtectMail(new("Previously prepared content", "Previously prepared text", null))
        };
        await fixture.Store.WriteAsync(delivery);
        await fixture.SeedAsync(copies);
        Assert.AreEqual(2, ReportService.Build(batch, person, await fixture.Catalog.ReadAsync()).Other.Length);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        Assert.AreEqual(delivery.NoticeContentCiphertext, (await fixture.Store.ReadAsync<ReportDelivery>(delivery.Id))!.NoticeContentCiphertext);
        Assert.AreEqual(0, (await fixture.PublicNotices.PageAsync(old.Token, null, null, 10, default)).Total);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Length);
        var existingGrants = (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Length;
        await fixture.Store.WriteAsync(delivery with { Status = DeliveryStatus.Failed, SmtpAttemptCount = 1, SmtpAttemptedAt = fixture.Now, SmtpStatusCode = 550, SmtpFailureReason = SmtpFailureReason.Message });
        await fixture.Reports.RetryAsync(delivery.Id, "admin", default);
        var retried = (await fixture.Store.ReadAsync<ReportDelivery>(delivery.Id))!;
        Assert.IsTrue(delivery.NoticeContentCiphertext == retried.NoticeContentCiphertext, "An explicit retry must preserve the originally prepared message rather than adding newly visible shared impact.");
        Assert.IsNull(retried.PublicNoticeGrantId);
        Assert.AreEqual(existingGrants, (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Length);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    private static async Task<(CleanupBatch Batch, Person Person, SourceItem[] Copies)> PrepareAsync(TestFixture fixture)
    {
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync(new[]
        {
            fixture.Connection("plex") with { SharedMediaGroupId = "reviewed" },
            fixture.Connection("jellyfin", ProviderKind.Jellyfin) with { SharedMediaGroupId = "reviewed" }
        });
        await fixture.Store.WriteAsync(new AppSettings { RequireNotices = true, NoticeDays = 7, Smtp = new() { Host = "smtp.example.test" } });
        var movies = Enumerable.Range(1, 2).Select(index => fixture.Movie("plex", index.ToString(), (100 + index).ToString()) with
        {
            Title = "Frozen feature " + index,
            Files = [new("/movies/feature-" + index + ".mkv", 100)]
        }).ToArray();
        await fixture.SeedAsync(movies);
        var person = new Person
        {
            Id = "recipient",
            Name = "Recipient",
            Email = "recipient@example.test",
            ReportEnabled = true,
            LibraryAccessConfirmed = true,
            AllowedLibraryIds = ["jellyfin:movies"],
            LibraryAccess = new() { Mode = LibraryAccessMode.Automatic },
            LibraryGrants = [new("jellyfin:movies", fixture.Now.AddHours(24))]
        };
        await fixture.Store.WriteAsync(person);
        var batch = await fixture.Cleanup.CreateAsync("Frozen Plex copies", new CleanupPolicy { IncludeNeverPlayed = true },
            (await fixture.Catalog.ReadAsync()).Titles.Select(title => title.Key).ToArray(), "admin", default);
        batch = await fixture.Workflow.StartNoticesAsync(batch.Id, "admin", default, 7);
        var copies = movies.Select(movie => movie with { Id = "jellyfin-" + movie.Id, ConnectionId = "jellyfin", ExternalId = "jellyfin-" + movie.ExternalId }).ToArray();
        return (batch, person, copies);
    }

    [DataTestMethod]
    [DataRow(true, 1)]
    [DataRow(false, 0)]
    public void VerifiedJellyfinAccessOnlyReceivesTheExactFrozenSharedMovieImpact(bool shared, int expected)
    {
        var connections = new[]
        {
            new Connection { Id = "plex", Kind = ProviderKind.Plex, Enabled = true, SharedMediaGroupId = "reviewed" },
            new Connection { Id = "jellyfin", Kind = ProviderKind.Jellyfin, Enabled = true, SharedMediaGroupId = shared ? "reviewed" : null }
        };
        var selected = new SourceItem { Id = "selected", ConnectionId = "plex", LibraryId = "movies", Kind = MediaKind.Movie, Files = [new("/plex/feature.mkv", 100)] };
        var accessible = selected with { Id = "accessible", ConnectionId = "jellyfin", Files = [new("/jellyfin/feature.mkv", 100)] };
        var title = new CatalogTitle { Key = "film", Title = "Frozen movie", Kind = MediaKind.Movie, Sources = [selected, accessible], Leaves = [selected, accessible], LibraryIds = ["plex:movies", "jellyfin:movies"] };
        var frozen = CleanupScopes.Build(title, [selected], [selected], connections, CleanupScopeKind.WholeTitle, null, null);
        var target = new CleanupTarget { ItemKey = title.Key, Title = title.Title, LibraryIds = ["plex:movies"], SourceItemIds = [selected.Id], Fingerprint = frozen.Fingerprint, AssetKeys = frozen.AssetKeys };
        var person = new Person { Id = "recipient", LibraryAccessConfirmed = true, AllowedLibraryIds = ["jellyfin:movies"], LibraryGrants = [new("jellyfin:movies", DateTimeOffset.UtcNow.AddHours(1))] };
        var snapshot = new LibrarySnapshot(connections, [selected, accessible], [title], [], [person], [], [], [], [], []);
        var report = ReportService.Build(new() { Targets = [target] }, person, snapshot);
        Assert.AreEqual(0, report.Requested.Length);
        Assert.AreEqual(expected, report.Other.Length);
        if (expected > 0)
        {
            CollectionAssert.AreEqual(new[] { "jellyfin:movies" }, report.Other.Single().AuthorizedLibraryIds);
            Assert.AreEqual(1, frozen.ScopeReasons.Length, "Notice visibility must not remove the unselected shared-copy cleanup block.");
            CollectionAssert.AreEqual(new[] { "plex:movies" }, target.LibraryIds);
            CollectionAssert.AreEqual(new[] { selected.Id }, target.SourceItemIds);
        }
    }
}
