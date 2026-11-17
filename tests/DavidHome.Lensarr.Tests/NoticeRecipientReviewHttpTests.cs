using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class NoticeRecipientReviewHttpTests
{
    [TestMethod]
    public async Task ReviewAndConfirmationAreAdminOnlyAndConfirmationRequiresCsrf()
    {
        await using var app = new StartupApplicationFixture { RunBackgroundOperations = false };
        await app.SeedAsync(store => store.WriteAsync(new CleanupBatch { Id = "review-plan", Name = "Synthetic review", Status = BatchStatus.Notices }));
        await MediaHistoryHttpTests.StartAsync(app);
        const string route = "/api/v1/reports/review-plan/recipient-review";
        using (var guest = await app.Client.GetAsync(route))
        {
            Assert.IsTrue(guest.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Redirect);
        }
        await MediaHistoryHttpTests.SignInAsync(app, "review-viewer", null, false);
        using (var viewer = await app.Client.GetAsync(route))
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, viewer.StatusCode);
        }
        await MediaHistoryHttpTests.SignInAsync(app, "review-admin", null, true);
        var review = (await app.Client.GetFromJsonAsync<NoticeRecipientReview>(route))!;
        Assert.IsFalse(review.CanPrepare);
        var input = new { review.Revision, review.Fingerprint };
        using (var noCsrf = await app.Client.PostAsJsonAsync(route, input))
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, noCsrf.StatusCode);
        }
        var session = await app.Client.GetFromJsonAsync<JsonElement>("/api/v1/auth/session");
        using var request = new HttpRequestMessage(HttpMethod.Post, route) { Content = JsonContent.Create(input) };
        request.Headers.Add("X-CSRF-TOKEN", session.GetProperty("csrf").GetString());
        using var blocked = await app.Client.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.AreEqual(0, app.Sender.Calls);
    }
}
