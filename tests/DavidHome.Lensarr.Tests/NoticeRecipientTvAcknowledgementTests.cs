using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class NoticeRecipientTvAcknowledgementTests
{
    [DataTestMethod]
    [DataRow(CleanupScopeKind.WholeTitle)]
    [DataRow(CleanupScopeKind.Season)]
    [DataRow(CleanupScopeKind.Episode)]
    public async Task ApprovedFiniteTvNoticeKeepsOnlyItsOriginalSelectionAndNeverUnselectedSiblings(CleanupScopeKind kind)
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        var (batch, seed) = await PrepareAsync(fixture, clock, kind);
        var resolutions = new SqliteNoticeRecipientResolutions(fixture.DatabasePath, clock);
        var review = await resolutions.ReviewAsync(batch.Id, "viewer", default);
        Assert.IsTrue(review.CanApprove, review.Blocker);
        await resolutions.ApproveAsync(batch.Id, "viewer", review.Revision, review.Fingerprint, "admin", default);
        var queued = await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        Assert.AreEqual(1, queued.Queued);
        var delivery = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single();
        Assert.IsNotNull(delivery.RecipientAcknowledgementId);
        var mail = fixture.NoticeProtection.ReadMail(delivery.NoticeContentCiphertext);
        Assert.IsNotNull(await fixture.PublicNotices.AccessAsync(mail.Token!, default));
        var requested = await fixture.PublicKeeps.CreateAsync(mail.Token!, mail.KeepProof!, 0, "Keep this exact TV selection", default);
        var keep = (await fixture.Store.ReadAllAsync<KeepRequest>()).Single();
        Assert.AreEqual(batch.Targets.Single().ItemKey, keep.ItemKey);
        Assert.AreEqual("pending", requested.Status);
        Assert.AreEqual(keep.CreatedAt, requested.CreatedAt);
        Assert.IsFalse(requested.AlreadySubmitted);
        Assert.IsNotNull(keep.TargetFingerprint);
        var unrelated = (await fixture.Cleanup.PreviewSelectionsAsync(batch.Policy, [seed.Roots[1]], default)).Single();
        Assert.IsFalse(unrelated.Reasons.Contains("Pending keep request"));
        if (kind == CleanupScopeKind.Episode)
        {
            var sibling = (await fixture.Cleanup.PreviewSelectionsAsync(batch.Policy, [CleanupScopes.Key(seed.Roots[0], 0, 2)], default)).Single();
            Assert.IsTrue(sibling.Eligible, string.Join(", ", sibling.Reasons));
        }
        CollectionAssert.AreEqual(batch.Targets.Single().SourceItemIds, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.Targets.Single().SourceItemIds);
        CollectionAssert.AreEqual(batch.Targets.Single().EpisodeSourceItemIds, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.Targets.Single().EpisodeSourceItemIds);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [DataTestMethod]
    [DataRow(CleanupScopeKind.WholeTitle, "leafMissing")]
    [DataRow(CleanupScopeKind.WholeTitle, "parentChanged")]
    [DataRow(CleanupScopeKind.WholeTitle, "libraryChanged")]
    [DataRow(CleanupScopeKind.Season, "leafMissing")]
    [DataRow(CleanupScopeKind.Season, "parentChanged")]
    [DataRow(CleanupScopeKind.Season, "libraryChanged")]
    [DataRow(CleanupScopeKind.Episode, "leafMissing")]
    [DataRow(CleanupScopeKind.Episode, "parentChanged")]
    [DataRow(CleanupScopeKind.Episode, "libraryChanged")]
    public async Task ChangedFiniteLeafProofCannotBeApprovedOrExcludedIntoAChangedPlan(CleanupScopeKind kind, string change)
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        var (batch, _) = await PrepareAsync(fixture, clock, kind);
        var resolutions = new SqliteNoticeRecipientResolutions(fixture.DatabasePath, clock);
        var before = await resolutions.ReviewAsync(batch.Id, "viewer", default);
        Assert.IsTrue(before.CanApprove, before.Blocker);
        var source = (await fixture.Store.ReadAllAsync<SourceItem>()).Single(item => item.Id == batch.Targets.Single().EpisodeSourceItemIds[0]);
        await fixture.Store.WriteAsync(change switch
        {
            "leafMissing" => source with { Available = false },
            "parentChanged" => source with { SeriesExternalId = "unrelated-private-parent" },
            _ => source with { LibraryId = "unselected-private-library" }
        });
        var current = await resolutions.ReviewAsync(batch.Id, "viewer", default);
        Assert.IsFalse(current.CanApprove);
        Assert.IsFalse(current.CanExclude);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => resolutions.ApproveAsync(batch.Id, "viewer", before.Revision, before.Fingerprint, "admin", default));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => resolutions.ExcludeAsync(batch.Id, "viewer", before.Revision, before.Fingerprint, "Cannot rewrite a changed frozen selection", "admin", default));
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<NoticeRecipientAcknowledgement>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<CleanupBatch>()).Single().NoticeExclusions.Length);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    private static async Task<(CleanupBatch Batch, TvBrowseSeed Seed)> PrepareAsync(TestFixture fixture, ManualTimeProvider clock, CleanupScopeKind kind)
    {
        var seed = await TvBrowseFixture.SeedAsync(fixture, 2, 3, unknown: false);
        var key = kind == CleanupScopeKind.WholeTitle ? seed.Roots[0] : CleanupScopes.Key(seed.Roots[0], 0, kind == CleanupScopeKind.Episode ? 1 : null);
        var scope = CleanupScopes.Resolve(await fixture.Catalog.ReadCatalogAsync(), key, ["plex:tv"]);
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
        var person = new Person
        {
            Id = "viewer",
            Name = "Synthetic TV viewer",
            Email = "tv@example.test",
            ReportEnabled = true,
            LibraryAccessConfirmed = true,
            AllowedLibraryIds = ["plex:tv"]
        };
        var batch = new CleanupBatch
        {
            Id = "tv-held-notice",
            Revision = 1,
            Status = BatchStatus.Notices,
            NoticesStartedAt = clock.Now,
            NoticeDays = 2,
            NoticeRecipientIds = [person.Id],
            Targets = [target],
            Policy = new() { IncludeNeverPlayed = true }
        };
        await fixture.Store.CommitAsync([ModelJson.Change(person), ModelJson.Change(batch), ModelJson.Change(new AppSettings { Smtp = new() { Host = "smtp.example.test" } })]);
        clock.Now = clock.Now.AddSeconds(1);
        // Fresh access is sufficient for a first send. A changed mailbox while the message
        // is being rendered produces a real, unattempted hold for the approval workflow.
        fixture.Renderer.BeforeRender = () => fixture.Store.WriteAsync(person with { Email = "updated-tv@example.test" });
        var result = await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        fixture.Renderer.BeforeRender = null;
        Assert.AreEqual(0, result.Queued);
        Assert.AreEqual(1, result.HeldReview);
        return (batch, seed);
    }
}
