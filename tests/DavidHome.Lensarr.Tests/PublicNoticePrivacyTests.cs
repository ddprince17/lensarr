using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Security;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.AspNetCore.DataProtection;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class PublicNoticePrivacyTests
{
    [DataTestMethod]
    [DataRow("email", false)]
    [DataRow("reports", false)]
    [DataRow("confirmation", false)]
    [DataRow("libraries", false)]
    [DataRow("merge", false)]
    [DataRow("name", true)]
    [DataRow("same-libraries", true)]
    public async Task CurrentPrivacyPreferencesRevokeOnlyTheAffectedRecipientWithoutExpandingSnapshots(string change, bool remainsValid)
    {
        await using var fixture = new TestFixture(applicationUrl: "https://local.test");
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var deliveries = await fixture.Store.ReadAllAsync<ReportDelivery>();
        var first = PublicNoticeTestPlan.Token(fixture, deliveries.Single(row => row.PersonId == "first"));
        var second = PublicNoticeTestPlan.Token(fixture, deliveries.Single(row => row.PersonId == "second"));
        var person = (await fixture.Store.ReadAsync<Person>("first"))!;
        var updated = change switch
        {
            "email" => person with { Email = "changed@example.test" },
            "reports" => person with { ReportEnabled = false },
            "confirmation" => person with { LibraryAccessConfirmed = false },
            "libraries" => person with { AllowedLibraryIds = ["*"] },
            "merge" => person with { MergedIntoId = "second" },
            "same-libraries" => person with { AllowedLibraryIds = ["plex:movies", "plex:movies"] },
            _ => person with { Name = "Display-only change" }
        };
        await fixture.Store.WriteAsync(updated);
        Assert.AreEqual(remainsValid, await fixture.PublicNotices.AccessAsync(first, default) is not null);
        Assert.IsNotNull(await fixture.PublicNotices.AccessAsync(second, default));
        Assert.AreEqual(15, (await fixture.PublicNotices.PageAsync(second, null, null, 10, default)).Total);
    }

    [TestMethod]
    public async Task DurableProtectedMailAndBoundCursorsSurviveServiceAndKeyRingRecreation()
    {
        var path = Path.Combine(Path.GetTempPath(), "notice-key-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var provider = DataProtectionProvider.Create(new DirectoryInfo(path), options => options.SetApplicationName("DavidHome.Lensarr"));
            var protection = new NoticeProtection(provider, NullLogger<NoticeProtection>.Instance);
            await using var fixture = new TestFixture(applicationUrl: "https://local.test", noticeProtection: protection);
            await fixture.InitializeAsync();
            var batch = await PublicNoticeTestPlan.CreateAsync(fixture);
            await fixture.Reports.QueueAsync(batch.Id, "admin", default);
            var delivery = (await fixture.Store.ReadAllAsync<ReportDelivery>())[0];
            var token = PublicNoticeTestPlan.Token(fixture, delivery);
            var first = await fixture.PublicNotices.PageAsync(token, null, null, 4, default);
            var restartedProtection = new NoticeProtection(DataProtectionProvider.Create(new DirectoryInfo(path),
                options => options.SetApplicationName("DavidHome.Lensarr")), NullLogger<NoticeProtection>.Instance);
            var restarted = new PublicNoticeService(new SqlitePublicNoticeQueries(fixture.DatabasePath), restartedProtection, fixture.Clock);
            var restored = restartedProtection.ReadMail(delivery.NoticeContentCiphertext);
            Assert.IsTrue(NoticeTokens.Equal(NoticeTokens.Hash(token)!, NoticeTokens.Hash(restored.Token!)!));
            var second = await restarted.PageAsync(token, null, first.NextCursor, 4, default);
            Assert.AreEqual(5, second.Start);
            Assert.AreEqual(15, second.Total);
            Assert.IsFalse(ModelJson.Change(delivery).Json!.Contains(token, StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
    }

    [TestMethod]
    public async Task SelectedCopyMovingOutsideItsFrozenLibraryFailsClosedWithoutDisplayingNewPrivateMetadata()
    {
        await using var fixture = new TestFixture(applicationUrl: "https://local.test");
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var token = PublicNoticeTestPlan.Token(fixture, (await fixture.Store.ReadAllAsync<ReportDelivery>())[0]);
        var source = (await fixture.Store.ReadAllAsync<SourceItem>()).Single(row => row.ExternalId == "0");
        await fixture.Store.WriteAsync(source with { LibraryId = "private", Title = "Private replacement" });
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.PublicNotices.PageAsync(token, null, null, 10, default));
        Assert.AreEqual(404, error.StatusCode);
        Assert.IsFalse(error.Message.Contains("Private replacement", StringComparison.Ordinal));
    }
    [TestMethod]
    public async Task ExplicitRetryCannotExpandANoticeThatOriginallyFitWithinTheEmailCap()
    {
        await using var fixture = new TestFixture(applicationUrl: "https://local.test");
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 5);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var delivery = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single(row => row.PersonId == "first");
        Assert.IsNotNull(delivery.PublicNoticeGrantId);
        var grants = await fixture.Store.ReadAllAsync<PublicNoticeGrant>();
        var items = await fixture.Store.ReadAllAsync<PublicNoticeItem>();
        var originalGrants = System.Text.Json.JsonSerializer.Serialize(grants);
        var originalItems = System.Text.Json.JsonSerializer.Serialize(items);
        var originalMail = delivery.NoticeContentCiphertext;
        Assert.AreEqual(2, grants.Length);
        Assert.AreEqual(5, grants.Single(grant => grant.Id == delivery.PublicNoticeGrantId).TotalItems);
        await fixture.Store.WriteAsync(delivery with { Status = DeliveryStatus.Uncertain });
        var person = (await fixture.Store.ReadAsync<Person>("first"))!;
        await fixture.Store.WriteAsync(person with { AllowedLibraryIds = ["*"] });
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Reports.RetryAsync(delivery.Id, "admin", default));
        Assert.AreEqual(originalGrants, System.Text.Json.JsonSerializer.Serialize(await fixture.Store.ReadAllAsync<PublicNoticeGrant>()));
        Assert.AreEqual(originalItems, System.Text.Json.JsonSerializer.Serialize(await fixture.Store.ReadAllAsync<PublicNoticeItem>()));
        var unchanged = (await fixture.Store.ReadAsync<ReportDelivery>(delivery.Id))!;
        Assert.AreEqual(originalMail, unchanged.NoticeContentCiphertext);
        Assert.AreEqual(delivery.PublicNoticeGrantId, unchanged.PublicNoticeGrantId);
        Assert.AreEqual(DeliveryStatus.Uncertain, unchanged.Status);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

}
