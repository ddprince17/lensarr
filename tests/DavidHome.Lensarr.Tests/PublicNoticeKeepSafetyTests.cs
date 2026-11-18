using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class PublicNoticeKeepSafetyTests
{
    [DataTestMethod]
    [DataRow(CleanupScopeKind.WholeTitle)]
    [DataRow(CleanupScopeKind.Season)]
    [DataRow(CleanupScopeKind.Episode)]
    public async Task AdminBulkDecisionPreservesExactTvScopeAndIndividualCorrection(CleanupScopeKind kind)
    {
        await using var fixture = new TestFixture();
        var (batch, issue, seed) = await PrepareTvAsync(fixture, kind);
        var result = await fixture.PublicKeeps.CreateBulkAsync(issue.Token, issue.KeepProof!, [0, 0], null, default);
        Assert.AreEqual(1, result.CreatedCount);
        var keep = (await fixture.Store.ReadAllAsync<KeepRequest>()).Single();
        Assert.AreEqual(batch.Targets.Single().ItemKey, keep.ItemKey);
        await fixture.KeepDecisions.DecideBulkAsync([new(keep.Id, 0, batch.Revision, "pending")], "accepted", "administrator", default);
        var rule = (await fixture.Store.ReadAllAsync<Protection>()).Single();
        Assert.AreEqual(keep.ItemKey, rule.ItemKey);
        Assert.AreEqual(keep.Id, rule.KeepRequestId);
        var unrelated = (await fixture.Cleanup.PreviewSelectionsAsync(batch.Policy, [seed.Roots[1]], default)).Single();
        Assert.IsFalse(unrelated.Reasons.Contains("Pending keep request"));
        Assert.IsFalse(unrelated.Reasons.Contains("Protected"));
        if (kind == CleanupScopeKind.Episode)
        {
            var sibling = (await fixture.Cleanup.PreviewSelectionsAsync(batch.Policy, [CleanupScopes.Key(seed.Roots[0], 0, 2)], default)).Single();
            Assert.IsTrue(sibling.Eligible, string.Join(", ", sibling.Reasons));
        }
        await fixture.KeepDecisions.DecideAsync(keep.Id, new("declined", 1, batch.Revision, "Correct this exact selection", "administrator"), default);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<Protection>()).Length);
        Assert.AreEqual(batch.Targets.Single().ItemKey, (await fixture.Store.ReadAsync<KeepRequest>(keep.Id))!.ItemKey);
    }

    [DataTestMethod]
    [DataRow(CleanupScopeKind.WholeTitle)]
    [DataRow(CleanupScopeKind.Season)]
    [DataRow(CleanupScopeKind.Episode)]
    public async Task BulkTvAnswerAndCorrectionPreserveExactScopeAndNeverProtectUnselectedSiblings(CleanupScopeKind kind)
    {
        await using var fixture = new TestFixture();
        var (batch, issue, seed) = await PrepareTvAsync(fixture, kind);
        var result = await fixture.PublicKeeps.CreateBulkAsync(issue.Token, issue.KeepProof!, [0, 0], null, default);
        Assert.AreEqual(1, result.CreatedCount);
        var keep = (await fixture.Store.ReadAllAsync<KeepRequest>()).Single();
        Assert.AreEqual(batch.Targets.Single().ItemKey, keep.ItemKey);
        await fixture.KeepDecisions.DecideAsync(keep.Id, new("accepted", 0, batch.Revision, null, "administrator"), default);
        var rule = (await fixture.Store.ReadAllAsync<Protection>()).Single();
        Assert.AreEqual(keep.ItemKey, rule.ItemKey);
        Assert.AreEqual(keep.Id, rule.KeepRequestId);
        var unrelated = (await fixture.Cleanup.PreviewSelectionsAsync(batch.Policy, [seed.Roots[1]], default)).Single();
        Assert.IsFalse(unrelated.Reasons.Contains("Pending keep request"));
        Assert.IsFalse(unrelated.Reasons.Contains("Protected"));
        if (kind == CleanupScopeKind.Episode)
        {
            var sibling = (await fixture.Cleanup.PreviewSelectionsAsync(batch.Policy, [CleanupScopes.Key(seed.Roots[0], 0, 2)], default)).Single();
            Assert.IsTrue(sibling.Eligible, string.Join(", ", sibling.Reasons));
        }
        await fixture.KeepDecisions.DecideAsync(keep.Id, new("declined", 1, batch.Revision, "Correct this exact selection", "administrator"), default);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<Protection>()).Length);
        Assert.AreEqual(batch.Targets.Single().ItemKey, (await fixture.Store.ReadAsync<KeepRequest>(keep.Id))!.ItemKey);
    }

    [DataTestMethod]
    [DataRow("cancel")]
    [DataRow("revision")]
    [DataRow("ready")]
    [DataRow("deadline")]
    [DataRow("privacy")]
    [DataRow("withdrawn")]
    [DataRow("stale")]
    [DataRow("sourceMissing")]
    [DataRow("fileChanged")]
    [DataRow("frozenTamper")]
    [DataRow("recipientBinding")]
    public async Task ChangedCurrentAuthorityOrFrozenProofCannotCreatePendingRequests(string change)
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        var (batch, mail) = await PrepareAsync(fixture);
        var first = (await fixture.Store.ReadAsync<Person>("first"))!;
        var source = (await fixture.Store.ReadAllAsync<SourceItem>()).First();
        switch (change)
        {
            case "cancel":
                await fixture.Workflow.CancelAsync(batch.Id, "admin", default);
                break;
            case "revision":
                await fixture.Store.WriteAsync(batch with { Revision = batch.Revision + 1 });
                break;
            case "ready":
                await fixture.Store.WriteAsync(batch with { Status = BatchStatus.Ready });
                break;
            case "deadline":
                await fixture.Store.WriteAsync(batch with { Status = BatchStatus.Waiting, NoticesCompletedAt = clock.Now, DeleteAfter = clock.Now.AddDays(batch.NoticeDays) });
                clock.Now += TimeSpan.FromDays(batch.NoticeDays);
                break;
            case "privacy":
                await fixture.Store.WriteAsync(first with { LibraryAccessInvalidatedAt = clock.Now.AddTicks(1) });
                break;
            case "withdrawn":
                await fixture.Store.WriteAsync(first with { LibraryAccessConfirmed = false, AllowedLibraryIds = [] });
                break;
            case "stale":
                await fixture.Store.WriteAsync(first with { LibraryGrants = [new("plex:movies", clock.Now.AddSeconds(-1))] });
                break;
            case "sourceMissing":
                await fixture.Store.WriteAsync(source with { Available = false });
                break;
            case "fileChanged":
                await fixture.Store.WriteAsync(source with { Files = [new("/movies/different-private-copy.mkv", 2000)] });
                break;
            case "frozenTamper":
                var frozen = (await fixture.Store.ReadAllAsync<PublicNoticeItem>()).First(item => item.GrantId == NoticeTokens.Hash(mail.Token!));
                await fixture.Store.WriteAsync(frozen with { Item = frozen.Item with { Title = "A different disclosed title" } });
                break;
            case "recipientBinding":
                var grant = (await fixture.Store.ReadAsync<PublicNoticeGrant>(NoticeTokens.Hash(mail.Token!)!))!;
                var other = (await fixture.Store.ReadAsync<Person>("second"))!;
                await fixture.Store.WriteAsync(grant with { PersonId = other.Id, PreferenceFingerprint = NoticeTokens.Preferences(other) });
                break;
        }
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.PublicKeeps.CreateAsync(mail.Token!, mail.KeepProof!, 0, "Please retain", default));
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<KeepRequest>()).Length);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [DataTestMethod]
    [DataRow(CleanupScopeKind.WholeTitle)]
    [DataRow(CleanupScopeKind.Season)]
    [DataRow(CleanupScopeKind.Episode)]
    public async Task TvKeepUsesTheExactExistingFrozenScopeWithoutWidening(CleanupScopeKind kind)
    {
        await using var fixture = new TestFixture();
        var (batch, issue, seed) = await PrepareTvAsync(fixture, kind);
        var key = batch.Targets.Single().ItemKey;
        var target = batch.Targets.Single();
        Assert.IsTrue(NoticeRecipientReviewProof.Matches(batch, await fixture.Catalog.ReadAsync()), "Full current TV inventory must match the original scope.");
        Assert.IsTrue(NoticeRecipientReviewProof.MatchesIssued(target, issue.Items[0].Target), "Issued finite scope must retain its original proof.");
        var stored = (await fixture.Store.ReadAsync<PublicNoticeItem>(issue.Items[0].Id))!;
        Assert.AreEqual(NoticeTokens.KeepItemHash(issue.Items[0]), NoticeTokens.KeepItemHash(stored), "Frozen TV item hashing must round-trip.");
        var read = (await fixture.NoticeQueries.KeepItemAsync(issue.Grant.Id, 0, default))!;
        Assert.IsTrue(PublicNoticeKeepService.Authorized(read.Access.Grant, issue.KeepProof), "Write proof must retain the captured TV binding.");
        Assert.IsTrue(NoticeLinkLifetime.Active(read.Access, fixture.Clock.GetUtcNow()), "TV capability must remain in its captured phase.");
        Assert.IsTrue(read.Verified, "Indexed TV inventory must verify the exact finite scope.");
        await fixture.PublicKeeps.CreateAsync(issue.Token, issue.KeepProof!, 0, "Keep this exact TV scope", default);
        var keep = (await fixture.Store.ReadAllAsync<KeepRequest>()).Single();
        Assert.AreEqual(key, keep.ItemKey);
        var candidate = (await fixture.Cleanup.PreviewSelectionsAsync(batch.Policy, [key], default)).Single();
        Assert.IsTrue(candidate.Reasons.Contains("Pending keep request"));
        var unrelated = (await fixture.Cleanup.PreviewSelectionsAsync(batch.Policy, [seed.Roots[1]], default)).Single();
        Assert.IsFalse(unrelated.Reasons.Contains("Pending keep request"));
        if (kind == CleanupScopeKind.Episode)
        {
            var sibling = (await fixture.Cleanup.PreviewSelectionsAsync(batch.Policy, [CleanupScopes.Key(seed.Roots[0], 0, 2)], default)).Single();
            Assert.IsFalse(sibling.Reasons.Contains("Pending keep request"));
        }
    }

    [TestMethod]
    public async Task AuditFailureRollsBackPendingRequestAndConcurrentCancellationCannotPartiallyWrite()
    {
        await using var fixture = new TestFixture();
        var (_, mail) = await PrepareAsync(fixture);
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "CREATE TRIGGER reject_public_keep BEFORE INSERT ON documents WHEN new.type='AuditEntry' AND json_extract(new.json,'$.action')='keep-request.created' BEGIN SELECT RAISE(ABORT,'synthetic keep rollback'); END";
        await command.ExecuteNonQueryAsync();
        await Assert.ThrowsExceptionAsync<SqliteException>(() => fixture.PublicKeeps.CreateAsync(mail.Token!, mail.KeepProof!, 0, "Please retain", default));
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<KeepRequest>()).Length);
        using (await fixture.Gate.EnterAccountChangeAsync())
        {
            using var cancellation = new CancellationTokenSource();
            var queued = fixture.PublicKeeps.CreateAsync(mail.Token!, mail.KeepProof!, 0, "Please retain", cancellation.Token);
            cancellation.Cancel();
            try
            {
                await queued;
                Assert.Fail("A cancelled queued keep command must not complete.");
            }
            catch (OperationCanceledException exception)
            {
                Assert.AreEqual(cancellation.Token, exception.CancellationToken);
            }
        }
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<KeepRequest>()).Length);
    }

    [DataTestMethod]
    [DataRow(CleanupScopeKind.WholeTitle, "missingParent")]
    [DataRow(CleanupScopeKind.Season, "parentChanged")]
    [DataRow(CleanupScopeKind.Episode, "leafParent")]
    [DataRow(CleanupScopeKind.Season, "leafLibrary")]
    [DataRow(CleanupScopeKind.Episode, "privateFile")]
    [DataRow(CleanupScopeKind.Season, "newLeaf")]
    [DataRow(CleanupScopeKind.Episode, "sharedMapping")]
    public async Task ChangedTvParentLeafMembershipOrPhysicalMappingCannotWidenTheFrozenRequest(CleanupScopeKind kind, string change)
    {
        await using var fixture = new TestFixture();
        var (_, issue, _) = await PrepareTvAsync(fixture, kind);
        var sources = await fixture.Store.ReadAllAsync<SourceItem>();
        var parent = sources.Single(source => source.Kind == MediaKind.Series && source.ExternalId == "show-0");
        var leaf = sources.Single(source => source.Kind == MediaKind.Episode && source.SeriesExternalId == "show-0" && source.EpisodeNumber == 1);
        switch (change)
        {
            case "missingParent":
                await fixture.Store.DeleteAsync<SourceItem>(parent.Id);
                break;
            case "parentChanged":
                await fixture.Store.WriteAsync(parent with { ContentGuid = "changed-canonical-parent" });
                break;
            case "leafParent":
                await fixture.Store.WriteAsync(leaf with { SeriesExternalId = "show-1" });
                break;
            case "leafLibrary":
                await fixture.Store.WriteAsync(leaf with { LibraryId = "private-tv" });
                break;
            case "privateFile":
                await fixture.Store.WriteAsync(leaf with { Files = [new("/private/different-episode.mkv", 1234)] });
                break;
            case "newLeaf":
                await fixture.Store.WriteAsync(leaf with { Id = "new-current-episode", ExternalId = "new-current-episode", EpisodeNumber = 4 });
                break;
            case "sharedMapping":
                var connection = (await fixture.Store.ReadAsync<Connection>("plex"))!;
                await fixture.Store.WriteAsync(connection with { SharedMediaGroupId = "changed-physical-scope", StorageRoots = [new("/movies", "changed-volume")] });
                break;
        }
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.PublicKeeps.CreateAsync(issue.Token, issue.KeepProof!, 0, "Keep this exact scope", default));
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<KeepRequest>()).Length);
    }

    [TestMethod]
    public async Task TemporaryStalenessPausesKeepWritesAndSameGrantsRecoverWithinOriginalDeadline()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        var (batch, mail) = await PrepareAsync(fixture);
        var deadline = clock.Now.AddDays(batch.NoticeDays);
        await fixture.Store.WriteAsync(batch with { Status = BatchStatus.Waiting, NoticesCompletedAt = clock.Now, DeleteAfter = deadline });
        var person = (await fixture.Store.ReadAsync<Person>("first"))!;
        await fixture.Store.WriteAsync(person with { LibraryGrants = [new("plex:movies", clock.Now.AddSeconds(-1))] });
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.PublicKeeps.CreateAsync(mail.Token!, mail.KeepProof!, 0, "Please retain", default));
        await fixture.Store.WriteAsync(person with { LibraryGrants = [new("plex:movies", clock.Now.AddHours(1))] });
        await fixture.PublicKeeps.CreateAsync(mail.Token!, mail.KeepProof!, 0, "Please retain", default);
        Assert.AreEqual(deadline, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.DeleteAfter);
        Assert.IsTrue((await fixture.Store.ReadAllAsync<ReportDelivery>()).All(delivery => delivery.Status == DeliveryStatus.Queued && delivery.SmtpAttemptCount == 0));
    }

    [DataTestMethod]
    [DataRow("revision")]
    [DataRow("cancel")]
    [DataRow("withdrawn")]
    public async Task QueuedKeepRechecksLatestCanonicalStateAfterConcurrentChange(string change)
    {
        await using var fixture = new TestFixture();
        var (batch, mail) = await PrepareAsync(fixture);
        Task<PublicKeepRequestResult> pending;
        using (await fixture.Gate.EnterAccountChangeAsync())
        {
            pending = fixture.PublicKeeps.CreateAsync(mail.Token!, mail.KeepProof!, 0, "Please retain", default);
            Assert.IsFalse(pending.IsCompleted);
            if (change == "revision")
            {
                await fixture.Store.WriteAsync(batch with { Revision = batch.Revision + 1 });
            }
            else if (change == "cancel")
            {
                await fixture.Store.WriteAsync(new CleanupCancellation { Id = batch.Id, Revision = batch.Revision, RequestedAt = fixture.Now });
            }
            else
            {
                var person = (await fixture.Store.ReadAsync<Person>("first"))!;
                await fixture.Store.WriteAsync(person with { LibraryAccessConfirmed = false, AllowedLibraryIds = [] });
            }
        }
        await Assert.ThrowsExceptionAsync<ReportingException>(() => pending);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<KeepRequest>()).Length);
    }

    [TestMethod]
    public async Task FreshnessRecoveryRestoresTheSameWriteScopeWithoutExtendingTheOriginalDeadlineOrAcceptingMail()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        var (batch, mail) = await PrepareAsync(fixture);
        var deadline = clock.Now.AddDays(batch.NoticeDays);
        await fixture.Store.WriteAsync(batch with { Status = BatchStatus.Waiting, NoticesCompletedAt = clock.Now, DeleteAfter = deadline });
        var person = (await fixture.Store.ReadAsync<Person>("first"))!;
        await fixture.Store.WriteAsync(person with { LibraryGrants = [new("plex:movies", clock.Now.AddTicks(-1))] });
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.PublicKeeps.CreateAsync(mail.Token!, mail.KeepProof!, 0, "Keep this feature", default));
        clock.Now += TimeSpan.FromMinutes(1);
        await fixture.Store.WriteAsync(person with { LibraryGrants = [new("plex:movies", clock.Now.AddHours(1))] });
        await fixture.PublicKeeps.CreateAsync(mail.Token!, mail.KeepProof!, 0, "Keep this feature", default);
        Assert.AreEqual(deadline, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.DeleteAfter);
        Assert.IsTrue((await fixture.Store.ReadAllAsync<ReportDelivery>()).All(delivery => delivery.Status == DeliveryStatus.Queued && delivery.SmtpAttemptCount == 0));
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task IndependentProviderGrantCanRequestOnlyTheFrozenExactSharedPhysicalImpact(bool samePhysicalCopy)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var connections = new[] { fixture.Connection("plex") with { SharedMediaGroupId = "reviewed" }, fixture.Connection("jf", ProviderKind.Jellyfin) with { SharedMediaGroupId = "reviewed" } };
        await fixture.Store.WriteManyAsync(connections);
        var selected = fixture.Movie("plex", "selected") with { Files = [new("/movies/feature.mkv", 100)] };
        var copy = fixture.Movie("jf", "copy") with { Files = [new("/movies/feature.mkv", 100)] };
        await fixture.Store.CommitAsync([ModelJson.Change(selected), ModelJson.Change(copy), ModelJson.Change(new ContentIdentity { Id = "shared-keep", Kind = MediaKind.Movie, SourceItemIds = [selected.Id, copy.Id] })]);
        var snapshot = await fixture.Catalog.ReadAsync();
        var title = snapshot.Titles.Single(title => title.Key == "shared-keep");
        var scope = CleanupScopes.Build(title, [selected], [selected], connections, CleanupScopeKind.WholeTitle, null, null);
        var person = new Person { Id = "jf-viewer", Name = "Jellyfin viewer", Email = "jf@example.test", ReportEnabled = true, LibraryAccessConfirmed = true, AllowedLibraryIds = ["jf:movies"] };
        await fixture.Store.WriteAsync(person);
        var target = new CleanupTarget { ItemKey = title.Key, Title = title.Title, Fingerprint = scope.Fingerprint, AssetKeys = scope.AssetKeys, SourceItemIds = [selected.Id], LibraryIds = ["plex:movies"] };
        var batch = new CleanupBatch { Id = "shared-keep-plan", Status = BatchStatus.Notices, Revision = 1, NoticesStartedAt = fixture.Now, NoticeDays = 2, NoticeRecipientIds = [person.Id], Targets = [target] };
        await fixture.Store.WriteAsync(batch);
        var report = ReportService.Build(batch, person, await fixture.Catalog.ReadAsync());
        Assert.AreEqual(1, report.Other.Length);
        var issue = fixture.PublicNotices.Issue(batch, person, report, true, "https://local.test");
        await fixture.Store.CommitAsync([ModelJson.Change(issue.Grant), .. issue.Items.Select(ModelJson.Change)]);
        if (samePhysicalCopy)
        {
            await fixture.PublicKeeps.CreateAsync(issue.Token, issue.KeepProof!, 0, "Keep the exact impacted file", default);
            Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<KeepRequest>()).Length);
        }
        else
        {
            await fixture.Store.WriteAsync(copy with { Files = [new("/movies/private-other-copy.mkv", 100)] });
            await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.PublicKeeps.CreateAsync(issue.Token, issue.KeepProof!, 0, "Keep this feature", default));
            Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<KeepRequest>()).Length);
        }
        CollectionAssert.AreEqual(new[] { selected.Id }, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.Targets.Single().SourceItemIds);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    private static async Task<(CleanupBatch Batch, PublicNoticeIssue Issue, TvBrowseSeed Seed)> PrepareTvAsync(TestFixture fixture, CleanupScopeKind kind)
    {
        var seed = await TvBrowseFixture.SeedAsync(fixture, 2, 3, unknown: false);
        var key = kind == CleanupScopeKind.WholeTitle ? seed.Roots[0] : CleanupScopes.Key(seed.Roots[0], 0, kind == CleanupScopeKind.Episode ? 1 : null);
        var scope = CleanupScopes.Resolve(await fixture.Catalog.ReadCatalogAsync(), key, ["plex:tv"]);
        var person = new Person { Id = "viewer", Name = "TV recipient", Email = "tv@example.test", ReportEnabled = true, LibraryAccessConfirmed = true, AllowedLibraryIds = ["plex:tv"] };
        await fixture.Store.WriteAsync(person);
        var target = new CleanupTarget
        {
            ItemKey = scope.Key,
            ParentTitleKey = scope.ParentTitleKey,
            ScopeKind = scope.ScopeKind,
            SeasonNumber = scope.SeasonNumber,
            EpisodeNumber = scope.EpisodeNumber,
            Title = scope.Title,
            Fingerprint = scope.Fingerprint,
            AssetKeys = scope.AssetKeys,
            LibraryIds = scope.LibraryIds,
            SourceItemIds = scope.Sources.Select(source => source.Id).ToArray(),
            EpisodeSourceItemIds = scope.Leaves.Select(source => source.Id).ToArray()
        };
        var batch = new CleanupBatch { Id = "tv-notice", Revision = 1, Status = BatchStatus.Notices, NoticesStartedAt = fixture.Now, NoticeDays = 2, NoticeRecipientIds = [person.Id], Targets = [target], Policy = new() { IncludeNeverPlayed = true } };
        await fixture.Store.WriteAsync(batch);
        var review = await fixture.Reports.ReviewRecipientsAsync(batch.Id, default);
        Assert.IsTrue(review.CanPrepare, "An actual finite TV notice revision must be reviewable with unchanged current proof.");
        var before = batch;
        batch = await fixture.Reports.PrepareRecipientRevisionAsync(batch.Id, review.Revision, review.Fingerprint, "admin", default);
        Assert.AreEqual(before.Revision + 1, batch.Revision);
        Assert.AreEqual(before.Targets.Single().ItemKey, batch.Targets.Single().ItemKey);
        var report = ReportService.Build(batch, person, await fixture.Catalog.ReadAsync());
        var issue = fixture.PublicNotices.Issue(batch, person, report, true, "https://local.test");
        await fixture.Store.CommitAsync([ModelJson.Change(issue.Grant), .. issue.Items.Select(ModelJson.Change)]);
        return (batch, issue, seed);
    }

    private static async Task<(CleanupBatch Batch, NoticeMailContent Mail)> PrepareAsync(TestFixture fixture)
    {
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, 1);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var delivery = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single(row => row.PersonId == "first");
        return (batch, fixture.NoticeProtection.ReadMail(delivery.NoticeContentCiphertext));
    }
}
