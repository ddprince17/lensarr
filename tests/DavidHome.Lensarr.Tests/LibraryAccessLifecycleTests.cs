using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class LibraryAccessLifecycleTests
{
    [TestMethod]
    public async Task ExpiredEvidencePausesReadsAndMailSameScopeReverificationRestoresWithinOriginalDeadline()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock, applicationUrl: "https://synthetic.test");
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, secondRecipient: false);
        var person = (await fixture.Store.ReadAsync<Person>("first"))!;
        person.LibraryAccess = new();
        person.LibraryGrants = [new("plex:movies", clock.Now.AddHours(24))];
        await fixture.Store.WriteAsync(person);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var delivery = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single();
        var token = PublicNoticeTestPlan.Token(fixture, delivery);
        var grants = JsonSerializer.Serialize(await fixture.Store.ReadAllAsync<PublicNoticeGrant>(), ModelJson.Options);
        var items = JsonSerializer.Serialize(await fixture.Store.ReadAllAsync<PublicNoticeItem>(), ModelJson.Options);
        var grantId = delivery.PublicNoticeGrantId!;
        Assert.IsNotNull(await fixture.PublicNotices.AccessAsync(token, default));
        var fingerprint = NoticeTokens.Preferences(person);
        clock.Now = clock.Now.AddHours(25);
        Assert.IsNull(await fixture.PublicNotices.AccessAsync(token, default));
        Assert.IsFalse((await fixture.NoticeQueries.AccessAsync(grantId, default))!.Revoked);
        await fixture.Reports.SendQueuedAsync(default);
        Assert.AreEqual(0, fixture.Sender.Calls);
        var paused = (await fixture.Store.ReadAsync<ReportDelivery>(delivery.Id))!;
        Assert.AreEqual(DeliveryStatus.Paused, paused.Status);
        Assert.AreEqual(0, paused.SmtpAttemptCount);
        Assert.IsNull(paused.SmtpClaimId);
        Assert.IsNotNull(paused.NextAttemptAt);
        Assert.AreEqual(delivery.NoticeContentCiphertext, paused.NoticeContentCiphertext);
        Assert.IsNull((await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.NoticesCompletedAt);
        person.LibraryGrants = [new("plex:movies", clock.Now.AddHours(24))];
        await fixture.Store.WriteAsync(person);
        Assert.AreEqual(fingerprint, NoticeTokens.Preferences(person));
        Assert.IsNotNull(await fixture.PublicNotices.AccessAsync(token, default));
        Assert.IsNull((await fixture.Store.ReadAsync<Person>(person.Id))!.LibraryAccessInvalidatedAt);
        Assert.IsTrue(grants == JsonSerializer.Serialize(await fixture.Store.ReadAllAsync<PublicNoticeGrant>(), ModelJson.Options));
        Assert.IsTrue(items == JsonSerializer.Serialize(await fixture.Store.ReadAllAsync<PublicNoticeItem>(), ModelJson.Options));
        await fixture.Reports.SendQueuedAsync(default);
        Assert.AreEqual(0, fixture.Sender.Calls, "Fresh reads restore immediately; background submission retains its durable due time.");
        clock.Now = paused.NextAttemptAt!.Value;
        await fixture.Reports.SendQueuedAsync(default);
        var accepted = (await fixture.Store.ReadAsync<ReportDelivery>(delivery.Id))!;
        Assert.AreEqual(DeliveryStatus.Accepted, accepted.Status);
        Assert.AreEqual(1, accepted.SmtpAttemptCount);
        Assert.AreEqual(delivery.NoticeContentCiphertext, accepted.NoticeContentCiphertext);
        Assert.AreEqual(delivery.PublicNoticeGrantId, accepted.PublicNoticeGrantId);
        Assert.IsTrue(grants == JsonSerializer.Serialize(await fixture.Store.ReadAllAsync<PublicNoticeGrant>(), ModelJson.Options));
        Assert.IsTrue(items == JsonSerializer.Serialize(await fixture.Store.ReadAllAsync<PublicNoticeItem>(), ModelJson.Options));
        Assert.AreEqual(1, fixture.Sender.Calls);
        batch = (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        var deadline = batch.DeleteAfter;
        Assert.IsNotNull(deadline);
        clock.Now = clock.Now.AddHours(25);
        Assert.IsNull(await fixture.PublicNotices.AccessAsync(token, default));
        person.LibraryGrants = [new("plex:movies", clock.Now.AddHours(24))];
        await fixture.Store.WriteAsync(person);
        Assert.IsNotNull(await fixture.PublicNotices.AccessAsync(token, default));
        Assert.AreEqual(deadline, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.DeleteAfter);
        person.LibraryAccessInvalidatedAt = clock.Now;
        person.AllowedLibraryIds = [];
        person.LibraryGrants = [];
        person.LibraryAccessConfirmed = false;
        await fixture.Store.WriteAsync(person);
        person.LibraryAccessConfirmed = true;
        person.AllowedLibraryIds = ["plex:movies"];
        person.LibraryGrants = [new("plex:movies", clock.Now.AddHours(24))];
        await fixture.Store.WriteAsync(person);
        Assert.IsNull(await fixture.PublicNotices.AccessAsync(token, default));
        Assert.IsTrue((await fixture.NoticeQueries.AccessAsync(grantId, default))!.Revoked);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.PrepareCleanupReviewAsync(batch.Id, default));
        await fixture.Reports.SendQueuedAsync(default);
        Assert.AreEqual(1, fixture.Sender.Calls);
    }

    [TestMethod]
    public async Task ManualDenialAndContactPreferencesSavedDuringHeldProviderReadSurvivePermissionImport()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await LibraryAccessHttpTests.SeedAsync(fixture.Store);
        var connection = (await fixture.Store.ReadAsync<Connection>("plex"))!;
        var user = (await fixture.Store.ReadAsync<ExternalUser>("plex-account"))!;
        fixture.Plex.Snapshot = new ConnectorSnapshot
        {
            Probe = new("plex", "test", [new("movies", "Movies", "movie")], []),
            Users = [user],
            LibraryAccessComplete = true,
            LibraryAccess = [new AccountLibraryAccess
            {
                Id = user.Id, ConnectionId = "plex", ExternalId = user.ExternalId, ServerIdentity = "plex",
                Status = LibraryAccessStatus.Verified, Reason = LibraryAccessReason.None, LibraryIds = ["movies"]
            }]
        };
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Plex.Read = async ct =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return fixture.Plex.Snapshot;
        };
        var import = fixture.Sync.RefreshConnectionAsync(connection.Id, "admin", default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            var access = await fixture.LibraryAccess.ReadAsync("person", default);
            await fixture.LibraryAccess.SaveAsync("person", "Current name", "current@example.test", false,
                new(LibraryAccessMode.Manual, [], access.Revision), null, false, "admin", default).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse(import.IsCompleted);
            release.TrySetResult();
            await import.WaitAsync(TimeSpan.FromSeconds(10));
            var person = (await fixture.Store.ReadAsync<Person>("person"))!;
            Assert.AreEqual("Current name", person.Name);
            Assert.AreEqual("current@example.test", person.Email);
            Assert.IsFalse(person.ReportEnabled);
            Assert.AreEqual(LibraryAccessMode.Manual, person.LibraryAccess!.Mode);
            Assert.AreEqual(0, person.AllowedLibraryIds.Length);
            Assert.IsFalse(person.LibraryAccessConfirmed);
        }
        finally
        {
            release.TrySetResult();
            await import.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }
}
