using System.Net;
using System.Net.Http.Json;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class NoticeRecipientResolutionHttpTests
{
    [TestMethod]
    public async Task StatusSummaryAndIndividualReviewAreAdminOnlyAndEveryConfirmationRequiresCsrf()
    {
        await using var app = new StartupApplicationFixture { RunBackgroundOperations = false };
        await app.SeedAsync(store => store.WriteAsync(new CleanupBatch
        {
            Id = "recipient-resolution-plan",
            Name = "Synthetic resolution",
            Status = BatchStatus.Notices,
            NoticesStartedAt = DateTimeOffset.UtcNow,
            NoticeRecipientIds = ["captured"]
        }));
        await MediaHistoryHttpTests.StartAsync(app);
        const string root = "/api/v1/reports/recipient-resolution-plan";
        foreach (var suffix in new[] { "/preparation", "/recipient-status", "/recipients/captured/review" })
        {
            using var guest = await app.Client.GetAsync(root + suffix);
            Assert.IsTrue(guest.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Redirect);
        }
        await MediaHistoryHttpTests.SignInAsync(app, "resolution-viewer", null, false);
        foreach (var suffix in new[] { "/preparation", "/recipient-status", "/recipients/captured/review" })
        {
            using var viewer = await app.Client.GetAsync(root + suffix);
            Assert.AreEqual(HttpStatusCode.Forbidden, viewer.StatusCode);
        }
        foreach (var suffix in new[] { "/review", "/exclude" })
        {
            using var viewer = await app.Client.PostAsJsonAsync(root + "/recipients/captured" + suffix,
                new { Revision = 0, Fingerprint = new string('a', 64), Reason = "A viewer cannot resolve another recipient" });
            Assert.AreEqual(HttpStatusCode.Forbidden, viewer.StatusCode);
        }
        await MediaHistoryHttpTests.SignInAsync(app, "resolution-admin", null, true);
        var summary = (await app.Client.GetFromJsonAsync<NoticePreparationSummary>(root + "/preparation"))!;
        Assert.IsFalse(summary.CanQueue);
        Assert.AreEqual(1, summary.Summary.Total);
        var page = (await app.Client.GetFromJsonAsync<NoticeRecipientPage>(root + "/recipient-status", ModelJson.Options))!;
        Assert.AreEqual(1, page.Items.Length);
        Assert.IsNull(page.Items[0].Report);
        Assert.IsFalse(page.Items[0].CanApprove);
        Assert.IsFalse(page.Items[0].CanExclude, "A failed frozen selection cannot advertise an available recipient action.");
        foreach (var suffix in new[] { "/review", "/exclude" })
        {
            using var noCsrf = await app.Client.PostAsJsonAsync(root + "/recipients/captured" + suffix,
                new { Revision = 0, Fingerprint = new string('a', 64), Reason = "Explicit confirmation still requires CSRF" });
            Assert.AreEqual(HttpStatusCode.BadRequest, noCsrf.StatusCode);
        }
        Assert.AreEqual(0, app.Sender.Calls);
    }
}
