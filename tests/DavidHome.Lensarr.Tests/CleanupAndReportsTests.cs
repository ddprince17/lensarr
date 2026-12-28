using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class CleanupAndReportsTests
{
    private static async Task<(TestFixture Fixture, CleanupBatch Batch)> ApprovedAsync(bool shared = false, int noticeDays = 0)
    {
        var f = new TestFixture();
        await f.InitializeAsync();
        await f.Store.WriteAsync(new AppSettings { NoticeDays = noticeDays });
        await f.Store.WriteAsync(f.Connection("plex"));
        var item = f.Movie("plex");
        await f.SeedAsync(item);
        f.Plex.Snapshot = new ConnectorSnapshot { CatalogComplete = true, Items = [item] };
        f.Plex.Verified = [item];
        if (shared)
        {
            await f.Store.WriteAsync(f.Connection("jf", ProviderKind.Jellyfin));
            var mirror = f.Movie("jf") with
            {
                Files = [new("/media/movies/film/movie.mkv", 1000)]
            };
            await f.SeedAsync(mirror);
            f.Jellyfin.Snapshot = new ConnectorSnapshot { CatalogComplete = true, Items = [mirror] };
            f.Jellyfin.Verified = [mirror];
        }
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        var key = (await f.Catalog.ReadAsync()).Titles.Single().Key;
        var batch = await f.Cleanup.CreateAsync("Test plan", policy, [key], "admin", default);
        await f.Workflow.StartNoticesAsync(batch.Id, "admin", default);
        return (f, batch);
    }

    [TestMethod]
    public async Task NoDeletionBeforeConfirmedNotices()
    {
        var (f, batch) = await ApprovedAsync();
        await using var fixture = f;
        await Assert.ThrowsExceptionAsync<ReportingException>(() => f.ExecuteReviewedAsync(batch.Id, "admin", default));
        Assert.AreEqual(0, f.Plex.Deletes);
        await f.Workflow.ConfirmNoticesAsync(batch.Id, "admin", default);
        await f.ExecuteReviewedAsync(batch.Id, "admin", default);
        Assert.AreEqual(1, f.Plex.Deletes);
        Assert.AreEqual(TargetStatus.Deleted, (await f.Store.ReadAsync<CleanupBatch>(batch.Id))!.Targets.Single().Status);
    }

    [TestMethod]
    public async Task NoticePeriodIsCapturedAtApprovalAndCannotBeShortenedBySettings()
    {
        var (f, batch) = await ApprovedAsync(noticeDays: 7);
        await using var fixture = f;
        await f.Store.WriteAsync(new AppSettings { NoticeDays = 0 });
        var confirmed = await f.Workflow.ConfirmNoticesAsync(batch.Id, "admin", default);
        Assert.IsTrue(confirmed.DeleteAfter > DateTimeOffset.UtcNow.AddDays(6));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => f.ExecuteReviewedAsync(batch.Id, "admin", default));
        Assert.AreEqual(0, f.Plex.Deletes);
    }

    [TestMethod]
    public async Task PendingKeepRequestAfterFinalReviewPreventsDeletion()
    {
        var (f, batch) = await ApprovedAsync();
        await using var fixture = f;
        await f.Workflow.ConfirmNoticesAsync(batch.Id, "admin", default);
        await f.PrepareExecutionAsync(batch.Id);
        await f.Store.WriteAsync(new KeepRequest { BatchId = batch.Id, ItemKey = batch.Targets[0].ItemKey, Status = "pending" });
        await f.Cleanup.ExecuteAsync(batch.Id, "admin", default);
        Assert.AreEqual(0, f.Plex.Deletes);
        Assert.AreEqual(TargetStatus.Skipped, (await f.Store.ReadAsync<CleanupBatch>(batch.Id))!.Targets[0].Status);
    }

    [TestMethod]
    public async Task SharedFilesAreDeletedByOneOwner()
    {
        var (f, batch) = await ApprovedAsync(true);
        await using var fixture = f;
        await f.Workflow.ConfirmNoticesAsync(batch.Id, "admin", default);
        await f.ExecuteReviewedAsync(batch.Id, "admin", default);
        Assert.AreEqual(1, f.Plex.Deletes + f.Jellyfin.Deletes);
    }

    [TestMethod]
    public async Task ProtectionAddedAfterFinalReviewPreventsDeletion()
    {
        var (f, batch) = await ApprovedAsync();
        await using var fixture = f;
        await f.Workflow.ConfirmNoticesAsync(batch.Id, "admin", default);
        await f.PrepareExecutionAsync(batch.Id);
        await f.Store.WriteAsync(new Protection { ItemKey = batch.Targets.Single().ItemKey, Name = "Keep it" });
        await f.Cleanup.ExecuteAsync(batch.Id, "admin", default);
        Assert.AreEqual(0, f.Plex.Deletes);
        Assert.AreEqual(TargetStatus.Skipped, (await f.Store.ReadAsync<CleanupBatch>(batch.Id))!.Targets.Single().Status);
    }

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ChangedFilesOrTitleIdentityRequireAReviewedBatch(bool replaceFile)
    {
        var (f, batch) = await ApprovedAsync();
        await using var fixture = f;
        f.Plex.Verified = [replaceFile ? f.Movie("plex") with { Files = [new("/movies/film/new.mkv", 1100)] } :
            f.Movie("plex") with { ProviderIds = new() { ["tmdb"] = "replacement-content" } }];
        await f.Workflow.ConfirmNoticesAsync(batch.Id, "admin", default);
        await f.ExecuteReviewedAsync(batch.Id, "admin", default);
        Assert.AreEqual(0, f.Plex.Deletes);
        Assert.AreEqual(TargetStatus.Skipped, (await f.Store.ReadAsync<CleanupBatch>(batch.Id))!.Targets.Single().Status);
    }

    [TestMethod]
    public async Task ActivePlaybackAndFreshUsagePreventDeletion()
    {
        var (f, batch) = await ApprovedAsync();
        await using var fixture = f;
        f.Plex.Active = [new("plex", "1", "u")];
        await f.Workflow.ConfirmNoticesAsync(batch.Id, "admin", default);
        await f.ExecuteReviewedAsync(batch.Id, "admin", default);
        Assert.AreEqual(0, f.Plex.Deletes);
        var (g, second) = await ApprovedAsync();
        await using var secondFixture = g;
        g.Plex.Usage = new ConnectorSnapshot
        {
            Events = [new PlayEvent { Id = "fresh", ConnectionId = "plex", MediaServerConnectionId = "plex",
            ExternalItemId = "1", ExternalEventId = "fresh", StartedAt = DateTimeOffset.UtcNow, Evidence = EvidenceKind.NativeHistory }]
        };
        await g.Workflow.ConfirmNoticesAsync(second.Id, "admin", default);
        await g.ExecuteReviewedAsync(second.Id, "admin", default);
        Assert.AreEqual(0, g.Plex.Deletes);
    }

    [TestMethod]
    public async Task FailedImportPreservesCatalogAndBlocksCleanup()
    {
        var (f, batch) = await ApprovedAsync();
        await using var fixture = f;
        await f.Workflow.ConfirmNoticesAsync(batch.Id, "admin", default);
        await f.PrepareExecutionAsync(batch.Id);
        f.Plex.ReadFailure = new IOException("failure halfway through paging");
        await f.Sync.RefreshConnectionAsync("plex", "admin", default);
        await f.Cleanup.ExecuteAsync(batch.Id, "admin", default);
        Assert.AreEqual(0, f.Plex.Deletes);
        Assert.AreEqual(1, (await f.Catalog.ReadAsync()).Titles.Length);
        Assert.IsNotNull((await f.Store.ReadAsync<Connection>("plex"))!.Error);
    }

    [TestMethod]
    public async Task ChangedServerIdentityCannotOverwriteCatalogProvenance()
    {
        await using var f = new TestFixture();
        await f.InitializeAsync();
        await f.Store.WriteAsync(f.Connection("plex") with
        {
            ServerIdentity = "original-server"
        });
        await f.SeedAsync(f.Movie("plex"));
        f.Plex.Snapshot = new ConnectorSnapshot { Probe = new("replacement-server", "1", [], []), CatalogComplete = true };
        await f.Sync.RefreshAsync();
        Assert.AreEqual(1, (await f.Catalog.ReadAsync()).Titles.Length);
        var c = await f.Store.ReadAsync<Connection>("plex");
        Assert.AreEqual("original-server", c!.ServerIdentity);
        Assert.IsNotNull(c.Error);
    }

    [TestMethod]
    public async Task UnknownDeletionOutcomeIsNotRetried()
    {
        var (f, batch) = await ApprovedAsync();
        await using var fixture = f;
        f.Plex.DeleteFailure = new IOException("connection dropped after request");
        await f.Workflow.ConfirmNoticesAsync(batch.Id, "admin", default);
        await f.ExecuteReviewedAsync(batch.Id, "admin", default);
        Assert.AreEqual(TargetStatus.Uncertain, (await f.Store.ReadAsync<CleanupBatch>(batch.Id))!.Targets.Single().Status);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => f.ExecuteReviewedAsync(batch.Id, "admin", default));
        Assert.AreEqual(1, f.Plex.Deletes);
        StringAssert.Contains(f.CleanupLogger.Exceptions.Single()!.ToString(), "connection dropped after request");
        var blocked = (await f.Cleanup.PreviewAsync(new()
        {
            IncludeNeverPlayed = true
        })).Single();
        Assert.IsFalse(blocked.Eligible);
        Assert.IsTrue(blocked.Reasons.Any(x => x.Contains("uncertain")));
        await f.Cleanup.ResolveAsync(batch.Id, batch.Targets[0].ItemKey, false, "admin", default);
        Assert.IsTrue((await f.Cleanup.PreviewAsync(new()
        {
            IncludeNeverPlayed = true
        })).Single().Eligible);
    }

    [TestMethod]
    public async Task RecentSeriesEpisodesAreExcludedAndUnknownHistoryIsInformational()
    {
        await using var f = new TestFixture();
        await f.InitializeAsync();
        await f.Store.WriteAsync(f.Connection("plex") with
        {
            HistoryReliableSince = null
        });
        var series = f.Movie("plex") with
        {
            Kind = MediaKind.Series,
            Files = []
        };
        var episode = f.Movie("plex", "2") with
        {
            Kind = MediaKind.Episode,
            SeriesExternalId = "1",
            SourceAddedAt = f.Now.AddDays(-3)
        };
        await f.SeedAsync(series, episode);
        var candidate = (await f.Cleanup.PreviewAsync(new()
        {
            IncludeNeverPlayed = true
        })).Single();
        Assert.IsFalse(candidate.Eligible);
        Assert.IsFalse(candidate.Reasons.Any(x => x.Contains("History coverage")));
        Assert.IsTrue(candidate.Warnings.Any(x => x.Contains("History coverage")));
        Assert.IsTrue(candidate.Reasons.Any(x => x.Contains("episode was added")));
    }

    [TestMethod]
    public async Task ReportsMatchTypedRequestsAndDoNotLeakOtherLibraries()
    {
        await using var f = new TestFixture();
        await f.InitializeAsync();
        await f.Store.WriteManyAsync([f.Connection("plex"), f.Connection("seerr", ProviderKind.Seerr)]);
        var requested = f.Movie("plex", "1");
        var other = f.Movie("plex", "2", "456") with
        {
            Title = "Other film",
            Files = [new("/movies/other/file.mkv", 500)]
        };
        var privateItem = f.Movie("plex", "3", "789") with
        {
            LibraryId = "private",
            Title = "Private film",
            Files = [new("/movies/private/file.mkv", 500)]
        };
        await f.SeedAsync(requested, other, privateItem);
        var person = new Person { Id = "p", Name = "Person", LibraryAccessConfirmed = true, AllowedLibraryIds = ["plex:movies"] };
        await f.Store.WriteAsync(person);
        await f.Store.WriteAsync(new ExternalUser { Id = "request-user", ConnectionId = "seerr", ExternalId = "7", PersonId = person.Id });
        await f.Store.WriteManyAsync([
            new MediaRequest { Id = "movie-request", ConnectionId = "seerr", ExternalUserId = "7", Kind = MediaKind.Movie, TmdbId = "123" },
            new MediaRequest { Id = "wrong-kind", ConnectionId = "seerr", ExternalUserId = "7", Kind = MediaKind.Series, TmdbId = "456" }
        ]);
        var snapshot = await f.Catalog.ReadAsync();
        var batch = new CleanupBatch { Targets = [.. snapshot.Titles.Select(x => new CleanupTarget { ItemKey = x.Key, Title = x.Title })] };
        var report = ReportService.Build(batch, person, snapshot);
        Assert.AreEqual(1, report.Requested.Length);
        Assert.AreEqual("A film", report.Requested[0].Title);
        Assert.AreEqual(1, report.Other.Length);
        Assert.AreEqual("Other film", report.Other[0].Title);
        Assert.IsFalse(report.Requested.Concat(report.Other).Any(item => item.Title == "Private film"));
    }

    [TestMethod]
    public void CsvExportsEscapeSpreadsheetFormulas()
    {
        var report = new RecipientReport("b", "p", "<script>alert(1)</script>", null, null,
            [new("i", "=HYPERLINK(\"bad\")", "<img src=x onerror=alert(1)>", null, null)], [], []);
        Assert.IsTrue(ReportService.RenderCsv(report).Contains("\"'=HYPERLINK"));
    }

    [TestMethod]
    public async Task MailAcceptanceIsIdempotentAndDoesNotRetryUncertainSends()
    {
        await using var f = new TestFixture();
        await f.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(f, items: 1, secondRecipient: false);
        await f.Reports.QueueAsync(batch.Id, "admin", default);
        var prepared = (await f.Store.ReadAllAsync<ReportDelivery>()).Single();
        f.Sender.Fail = true;
        await f.Reports.SendQueuedAsync(default);
        await f.Reports.SendQueuedAsync(default);
        Assert.AreEqual(1, f.Sender.Calls);
        StringAssert.Contains(f.ReportLogger.Messages.Single(), prepared.Id);
        Assert.IsNotNull(f.ReportLogger.Exceptions.Single());
        Assert.AreEqual(DeliveryStatus.Uncertain, (await f.Store.ReadAsync<ReportDelivery>(prepared.Id))!.Status);
        Assert.IsNull((await f.Store.ReadAsync<CleanupBatch>(batch.Id))!.NoticesCompletedAt);
        var uncertain = (await f.Store.ReadAsync<ReportDelivery>(prepared.Id))!;
        Assert.AreEqual(1, uncertain.SmtpAttemptCount);
        Assert.IsNotNull(uncertain.SmtpClaimId);
        Assert.AreEqual(prepared.NoticeContentCiphertext, uncertain.NoticeContentCiphertext);
        Assert.AreEqual(prepared.PublicNoticeGrantId, uncertain.PublicNoticeGrantId);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task QueuedNoticesUseTheRendererAndNeverCommitPartialRendering(bool failSecondNotice)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.Store.WriteAsync(new AppSettings { Smtp = new SmtpSettings { Host = "smtp.example.test" } });
        await fixture.SeedAsync(fixture.Movie("plex"));
        var snapshot = await fixture.Catalog.ReadAsync();
        var title = snapshot.Titles.Single();
        var frozen = CleanupScopes.Build(title, title.Sources, title.Leaves, snapshot.Connections, CleanupScopeKind.WholeTitle, null, null);
        await fixture.Store.WriteManyAsync(new[] { "first", "second" }.Select(id => new Person
        {
            Id = id,
            Name = id,
            Email = id + "@example.test",
            ReportEnabled = true,
            LibraryAccessConfirmed = true,
            AllowedLibraryIds = ["*"]
        }));
        await fixture.Store.WriteAsync(new CleanupBatch
        {
            Id = "rendered-batch",
            Name = "Reviewed notices",
            Status = BatchStatus.Notices,
            NoticesStartedAt = fixture.Clock.GetUtcNow(),
            Revision = 1,
            NoticeRecipientIds = ["first", "second"],
            Targets = [new CleanupTarget
            {
                ItemKey = frozen.Key, Title = frozen.Title, ScopeKind = frozen.ScopeKind, LibraryIds = frozen.LibraryIds,
                Fingerprint = frozen.Fingerprint, SourceItemIds = [.. frozen.Sources.Select(source => source.Id)], AssetKeys = frozen.AssetKeys
            }]
        });
        fixture.Renderer.FailureCall = failSecondNotice ? 2 : null;

        if (failSecondNotice)
        {
            await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
                fixture.Reports.QueueAsync("rendered-batch", "admin", default));
            Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Length);
        }
        else
        {
            await fixture.Reports.QueueAsync("rendered-batch", "admin", default);
            await fixture.Reports.QueueAsync("rendered-batch", "admin", default);
            var deliveries = await fixture.Store.ReadAllAsync<ReportDelivery>();
            Assert.AreEqual(2, deliveries.Length);
            Assert.IsTrue(deliveries.All(delivery => delivery.Html.Length == 0 &&
                fixture.NoticeProtection.ReadMail(delivery.NoticeContentCiphertext).Html == "Rendered notice for " + delivery.PersonId));
        }
        Assert.AreEqual(2, fixture.Renderer.Calls);
    }
}
