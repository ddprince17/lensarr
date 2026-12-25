using DavidHome.Lensarr.Models;
using MimeKit;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Notifications.Email;
using DavidHome.Lensarr.Operations;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Claims;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class CleanupWorkflowTests
{
    private static async Task<CleanupBatch> DraftAsync(TestFixture fixture, int count = 1, bool unmonitor = false)
    {
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex") with { UnmonitorBeforeDelete = unmonitor });
        if (unmonitor)
        {
            await fixture.Store.WriteAsync(fixture.Connection("radarr", ProviderKind.Radarr) with { MediaServerConnectionId = "plex" });
        }
        var items = Enumerable.Range(1, count).Select(index => fixture.Movie("plex", index.ToString(), index.ToString()) with
        {
            Title = "Review title " + index,
            Files = [new("/movies/title-" + index + "/movie.mkv", 1000)]
        }).ToArray();
        await fixture.SeedAsync(items);
        fixture.Plex.Snapshot = new ConnectorSnapshot { CatalogComplete = true, Items = [.. items] };
        fixture.Plex.Verified = items;
        var keys = (await fixture.Catalog.ReadAsync()).Titles.Select(title => title.Key).ToArray();
        return await fixture.Cleanup.CreateAsync("Workflow test", new CleanupPolicy { IncludeNeverPlayed = true }, keys, "admin", default);
    }

    private static async Task<CleanupBatch> ReadyAsync(TestFixture fixture, int count = 1, bool unmonitor = false)
    {
        var batch = await DraftAsync(fixture, count, unmonitor);
        await fixture.Workflow.StartNoticesAsync(batch.Id, "admin", default, 0);
        await fixture.Workflow.ConfirmNoticesAsync(batch.Id, "admin", default);
        await fixture.Lifecycle.ProcessAsync(default);
        return await fixture.Cleanup.RequiredAsync(batch.Id, default);
    }

    [TestMethod]
    public async Task PreparationRejectsStaleRevisionAndRollsBackOnAuditFailure()
    {
        await using var fixture = new TestFixture();
        var draft = await DraftAsync(fixture);
        await Assert.ThrowsExceptionAsync<ReportingException>(() =>
            fixture.Workflow.StartNoticesAsync(draft.Id, "admin", default, expectedRevision: draft.Revision + 1));
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TRIGGER fail_preparation_audit BEFORE INSERT ON documents
            WHEN NEW.type='AuditEntry' AND json_extract(NEW.json,'$.action')='batch.notices.prepared'
            BEGIN SELECT RAISE(ABORT,'simulated audit failure'); END;
            """;
        await command.ExecuteNonQueryAsync();
        await Assert.ThrowsExceptionAsync<Microsoft.Data.Sqlite.SqliteException>(() =>
            fixture.Workflow.StartNoticesAsync(draft.Id, "admin", default, expectedRevision: draft.Revision));
        var unchanged = await fixture.Cleanup.RequiredAsync(draft.Id, default);
        Assert.AreEqual(BatchStatus.Draft, unchanged.Status);
        Assert.IsNull(unchanged.NoticesStartedAt);
        Assert.IsNull(unchanged.DeleteAfter);
        command.CommandText = "DROP TRIGGER fail_preparation_audit";
        await command.ExecuteNonQueryAsync();
        await fixture.Workflow.StartNoticesAsync(draft.Id, "admin", default, expectedRevision: draft.Revision);
        await Assert.ThrowsExceptionAsync<ReportingException>(() =>
            fixture.Workflow.StartNoticesAsync(draft.Id, "admin", default, expectedRevision: draft.Revision));
        var audits = await fixture.Store.ReadAllAsync<AuditEntry>();
        Assert.AreEqual(1, audits.Count(entry => entry.Action == "batch.notices.prepared" && entry.Detail == draft.Id));
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [TestMethod]
    public async Task NoticePreparationCannotAuthorizeDeletionAndDeadlineStartsAtCompletion()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        var draft = await DraftAsync(fixture);
        await fixture.Store.WriteAsync(new AppSettings { NoticeDays = 7 });
        var notices = await fixture.Workflow.StartNoticesAsync(draft.Id, "admin", default, 3);
        Assert.AreEqual(BatchStatus.Notices, notices.Status);
        Assert.IsNull(notices.DeleteAfter);
        Assert.IsNull(notices.ExecutionConfirmedAt);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Cleanup.ExecuteAsync(draft.Id, "admin", default));
        clock.Now = clock.Now.AddHours(8);
        var waiting = await fixture.Workflow.ConfirmNoticesAsync(draft.Id, "admin", default);
        Assert.AreEqual(clock.Now.AddDays(3), waiting.DeleteAfter);
        await fixture.Store.WriteAsync(new AppSettings { NoticeDays = 0 });
        clock.Now = waiting.DeleteAfter!.Value.AddTicks(-1);
        await fixture.Lifecycle.ProcessAsync(default);
        Assert.AreEqual(BatchStatus.Waiting, (await fixture.Cleanup.RequiredAsync(draft.Id, default)).Status);
        clock.Now = clock.Now.AddTicks(1);
        await fixture.Lifecycle.ProcessAsync(default);
        await fixture.Lifecycle.ProcessAsync(default);
        var ready = await fixture.Cleanup.RequiredAsync(draft.Id, default);
        Assert.AreEqual(BatchStatus.Ready, ready.Status);
        Assert.AreEqual(clock.Now, ready.ReadyAt);
        Assert.AreEqual(1, (await fixture.Listings.CleanupCountsAsync()).Ready);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "batch.ready-for-review"));
        Assert.AreEqual(0, fixture.Plex.Deletes);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [DataTestMethod]
    [DataRow(-1)]
    [DataRow(366)]
    public async Task InvalidPerPlanWaitDoesNotAdvanceTheDraft(int days)
    {
        await using var fixture = new TestFixture();
        var draft = await DraftAsync(fixture);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Workflow.StartNoticesAsync(draft.Id, "admin", default, days));
        Assert.AreEqual(BatchStatus.Draft, (await fixture.Cleanup.RequiredAsync(draft.Id, default)).Status);
    }

    [TestMethod]
    public async Task MissingRecipientsOrSmtpCannotImplicitlyCompleteNoticeObligations()
    {
        await using var fixture = new TestFixture();
        var draft = await DraftAsync(fixture);
        await fixture.Workflow.StartNoticesAsync(draft.Id, "admin", default, 0);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Reports.QueueAsync(draft.Id, "admin", default));
        await fixture.Lifecycle.ProcessAsync(default);
        var plan = await fixture.Cleanup.RequiredAsync(draft.Id, default);
        Assert.AreEqual(BatchStatus.Notices, plan.Status);
        Assert.IsNull(plan.NoticesCompletedAt);
        Assert.IsNull(plan.DeleteAfter);
        await fixture.Workflow.ConfirmNoticesAsync(draft.Id, "admin", default);
        await fixture.Lifecycle.ProcessAsync(default);
        Assert.AreEqual(BatchStatus.Ready, (await fixture.Cleanup.RequiredAsync(draft.Id, default)).Status);
        Assert.AreEqual(0, fixture.Plex.Deletes);
    }

    [TestMethod]
    public async Task ExplicitReadinessRecipientUsesSeparateIdempotentEmailOutbox()
    {
        await using var fixture = new TestFixture();
        var draft = await DraftAsync(fixture);
        await fixture.Store.WriteAsync(new AppSettings { Smtp = new SmtpSettings { Host = "smtp.example.test" } });
        await fixture.Workflow.StartNoticesAsync(draft.Id, "admin", default, 0, "administrator@example.test", notifyByEmail: true);
        await fixture.Workflow.ConfirmNoticesAsync(draft.Id, "admin", default);
        await fixture.Lifecycle.ProcessAsync(default);
        await fixture.Lifecycle.RecoverAsync(default);
        await fixture.Lifecycle.ProcessAsync(default);
        Assert.AreEqual(1, fixture.Sender.Calls);
        Assert.AreEqual("administrator@example.test", fixture.Sender.Delivery!.Recipient);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Length);
        Assert.AreEqual(DeliveryStatus.Accepted, (await fixture.Store.ReadAsync<CleanupReadyNotification>(CleanupReadyNotification.ForPlan(draft)))!.Status);
        StringAssert.Contains(fixture.Sender.Delivery.Html, "No deletion will start");
        await fixture.Workflow.CancelAsync(draft.Id, "admin", default);
        await fixture.Lifecycle.ProcessAsync(default);
        Assert.AreEqual(0, (await fixture.Listings.CleanupCountsAsync()).Ready);
        Assert.AreEqual(1, fixture.Sender.Calls);
    }

    [TestMethod]
    public async Task UncertainReadinessEmailNeedsExplicitRetryAndNeverBlocksTheReadyQueue()
    {
        await using var fixture = new TestFixture();
        var draft = await DraftAsync(fixture);
        await fixture.Store.WriteAsync(new AppSettings { Smtp = new SmtpSettings { Host = "smtp.example.test" } });
        await fixture.Workflow.StartNoticesAsync(draft.Id, "admin", default, 0, "admin@example.test", notifyByEmail: true);
        await fixture.Workflow.ConfirmNoticesAsync(draft.Id, "admin", default);
        fixture.Sender.Fail = true;
        await fixture.Lifecycle.ProcessAsync(default);
        await fixture.Lifecycle.ProcessAsync(default);
        Assert.AreEqual(1, fixture.Sender.Calls);
        Assert.AreEqual(1, (await fixture.Listings.CleanupCountsAsync()).Ready);
        Assert.AreEqual(DeliveryStatus.Uncertain, (await fixture.Store.ReadAsync<CleanupReadyNotification>(CleanupReadyNotification.ForPlan(draft)))!.Status);
        fixture.Sender.Fail = false;
        await fixture.Lifecycle.RetryAsync(draft.Id, default);
        await fixture.Lifecycle.ProcessAsync(default);
        Assert.AreEqual(2, fixture.Sender.Calls);
    }

    [DataTestMethod]
    [DataRow(BatchStatus.Draft)]
    [DataRow(BatchStatus.Notices)]
    [DataRow(BatchStatus.Waiting)]
    [DataRow(BatchStatus.Ready)]
    [DataRow(BatchStatus.Queued)]
    public async Task CancellationIsDurableInEveryPreExecutionStageAndImmediatelyLeavesActive(BatchStatus stage)
    {
        await using var fixture = new TestFixture();
        var batch = await DraftAsync(fixture);
        if (stage != BatchStatus.Draft)
        {
            await fixture.Workflow.StartNoticesAsync(batch.Id, "admin", default, stage == BatchStatus.Waiting ? 7 : 0);
        }
        if (stage is BatchStatus.Waiting or BatchStatus.Ready or BatchStatus.Queued)
        {
            await fixture.Workflow.ConfirmNoticesAsync(batch.Id, "admin", default);
        }
        if (stage is BatchStatus.Ready or BatchStatus.Queued)
        {
            await fixture.Lifecycle.ProcessAsync(default);
        }
        if (stage == BatchStatus.Queued)
        {
            await fixture.PrepareExecutionAsync(batch.Id);
        }
        var stale = (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        using (await fixture.Gate.EnterAsync())
        {
            var cancellation = await fixture.Workflow.CancelAsync(batch.Id, "admin", default).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.AreEqual(BatchStatus.Cancelled, cancellation.Status);
            await fixture.Store.WriteAsync(stale);
            Assert.AreEqual(0, (await fixture.Listings.ReadAsync<CleanupBatch>(new() { Activity = "active" })).Items.Length);
            Assert.AreEqual(1, (await fixture.Listings.ReadAsync<CleanupBatch>(new() { Activity = "history" })).Items.Length);
            Assert.AreEqual(1, (await fixture.Listings.CleanupCountsAsync()).Cancelled);
        }
        await fixture.Cleanup.RecoverAsync(default);
        await fixture.Lifecycle.ProcessAsync(default);
        Assert.AreEqual(BatchStatus.Cancelled, (await fixture.Cleanup.RequiredAsync(batch.Id, default)).Status);
        Assert.AreEqual(0, fixture.Plex.Deletes);
    }

    [TestMethod]
    public async Task CancellationDuringSmtpPreservesTheClaimedSendAndSuppressesRemainingNotices()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(new AppSettings { Smtp = new SmtpSettings { Host = "smtp.example.test" } });
        var recipients = new[] { "one", "two" }.Select(id => new Person
        {
            Id = id,
            Name = id,
            Email = id + "@example.test",
            ReportEnabled = true,
            LibraryAccessConfirmed = true,
            AllowedLibraryIds = ["*"]
        }).ToArray();
        await fixture.Store.WriteManyAsync(recipients);
        await fixture.Store.WriteAsync(new CleanupBatch { Id = "mail", Revision = 2, Status = BatchStatus.Notices, NoticesStartedAt = fixture.Now, NoticeRecipientIds = ["one", "two"] });
        await fixture.Store.WriteManyAsync(recipients.Select(person => new ReportDelivery
        {
            Id = person.Id,
            BatchId = "mail",
            BatchRevision = 2,
            PersonId = person.Id,
            Recipient = person.Email!,
            NoticePreferenceFingerprint = NoticeTokens.Preferences(person),
            Status = DeliveryStatus.Queued,
            SmtpAttemptCount = 0,
            NoticeContentCiphertext = fixture.NoticeProtection.ProtectMail(new("Prepared notice", "Prepared notice", null))
        }));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Sender.Send = async _ =>
        {
            entered.SetResult();
            await release.Task;
        };
        var sending = fixture.Reports.SendQueuedAsync(default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await fixture.Workflow.CancelAsync("mail", "admin", default).WaitAsync(TimeSpan.FromSeconds(2));
        release.SetResult();
        await sending;
        var deliveries = await fixture.Store.ReadAllAsync<ReportDelivery>();
        Assert.AreEqual(1, fixture.Sender.Calls);
        Assert.AreEqual(1, deliveries.Count(delivery => delivery.Status == DeliveryStatus.Accepted));
        Assert.AreEqual(1, deliveries.Count(delivery => delivery.Status == DeliveryStatus.Cancelled));
        Assert.IsNull((await fixture.Store.ReadAsync<CleanupBatch>("mail"))!.NoticesCompletedAt);
    }

    [TestMethod]
    public async Task CancellationDuringUnmonitorStopsDeletionAndRetainsTheKnownMonitoringChange()
    {
        await using var fixture = new TestFixture();
        var batch = await ReadyAsync(fixture, unmonitor: true);
        await fixture.PrepareExecutionAsync(batch.Id);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Radarr.Unmonitor = async _ =>
        {
            entered.SetResult();
            await release.Task;
        };
        var execution = fixture.Cleanup.ExecuteAsync(batch.Id, "admin", default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var during = (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.Targets.Single();
        Assert.AreEqual("uncertain", during.Actions[0].Status);
        Assert.AreEqual("unmonitor", during.Actions[0].Kind);
        Assert.AreEqual(0, (await fixture.Listings.CleanupCountsAsync()).Uncertain);
        var stopped = await fixture.Workflow.CancelAsync(batch.Id, "admin", default).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.AreEqual(BatchStatus.Executing, stopped.Status);
        release.SetResult();
        await execution;
        var finished = await fixture.Cleanup.RequiredAsync(batch.Id, default);
        Assert.AreEqual(BatchStatus.Cancelled, finished.Status);
        Assert.AreEqual("succeeded", finished.Targets.Single().Actions[0].Status);
        Assert.AreEqual("skipped", finished.Targets.Single().Actions[1].Status);
        Assert.AreEqual(1, fixture.Radarr.Unmonitors);
        Assert.AreEqual(0, fixture.Plex.Deletes);
    }

    [TestMethod]
    public async Task CancellationDuringFirstDeletionStopsRemainingTitlesAndNeverReplaysOnRestart()
    {
        await using var fixture = new TestFixture();
        var batch = await ReadyAsync(fixture, 2);
        await fixture.PrepareExecutionAsync(batch.Id);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Plex.Delete = async _ =>
        {
            entered.SetResult();
            await release.Task;
        };
        var execution = fixture.Cleanup.ExecuteAsync(batch.Id, "admin", default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await fixture.Workflow.CancelAsync(batch.Id, "admin", default).WaitAsync(TimeSpan.FromSeconds(2));
        release.SetResult();
        await execution;
        await fixture.Cleanup.RecoverAsync(default);
        var result = await fixture.Cleanup.RequiredAsync(batch.Id, default);
        Assert.AreEqual(BatchStatus.Cancelled, result.Status);
        Assert.AreEqual(1, result.Targets.Count(target => target.Status == TargetStatus.Deleted));
        Assert.AreEqual(1, result.Targets.Count(target => target.Status == TargetStatus.Skipped && target.AttemptedAt is null));
        Assert.AreEqual(1, fixture.Plex.Deletes);
    }

    [TestMethod]
    public async Task FinalReviewIsFreshOneUseAndBindsTheExactProviderDestinationAndOperations()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        var batch = await ReadyAsync(fixture);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Cleanup.ExecuteAsync(batch.Id, "admin", default));
        var review = await fixture.PrepareCleanupReviewAsync(batch.Id, default);
        var connection = (await fixture.Store.ReadAsync<Connection>("plex"))!;
        await fixture.Store.WriteAsync(connection with { BaseUrl = "http://different.example.test" });
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Workflow.QueueExecutionAsync(batch.Id, review.Id, "admin", default));
        await fixture.Store.WriteAsync(connection);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Workflow.QueueExecutionAsync(batch.Id, review.Id, "admin", default));
        review = await fixture.PrepareCleanupReviewAsync(batch.Id, default);
        await fixture.Workflow.QueueExecutionAsync(batch.Id, review.Id, "admin", default);
        await fixture.Workflow.ReleaseQueuedAsync(batch.Id, review.Id, default);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Workflow.QueueExecutionAsync(batch.Id, review.Id, "admin", default));
        var second = await fixture.PrepareCleanupReviewAsync(batch.Id, default);
        clock.Now = clock.Now.AddMinutes(16);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Workflow.QueueExecutionAsync(batch.Id, second.Id, "admin", default));
        Assert.AreEqual(0, fixture.Plex.Deletes);
    }

    [TestMethod]
    public async Task ChangedUnmonitorConfigurationAfterConfirmationIsNeverSilentlyApplied()
    {
        await using var fixture = new TestFixture();
        var batch = await ReadyAsync(fixture);
        await fixture.PrepareExecutionAsync(batch.Id);
        var connection = (await fixture.Store.ReadAsync<Connection>("plex"))!;
        await fixture.Store.WriteAsync(connection with { UnmonitorBeforeDelete = true });
        await fixture.Store.WriteAsync(fixture.Connection("radarr", ProviderKind.Radarr) with { MediaServerConnectionId = "plex" });
        await fixture.Cleanup.ExecuteAsync(batch.Id, "admin", default);
        Assert.AreEqual(0, fixture.Radarr.Unmonitors);
        Assert.AreEqual(0, fixture.Plex.Deletes);
        Assert.AreEqual(TargetStatus.Skipped, (await fixture.Cleanup.RequiredAsync(batch.Id, default)).Targets.Single().Status);
    }

    [TestMethod]
    public async Task QueuedExecutionLosesAuthorizationOnRestartAndRequiresAnotherReview()
    {
        await using var fixture = new TestFixture();
        var batch = await ReadyAsync(fixture);
        await fixture.PrepareExecutionAsync(batch.Id);
        await fixture.Cleanup.RecoverAsync(default);
        var recovered = await fixture.Cleanup.RequiredAsync(batch.Id, default);
        Assert.AreEqual(BatchStatus.Ready, recovered.Status);
        Assert.IsNull(recovered.ExecutionReviewId);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Cleanup.ExecuteAsync(batch.Id, "admin", default));
        Assert.AreEqual(0, fixture.Plex.Deletes);
    }

    [TestMethod]
    public async Task HistoryFilteringAndCountsAreServerSideAndCursorScopesCannotBeReused()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync(Enumerable.Range(0, 65).Select(index => new CleanupBatch
        {
            Id = index.ToString(),
            Name = "Plan " + index,
            Revision = 1,
            CreatedAt = fixture.Now.AddMinutes(-index),
            Status = index % 3 == 0 ? BatchStatus.Cancelled : index % 3 == 1 ? BatchStatus.Completed : BatchStatus.Ready
        }));
        var first = await fixture.Listings.ReadAsync<CleanupBatch>(new() { Activity = "history", PageSize = 12 });
        Assert.AreEqual(12, first.Items.Length);
        Assert.IsTrue(first.Items.All(batch => batch.Status is BatchStatus.Completed or BatchStatus.Cancelled));
        Assert.IsTrue(first.HasMore);
        var second = await fixture.Listings.ReadAsync<CleanupBatch>(new() { Activity = "history", PageSize = 12, Cursor = first.NextCursor });
        Assert.AreEqual(0, first.Items.Select(batch => batch.Id).Intersect(second.Items.Select(batch => batch.Id)).Count());
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Listings.ReadAsync<CleanupBatch>(new() { Activity = "active", PageSize = 12, Cursor = first.NextCursor }));
        var active = await fixture.Listings.ReadAsync<CleanupBatch>(new() { Activity = "active", PageSize = 12 });
        var activeNext = await fixture.Listings.ReadAsync<CleanupBatch>(new() { Activity = "active", PageSize = 12, Cursor = active.NextCursor });
        Assert.AreEqual(21, active.Items.Length + activeNext.Items.Length);
        Assert.IsTrue(active.Items.Concat(activeNext.Items).All(batch => batch.Status == BatchStatus.Ready));
        var searched = await fixture.Listings.ReadAsync<CleanupBatch>(new() { Activity = "active", PageSize = 1, Search = "Plan 2" });
        Assert.IsTrue(searched.Items.Length <= 1);
        var counts = await fixture.Listings.CleanupCountsAsync();
        Assert.AreEqual(65, counts.Active + counts.History);
        Assert.AreEqual(21, counts.Ready);
    }

    [TestMethod]
    public async Task CancellationDuringRefreshPreventsTheFirstProviderMutation()
    {
        await using var fixture = new TestFixture();
        var batch = await ReadyAsync(fixture);
        await fixture.PrepareExecutionAsync(batch.Id);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Plex.Probe = async (connection, _) =>
        {
            entered.SetResult();
            await release.Task;
            return new ProbeResult(connection.ServerIdentity!, "1", [], []);
        };
        var execution = fixture.Cleanup.ExecuteAsync(batch.Id, "admin", default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await fixture.Workflow.CancelAsync(batch.Id, "admin", default).WaitAsync(TimeSpan.FromSeconds(2));
        release.SetResult();
        await execution.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(0, fixture.Plex.Deletes);
        Assert.AreEqual(BatchStatus.Cancelled, (await fixture.Cleanup.RequiredAsync(batch.Id, default)).Status);
    }

    [TestMethod]
    public async Task CancellationWinningTheClaimCoordinatorSuppressesExecution()
    {
        await using var fixture = new TestFixture();
        var batch = await ReadyAsync(fixture);
        await fixture.PrepareExecutionAsync(batch.Id);
        var claim = await fixture.Coordinator.EnterAsync(batch.Id, default);
        var cancellation = fixture.Workflow.CancelAsync(batch.Id, "admin", default);
        var execution = fixture.Cleanup.ExecuteAsync(batch.Id, "admin", default);
        claim.Dispose();
        await Task.WhenAll(cancellation, execution).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(0, fixture.Plex.Deletes);
        Assert.AreEqual(BatchStatus.Cancelled, (await fixture.Cleanup.RequiredAsync(batch.Id, default)).Status);
    }

    [TestMethod]
    public async Task UncertainUnmonitorOutcomeSurvivesCancellationAndNeedsIndependentVerification()
    {
        await using var fixture = new TestFixture();
        var batch = await ReadyAsync(fixture, unmonitor: true);
        await fixture.PrepareExecutionAsync(batch.Id);
        fixture.Radarr.Unmonitor = async _ =>
        {
            await fixture.Workflow.CancelAsync(batch.Id, "admin", default);
            throw new IOException("Unmonitor acknowledgement lost");
        };
        await fixture.Cleanup.ExecuteAsync(batch.Id, "admin", default);
        await fixture.Cleanup.RecoverAsync(default);
        var result = await fixture.Cleanup.RequiredAsync(batch.Id, default);
        Assert.AreEqual(BatchStatus.Cancelled, result.Status);
        Assert.AreEqual(TargetStatus.Uncertain, result.Targets.Single().Status);
        Assert.AreEqual("uncertain", result.Targets.Single().Actions[0].Status);
        Assert.AreEqual(1, (await fixture.Listings.CleanupCountsAsync()).Uncertain);
        Assert.AreEqual(1, (await fixture.Listings.ReadAsync<CleanupBatch>(new() { Activity = "issues" })).Items.Length);
        Assert.AreEqual(0, fixture.Plex.Deletes);
        await fixture.Cleanup.ResolveActionAsync(batch.Id, result.Targets.Single().ItemKey, 0, false, "admin", default);
        Assert.AreEqual(0, (await fixture.Listings.CleanupCountsAsync()).Uncertain);
        Assert.AreEqual(1, fixture.Radarr.Unmonitors);
    }

    [TestMethod]
    public async Task OnlyExactRevisionNoticeAcceptanceCanStartTheWaitAndRetriesAreExplicit()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1, days: 3);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var queued = await fixture.Store.ReadAllAsync<ReportDelivery>();
        var first = queued.Single(delivery => delivery.PersonId == "first");
        var second = queued.Single(delivery => delivery.PersonId == "second");
        await fixture.Store.WriteAsync(first with { Status = DeliveryStatus.Accepted, SentAt = clock.Now, SmtpAttemptCount = 1 });
        await fixture.Store.WriteAsync(first with { Id = "old-revision", BatchRevision = batch.Revision - 1, Status = DeliveryStatus.Accepted, SentAt = clock.Now.AddDays(20), SmtpAttemptCount = 1 });
        fixture.Sender.Send = _ => Task.FromException(new SmtpSubmissionException("Synthetic explicit permanent rejection", false, 550));
        await fixture.Reports.SendQueuedAsync(default);
        await fixture.Reports.SendQueuedAsync(default);
        Assert.AreEqual(1, fixture.Sender.Calls);
        Assert.AreEqual(DeliveryStatus.Failed, (await fixture.Store.ReadAsync<ReportDelivery>(second.Id))!.Status);
        Assert.IsNull((await fixture.Cleanup.RequiredAsync(batch.Id, default)).DeleteAfter);
        clock.Now = clock.Now.AddHours(1);
        fixture.Sender.Send = null;
        await fixture.Reports.RetryAsync(second.Id, "admin", default);
        await fixture.Reports.SendQueuedAsync(default);
        var waiting = await fixture.Cleanup.RequiredAsync(batch.Id, default);
        Assert.AreEqual(BatchStatus.Waiting, waiting.Status);
        Assert.AreEqual(clock.Now.AddDays(3), waiting.DeleteAfter);
        Assert.AreEqual(2, fixture.Sender.Calls);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Reports.RetryAsync(second.Id, "admin", default));
    }

    [TestMethod]
    public async Task QueueFullRestoresReadyButConsumesTheOldFinalReview()
    {
        await using var fixture = new TestFixture();
        var batch = await ReadyAsync(fixture);
        var review = await fixture.PrepareCleanupReviewAsync(batch.Id, default);
        using var services = new ServiceCollection().BuildServiceProvider();
        var startup = new StartupState(TimeProvider.System);
        startup.Finish("ready");
        using var operations = new BackgroundOperations(fixture.Store, services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<BackgroundOperations>.Instance, fixture.Diagnostics, startup, fixture.Clock);
        for (var index = 0; index < 8; index++)
        {
            operations.Enqueue((_, _) => Task.CompletedTask);
        }
        var controller = new DavidHome.Lensarr.Controllers.CleanupController(fixture.Store, operations, fixture.Cleanup, fixture.Queries, fixture.Listings, fixture.Workflow, fixture.Lifecycle, fixture.Ownership)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "admin")], "test")) } }
        };
        var failure = await Assert.ThrowsExceptionAsync<ReportingException>(() => controller.ExecuteAsync(batch.Id,
            new DavidHome.Lensarr.Api.CleanupExecutionInput(review.Id, "DELETE MEDIA"), default));
        Assert.AreEqual(429, failure.StatusCode);
        Assert.AreEqual(BatchStatus.Ready, (await fixture.Cleanup.RequiredAsync(batch.Id, default)).Status);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Workflow.QueueExecutionAsync(batch.Id, review.Id, "admin", default));
        Assert.AreEqual(0, fixture.Plex.Deletes);
    }

    [TestMethod]
    public async Task ReadinessEmailIsAcceptedByLocalSmtpAndKeepsOneDeterministicOutboxRecord()
    {
        await using var fixture = new TestFixture();
        var batch = await DraftAsync(fixture);
        using var certificate = SmtpTestCertificates.Create();
        await using var server = new SmtpTlsFixture(certificate, "starttls", NullLogger<SmtpTlsFixture>.Instance, fixture.Diagnostics);
        await fixture.Store.WriteAsync(new AppSettings
        {
            Smtp = new SmtpSettings
            {
                Host = "localhost",
                Port = server.Port,
                Security = "starttls",
                AllowSelfSignedCertificates = true,
                FromAddress = "sender@example.test"
            }
        });
        await fixture.Workflow.StartNoticesAsync(batch.Id, "admin", default, 0, "administrator@example.test", notifyByEmail: true);
        await fixture.Workflow.ConfirmNoticesAsync(batch.Id, "admin", default);
        var runtime = new ReportingRuntime(false) { SmtpDelivery = new() { MinimumIntervalSeconds = 0 } };
        var dispatch = new SmtpDispatchLease(fixture.Store, fixture.Clock, runtime.SmtpDelivery);
        var readiness = new ReadinessDeliveryService(fixture.Store, new SqliteReadinessOutbox(fixture.DatabasePath), fixture.Gate, fixture.Coordinator,
            new SmtpReportSender(new PlainSecrets(), fixture.Diagnostics, NullLogger<SmtpReportSender>.Instance), runtime, fixture.Clock, dispatch,
            new SmtpDispatchSession(dispatch, fixture.Clock, NullLogger<SmtpDispatchSession>.Instance, fixture.Diagnostics),
            NullLogger<ReadinessDeliveryService>.Instance, fixture.Diagnostics);
        var lifecycle = new CleanupLifecycleService(fixture.Store, fixture.Gate, fixture.Coordinator, fixture.Cleanup, fixture.Clock, readiness);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await lifecycle.ProcessAsync(timeout.Token);
        await lifecycle.ProcessAsync(timeout.Token);
        await server.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(server.Submitted);
        Assert.IsNull(server.Failure);
        var notifications = await fixture.Store.ReadAllAsync<CleanupReadyNotification>();
        Assert.AreEqual(1, notifications.Length);
        Assert.AreEqual(CleanupReadyNotification.ForPlan(batch), notifications.Single().Id);
        Assert.AreEqual(DeliveryStatus.Accepted, notifications.Single().Status);
        Assert.AreEqual("administrator@example.test", notifications.Single().Recipient);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Length);
        Assert.AreEqual(0, fixture.Plex.Deletes);
        using var messageStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(server.Message));
        var message = MimeMessage.Load(messageStream);
        StringAssert.Contains(message.HtmlBody, "max-width:680px");
        StringAssert.Contains(message.HtmlBody, "#315c4b");
        StringAssert.Contains(message.HtmlBody, "Cleanup ready for review");
        StringAssert.Contains(message.TextBody, "Sign in to Lensarr to review the current titles and operations.");
        StringAssert.Contains(message.TextBody, "No deletion will start until you explicitly confirm it.");
    }

    [TestMethod]
    public async Task ReviewAndExecutionOnlyReadSelectedFamiliesAndLeaveImportCheckpointsAlone()
    {
        await using var fixture = new TestFixture();
        var plan = await ReadyAsync(fixture, 2);
        var server = (await fixture.Store.ReadAsync<Connection>("plex"))!;
        await fixture.Store.WriteAsync(fixture.Connection("other", ProviderKind.Jellyfin));
        fixture.Jellyfin.Probe = (_, _) => throw new InvalidOperationException("Unrelated server was contacted.");
        fixture.Jellyfin.ReadFailure = fixture.Plex.ReadFailure = new InvalidOperationException("A full import was attempted.");
        var probes = 0;
        fixture.Plex.Probe = (connection, _) =>
        {
            probes++;
            return Task.FromResult(new ProbeResult(connection.ServerIdentity!, "1", [], []));
        };
        var store = new FaultingReportingStore(fixture.Store)
        {
            ForbiddenReads = [typeof(PlayEvent), typeof(SourceItem), typeof(UsageCounter), typeof(ContentIdentity)]
        };
        var cleanup = new CleanupService(store, new CatalogService(store), fixture.Analytics, fixture.Sync, fixture.Gate, new(false),
            fixture.CleanupLogger, fixture.Diagnostics, fixture.Coordinator, fixture.Clock, fixture.CleanupReviews, fixture.Ownership);
        await fixture.PrepareExecutionAsync(plan.Id);
        Assert.AreEqual(1, probes, "The final review probes each affected server once.");
        await cleanup.ExecuteAsync(plan.Id, "admin", default);
        Assert.AreEqual(3, probes, "Each title also verifies the server immediately before live checks.");
        CollectionAssert.AreEquivalent(new[] { "1", "2" }, fixture.Plex.DeletedIds);
        Assert.AreEqual(0, fixture.Jellyfin.Deletes);
        Assert.AreEqual(server.LastSuccessfulSync, (await fixture.Store.ReadAsync<Connection>("plex"))!.LastSuccessfulSync);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<SyncRun>()).Length);
    }

    [TestMethod]
    public async Task ReplacedServerCannotReceiveADeleteEvenAfterConfirmation()
    {
        await using var fixture = new TestFixture();
        var plan = await ReadyAsync(fixture);
        await fixture.PrepareExecutionAsync(plan.Id);
        fixture.Plex.Probe = (_, _) => Task.FromResult(new ProbeResult("replaced", "1", [], []));
        await fixture.Cleanup.ExecuteAsync(plan.Id, "admin", default);
        var result = (await fixture.Cleanup.RequiredAsync(plan.Id, default)).Targets.Single();
        Assert.AreEqual(TargetStatus.Skipped, result.Status);
        Assert.AreEqual(0, fixture.Plex.Deletes);
    }

    [TestMethod]
    public async Task ZeroDayReviewClaimsAtThePreciseDeadlineEvenWhenSqliteRoundsUp()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero).AddTicks(9999));
        await using var fixture = new TestFixture(clock);
        var plan = await ReadyAsync(fixture);
        Assert.AreEqual(clock.Now, plan.DeleteAfter);
        var store = fixture.CleanupReviews;
        Assert.IsNull(await store.TryClaimAsync("early", clock.Now.AddTicks(-1), clock.Now.AddMinutes(1), default));
        var job = await store.TryClaimAsync("on-time", clock.Now, clock.Now.AddMinutes(1), default);
        Assert.IsNotNull(job);
        Assert.IsTrue(job.ForReady);
        Assert.AreEqual(plan.Id, job.BatchId);
        Assert.AreEqual(clock.Now, job.Deadline);
    }

    private static async Task<(CleanupBatch Batch, Person Person, CurrentNoticeScopeCapture Capture)> SendCurrentNoticeAsync(TestFixture fixture)
    {
        var plan = await DraftAsync(fixture);
        var person = new Person
        {
            Id = "viewer",
            Name = "Viewer",
            Email = "viewer@example.test",
            ReportEnabled = true,
            LibraryAccessConfirmed = true,
            AllowedLibraryIds = ["plex:movies"]
        };
        await fixture.Store.WriteAsync(person);
        await fixture.Store.WriteAsync(new AppSettings { NoticeDays = 0, Smtp = new() { Host = "smtp.example.test" } });
        var notices = await fixture.Workflow.StartNoticesAsync(plan.Id, "admin", default, 0);
        person = person with { LibraryAccessInvalidatedAt = notices.NoticesStartedAt };
        await fixture.Store.WriteAsync(person);
        await fixture.Reports.QueueAsync(plan.Id, "admin", default);
        await fixture.Reports.SendQueuedAsync(default);
        var delivery = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single();
        Assert.AreEqual(DeliveryStatus.Accepted, delivery.Status, delivery.Error);
        Assert.IsNotNull(delivery.CurrentNoticeScopeCapture);
        var waiting = await fixture.Cleanup.RequiredAsync(plan.Id, default);
        Assert.AreEqual(BatchStatus.Waiting, waiting.Status);
        return (waiting, person, delivery.CurrentNoticeScopeCapture);
    }

    [TestMethod]
    public async Task CurrentNoticeEvidenceSurvivesReadinessWithoutReopeningTheNoticeLink()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        var (plan, person, capture) = await SendCurrentNoticeAsync(fixture);
        await fixture.Lifecycle.ProcessAsync(default);
        var ready = await fixture.Cleanup.RequiredAsync(plan.Id, default);
        Assert.AreEqual(BatchStatus.Ready, ready.Status, ready.WorkflowMessage);
        Assert.IsFalse(CurrentNoticeScopeCaptureBinding.Valid(capture, ready, person, clock.Now));
        await fixture.ExecuteReviewedAsync(plan.Id, "admin", default);
        Assert.AreEqual(1, fixture.Plex.Deletes);
        Assert.AreEqual(1, fixture.Sender.Calls);
    }

    [TestMethod]
    public async Task UnavailableNoticePermissionsHoldTheDeadlineAndExplainRecovery()
    {
        await using var fixture = new TestFixture(new ManualTimeProvider(DateTimeOffset.UtcNow));
        var (plan, person, _) = await SendCurrentNoticeAsync(fixture);
        await fixture.Store.WriteAsync(person with { LibraryAccessConfirmed = false });
        await fixture.Lifecycle.ProcessAsync(default);
        var waiting = await fixture.Cleanup.RequiredAsync(plan.Id, default);
        Assert.AreEqual(BatchStatus.Waiting, waiting.Status);
        StringAssert.Contains(waiting.WorkflowMessage, "permissions");
        Assert.AreEqual(plan.DeleteAfter, waiting.DeleteAfter);
        Assert.AreEqual(0, fixture.Plex.Deletes);
        await fixture.Store.WriteAsync(person);
        await fixture.Lifecycle.ProcessAsync(default);
        var ready = await fixture.Cleanup.RequiredAsync(plan.Id, default);
        Assert.AreEqual(BatchStatus.Ready, ready.Status);
        Assert.IsNull(ready.WorkflowMessage);
    }

    [TestMethod]
    public async Task RevokedNoticeAfterConfirmationReleasesTheQueueAndConsumesAuthorization()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        var (plan, _, capture) = await SendCurrentNoticeAsync(fixture);
        await fixture.PrepareExecutionAsync(plan.Id);
        var review = (await fixture.Cleanup.RequiredAsync(plan.Id, default)).ExecutionReviewId!;
        await fixture.Store.WriteAsync(new CurrentNoticeScopeCaptureRevocation
        {
            Id = CurrentNoticeScopeCaptureBinding.RevocationId(capture),
            PersonId = capture.PersonId,
            BatchId = capture.BatchId,
            Revision = capture.Revision,
            At = clock.Now
        });
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Cleanup.ExecuteAsync(plan.Id, "admin", default));
        var released = await fixture.Cleanup.RequiredAsync(plan.Id, default);
        Assert.AreEqual(BatchStatus.Ready, released.Status);
        Assert.IsNull(released.ExecutionReviewId);
        Assert.IsNull(released.ExecutionConfirmedAt);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Workflow.QueueExecutionAsync(plan.Id, review, "admin", default));
        Assert.AreEqual(0, fixture.Plex.Deletes);
    }

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ActivityReportedOnlyInPlexMetadataStopsDeletionAfterTheReview(bool resume)
    {
        await using var fixture = new TestFixture();
        var plan = await ReadyAsync(fixture);
        await fixture.PrepareExecutionAsync(plan.Id);
        fixture.Plex.MetadataCounters.Add(new UsageCounter
        {
            Id = "metadata",
            ConnectionId = "plex",
            ExternalItemId = "1",
            PlayCount = resume ? 0 : 1,
            HasResumePosition = resume,
            LastPlayedAt = resume ? null : fixture.Now,
            ObservedAt = fixture.Now
        });
        await fixture.Cleanup.ExecuteAsync(plan.Id, "admin", default);
        var target = (await fixture.Cleanup.RequiredAsync(plan.Id, default)).Targets.Single();
        Assert.AreEqual(TargetStatus.Skipped, target.Status);
        StringAssert.Contains(target.Result, resume ? "unfinished playback" : "inactivity window");
        Assert.AreEqual(0, fixture.Plex.Deletes);
        Assert.AreEqual(resume ? 0 : 1, (await fixture.Store.ReadAllAsync<UsageCounter>()).Length);
    }

    [TestMethod]
    public async Task QueuedOperationsStillBackOffWhenLifecycleProcessingFails()
    {
        var clock = new DispatchTestClock(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        var attempts = 0;
        var calls = 0;
        using var services = new ServiceCollection().AddScoped<CleanupLifecycleService>(_ =>
        {
            Interlocked.Increment(ref attempts);
            throw new ReportingException("Simulated lifecycle failure.");
        }).BuildServiceProvider();
        var startup = new StartupState(clock);
        startup.Finish("ready");
        var logger = new RecordingLogger<BackgroundOperations>();
        using var operations = new BackgroundOperations(fixture.Store, services.GetRequiredService<IServiceScopeFactory>(),
            logger, fixture.Diagnostics, startup, clock);
        operations.Enqueue((_, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.CompletedTask;
        });
        await operations.StartAsync(default);
        try
        {
            var delay = TimeSpan.FromSeconds(2);
            var retry = await clock.ScheduledAsync(delay);
            var before = Volatile.Read(ref attempts);
            Assert.IsTrue(before is 1 or 2, "The initial pass and a pending signal are the only immediate attempts.");
            clock.Fire(retry);
            await clock.ScheduledAsync(delay);
            Assert.AreEqual(before + 1, Volatile.Read(ref attempts));
            Assert.AreEqual(0, Volatile.Read(ref calls));
            Assert.IsNotNull(logger.Exceptions.First());
        }
        finally
        {
            await operations.StopAsync(default);
        }
    }
}
