using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class NoticeExclusionTests
{
    [TestMethod]
    public async Task HistoricalSystemMarkerWithoutProviderAccountProofRemainsReviewBlocking()
    {
        await using var fixture = new TestFixture();
        var batch = await PrepareAsync(fixture, NoticeExclusionReason.SystemIdentity);
        var person = (await fixture.Store.ReadAsync<Person>("excluded"))!;
        await fixture.Store.WriteAsync(person with { IsSystemIdentity = true });
        await fixture.Store.DeleteAsync<ExternalUser>("system-account");
        var result = await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        Assert.AreEqual(1, result.Queued);
        Assert.AreEqual(1, result.HeldReview + result.HeldBlocked);
        var held = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single(delivery => delivery.PersonId == "excluded");
        Assert.AreEqual(DeliveryStatus.ReviewRequired, held.Status);
        Assert.AreEqual(0, held.SmtpAttemptCount);
        Assert.IsNull(held.PublicNoticeGrantId);
        Assert.AreEqual("", held.NoticeContentCiphertext);
        Assert.AreEqual(0, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.NoticeExclusions.Length);
        Assert.IsTrue((await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).All(grant => grant.PersonId == "first"));
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Length);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<PublicNoticeItem>()).Length);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [DataTestMethod]
    [DataRow("email")]
    [DataRow("opt-out")]
    public async Task PreferencesChangingDuringRenderingHoldOnlyThatEnvelopeAndRetainIndependentExclusion(string change)
    {
        await using var fixture = new TestFixture();
        var batch = await PrepareAsync(fixture, NoticeExclusionReason.MissingEmail);
        fixture.Renderer.BeforeRender = async () =>
        {
            var person = (await fixture.Store.ReadAsync<Person>("first"))!;
            await fixture.Store.WriteAsync(change == "email" ? person with { Email = "changed@example.test" } : person with { ReportEnabled = false });
        };
        var result = await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        Assert.AreEqual(0, result.Queued);
        Assert.AreEqual(1, result.HeldReview + result.HeldBlocked);
        Assert.AreEqual(1, result.ExcludedMissingEmail);
        var held = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single(delivery => delivery.PersonId == "first");
        Assert.AreEqual(DeliveryStatus.ReviewRequired, held.Status);
        Assert.AreEqual(0, held.SmtpAttemptCount);
        Assert.IsNull(held.PublicNoticeGrantId);
        Assert.AreEqual("", held.NoticeContentCiphertext);
        Assert.AreEqual(2, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Length);
        Assert.AreEqual(1, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.NoticeExclusions.Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<PublicNoticeItem>()).Length);
    }

    [TestMethod]
    public async Task RestoredRealIdentityReblocksAnEarlierSystemExclusionWithoutChangingItsHistory()
    {
        await using var fixture = new TestFixture();
        var batch = await PrepareAsync(fixture, NoticeExclusionReason.SystemIdentity);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        await fixture.Store.WriteAsync(new ExternalUser { Id = "restored-real", ConnectionId = "plex", ExternalId = "8", PersonId = "excluded", Name = "Human" });
        var originalLedger = (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.NoticeExclusions;
        var repeat = await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        Assert.AreEqual(0, repeat.Queued);
        CollectionAssert.AreEqual(originalLedger, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.NoticeExclusions);
        await fixture.Reports.SendQueuedAsync(default);
        Assert.AreEqual(BatchStatus.Notices, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.Status);
        Assert.AreEqual(DeliveryStatus.Excluded, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single(delivery => delivery.PersonId == "excluded").Status);
        Assert.AreEqual(1, fixture.Sender.Calls);
    }

    [TestMethod]
    public async Task ExclusionItselfDurablyRevokesItsCapabilityWithoutPreferenceChanges()
    {
        await using var fixture = new TestFixture(applicationUrl: "https://local.test");
        var batch = await PrepareAsync(fixture, NoticeExclusionReason.MissingEmail);
        var person = (await fixture.Store.ReadAsync<Person>("excluded"))!;
        var report = ReportService.Build(batch, person, await fixture.Catalog.ReadAsync());
        var issue = fixture.PublicNotices.Issue(batch, person, report);
        var delivery = new ReportDelivery
        {
            Id = Identity.For(batch.Id, batch.Revision.ToString(), person.Id),
            BatchId = batch.Id,
            BatchRevision = batch.Revision,
            PersonId = person.Id,
            Status = DeliveryStatus.Queued,
            SmtpAttemptCount = 0,
            PublicNoticeGrantId = issue.Grant.Id
        };
        await fixture.Store.CommitAsync([ModelJson.Change(issue.Grant), .. issue.Items.Select(ModelJson.Change), ModelJson.Change(delivery)]);
        Assert.IsNotNull(await fixture.PublicNotices.AccessAsync(issue.Token, default));
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        Assert.IsNull(await fixture.PublicNotices.AccessAsync(issue.Token, default));
        await fixture.Store.WriteAsync(issue.Grant);
        Assert.IsNull(await fixture.PublicNotices.AccessAsync(issue.Token, default));
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [DataTestMethod]
    [DataRow(NoticeExclusionReason.SystemIdentity)]
    [DataRow(NoticeExclusionReason.MissingEmail)]
    public async Task ExplicitSendExcludesUnattemptedRecipientsWithoutFabricatingAcceptance(NoticeExclusionReason reason)
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        var batch = await PrepareAsync(fixture, reason);
        var result = await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        Assert.AreEqual(1, result.Queued);
        Assert.AreEqual(1, result.ExcludedSystem + result.ExcludedMissingEmail);
        var deliveries = await fixture.Store.ReadAllAsync<ReportDelivery>();
        Assert.AreEqual(2, deliveries.Length);
        var excluded = deliveries.Single(delivery => delivery.PersonId == "excluded");
        Assert.AreEqual(DeliveryStatus.Excluded, excluded.Status);
        Assert.AreEqual(reason, excluded.ExclusionReason);
        Assert.AreEqual(0, excluded.SmtpAttemptCount);
        Assert.IsNull(excluded.SmtpAttemptedAt);
        Assert.IsNull(excluded.SentAt);
        var persisted = (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        CollectionAssert.AreEqual(batch.NoticeRecipientIds, persisted.NoticeRecipientIds);
        Assert.AreEqual(batch.Revision, persisted.Revision);
        Assert.AreEqual(1, persisted.NoticeExclusions.Length);
        var audits = (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "notice.recipient.excluded");
        var repeat = await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        Assert.AreEqual(0, repeat.Queued);
        Assert.AreEqual(1, repeat.AlreadyPrepared);
        Assert.AreEqual(audits, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "notice.recipient.excluded"));
        await fixture.Reports.SendQueuedAsync(default);
        Assert.AreEqual(1, fixture.Sender.Calls);
        var accepted = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single(delivery => delivery.Status == DeliveryStatus.Accepted);
        Assert.AreEqual(1, accepted.SmtpAttemptCount);
        Assert.AreEqual(clock.Now, accepted.SmtpAttemptedAt);
        persisted = (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        Assert.AreEqual(BatchStatus.Waiting, persisted.Status);
        Assert.AreEqual(clock.Now.AddDays(batch.NoticeDays), persisted.DeleteAfter);
        Assert.IsNull(persisted.ExecutionConfirmedAt);
        Assert.AreEqual(DeliveryStatus.Excluded, (await fixture.Store.ReadAsync<ReportDelivery>(excluded.Id))!.Status);
    }

    [TestMethod]
    public async Task AllExcludedRequiresExplicitReviewAndNeverAutomaticallyStartsWaiting()
    {
        await using var fixture = new TestFixture();
        var batch = await PrepareAsync(fixture, NoticeExclusionReason.SystemIdentity);
        batch.NoticeRecipientIds = ["excluded"];
        await fixture.Store.WriteAsync(batch);
        var result = await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        Assert.IsTrue(result.ReviewRequired);
        Assert.AreEqual(0, result.Queued);
        await fixture.Reports.SendQueuedAsync(default);
        await fixture.Lifecycle.ProcessAsync(default);
        var unchanged = (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        Assert.AreEqual(BatchStatus.Notices, unchanged.Status);
        Assert.IsNull(unchanged.NoticesCompletedAt);
        Assert.IsNull(unchanged.DeleteAfter);
        Assert.IsNull(unchanged.ExecutionConfirmedAt);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [DataTestMethod]
    [DataRow(DeliveryStatus.Accepted, 0, false)]
    [DataRow(DeliveryStatus.Sending, 0, false)]
    [DataRow(DeliveryStatus.Uncertain, 0, false)]
    [DataRow(DeliveryStatus.Queued, 1, true)]
    [DataRow(DeliveryStatus.Failed, 1, true)]
    [DataRow(DeliveryStatus.Queued, -1, false)]
    [DataRow(DeliveryStatus.Queued, 0, true)]
    public async Task PriorClaimOrUnknownOutboxEvidenceCannotBecomeAnExclusion(DeliveryStatus status, int attempts, bool attemptedAt)
    {
        await using var fixture = new TestFixture();
        var batch = await PrepareAsync(fixture, NoticeExclusionReason.SystemIdentity);
        var original = new ReportDelivery
        {
            Id = Identity.For(batch.Id, batch.Revision.ToString(), "excluded"),
            BatchId = batch.Id,
            BatchRevision = batch.Revision,
            PersonId = "excluded",
            Status = status,
            SmtpAttemptCount = attempts < 0 ? null : attempts,
            SmtpAttemptedAt = attemptedAt ? fixture.Now : null,
            SentAt = status == DeliveryStatus.Accepted ? fixture.Now : null
        };
        await fixture.Store.WriteAsync(original);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Reports.QueueAsync(batch.Id, "admin", default));
        Assert.AreEqual(status, (await fixture.Store.ReadAsync<ReportDelivery>(original.Id))!.Status);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.NoticeExclusions.Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<PublicNoticeItem>()).Length);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [TestMethod]
    public async Task MixedRealProfileIsNotASystemExclusionAndPrivacyChangesStillBlock()
    {
        await using var fixture = new TestFixture();
        var batch = await PrepareAsync(fixture, NoticeExclusionReason.SystemIdentity);
        await fixture.Store.WriteAsync(new ExternalUser { Id = "real-account", ConnectionId = "plex", ExternalId = "7", PersonId = "excluded", Name = "Real viewer" });
        var result = await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        Assert.AreEqual(2, result.Queued);
        Assert.AreEqual(0, result.ExcludedSystem + result.ExcludedMissingEmail);
        var person = (await fixture.Store.ReadAsync<Person>("excluded"))!;
        var originalMail = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Select(ModelJson.Change).ToArray();
        await fixture.Store.WriteAsync(person with { LibraryAccessInvalidatedAt = fixture.Now.AddSeconds(1), Email = null });
        var repeat = await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        Assert.AreEqual(0, repeat.Queued);
        CollectionAssert.AreEqual(originalMail, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Select(ModelJson.Change).ToArray());
        Assert.AreEqual(0, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.NoticeExclusions.Length);
    }

    [TestMethod]
    public async Task ExclusionsAndValidOutboxRollBackTogetherWhenCommitFails()
    {
        await using var fixture = new TestFixture();
        var batch = await PrepareAsync(fixture, NoticeExclusionReason.MissingEmail);
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "CREATE TRIGGER reject_exclusion BEFORE INSERT ON documents WHEN new.type='ReportDelivery' AND json_extract(new.json,'$.status')='excluded' BEGIN SELECT RAISE(ABORT,'synthetic exclusion rollback'); END";
        await command.ExecuteNonQueryAsync();
        var failure = await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Reports.QueueAsync(batch.Id, "admin", default));
        Assert.AreEqual(409, failure.StatusCode);
        Assert.IsInstanceOfType<SqliteException>(failure.InnerException);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.NoticeExclusions.Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<PublicNoticeItem>()).Length);
        Assert.IsFalse((await fixture.Store.ReadAllAsync<AuditEntry>()).Any(entry => entry.Action == "notice.recipient.excluded"));
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CancellationAndRevisionChangesBeforeCommitCannotPartiallyExclude(bool revisionChange)
    {
        await using var fixture = new TestFixture();
        var batch = await PrepareAsync(fixture, NoticeExclusionReason.MissingEmail);
        fixture.Renderer.BeforeRender = async () =>
        {
            if (revisionChange)
            {
                await fixture.Store.WriteAsync(batch with { Revision = batch.Revision + 1 });
            }
            else
            {
                await fixture.Workflow.CancelAsync(batch.Id, "admin", default);
            }
        };
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Reports.QueueAsync(batch.Id, "admin", default));
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.NoticeExclusions.Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<PublicNoticeItem>()).Length);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [TestMethod]
    public async Task ExcludingAnUnattemptedQueuedNoticeRevokesOnlyItsCapabilityAndNeverRevivesIt()
    {
        await using var fixture = new TestFixture(applicationUrl: "https://local.test", emailItemLimit: 1);
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 2);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var deliveries = await fixture.Store.ReadAllAsync<ReportDelivery>();
        var first = deliveries.Single(delivery => delivery.PersonId == "first");
        var firstToken = PublicNoticeTestPlan.Token(fixture, first);
        var secondToken = PublicNoticeTestPlan.Token(fixture, deliveries.Single(delivery => delivery.PersonId == "second"));
        var person = (await fixture.Store.ReadAsync<Person>("first"))!;
        await fixture.Store.WriteAsync(person with { Email = null });
        var result = await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        Assert.AreEqual(1, result.ExcludedMissingEmail);
        Assert.IsNull(await fixture.PublicNotices.AccessAsync(firstToken, default));
        Assert.IsNotNull(await fixture.PublicNotices.AccessAsync(secondToken, default));
        Assert.AreEqual(first.NoticeContentCiphertext, (await fixture.Store.ReadAsync<ReportDelivery>(first.Id))!.NoticeContentCiphertext);
        await fixture.Store.WriteAsync(person);
        Assert.IsNull(await fixture.PublicNotices.AccessAsync(firstToken, default));
        var repeat = await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        Assert.AreEqual(0, repeat.Queued);
        Assert.AreEqual(first.NoticeContentCiphertext, (await fixture.Store.ReadAsync<ReportDelivery>(first.Id))!.NoticeContentCiphertext);
        Assert.AreEqual(2, (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Length);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    private static async Task<CleanupBatch> PrepareAsync(TestFixture fixture, NoticeExclusionReason reason)
    {
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1, days: 2, secondRecipient: false);
        await fixture.Store.WriteAsync(new Person { Id = "excluded", Name = "Renamed local profile", Email = reason == NoticeExclusionReason.MissingEmail ? null : "system@example.test", ReportEnabled = true, LibraryAccessConfirmed = true, AllowedLibraryIds = ["plex:movies"] });
        if (reason == NoticeExclusionReason.SystemIdentity)
        {
            await fixture.Store.WriteAsync(fixture.Connection("tautulli", ProviderKind.Tautulli));
            await fixture.Store.WriteAsync(new ExternalUser { Id = "system-account", ConnectionId = "tautulli", ExternalId = "0", PersonId = "excluded", Name = "Renamed local" });
        }
        batch.NoticeRecipientIds = ["first", "excluded"];
        await fixture.Store.WriteAsync(batch);
        return batch;
    }
}
