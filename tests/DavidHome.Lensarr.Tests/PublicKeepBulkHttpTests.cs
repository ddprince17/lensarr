using System.Net;
using System.Net.Http.Json;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class PublicKeepBulkHttpTests
{
    [DataTestMethod]
    [DataRow("valid", 200)]
    [DataRow("unknownPosition", 404)]
    [DataRow("wrongProof", 404)]
    [DataRow("origin", 403)]
    [DataRow("empty", 400)]
    [DataRow("oversized", 400)]
    [DataRow("shortReason", 400)]
    [DataRow("identity", 400)]
    public async Task BulkEndpointUsesTheSameIndependentProofOriginAndAtomicTypedBounds(string variant, int expected)
    {
        await using var fixture = new PublicNoticeWebFixture();
        await fixture.StartAsync();
        var (batch, _) = await fixture.QueueAsync(items: 3);
        var mail = fixture.Protection.ReadMail((await fixture.Data.Store.ReadAllAsync<ReportDelivery>()).Single(delivery => delivery.PersonId == "first").NoticeContentCiphertext);
        using var client = fixture.PublicClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "notice/keep-requests/bulk");
        var positions = variant switch
        {
            "unknownPosition" => new[] { 0, 99 },
            "empty" => [],
            "oversized" => Enumerable.Repeat(0, 101).ToArray(),
            _ => [0, 1, 0]
        };
        request.Content = variant == "identity"
            ? JsonContent.Create(new { positions, personId = "second" })
            : JsonContent.Create(new { positions, reason = variant == "shortReason" ? "no" : null });
        request.Headers.Authorization = new("Bearer", mail.Token);
        request.Headers.Add("X-Notice-Keep-Proof", variant == "wrongProof" ? mail.Token : mail.KeepProof);
        request.Headers.Add("Origin", variant == "origin" ? "https://untrusted.example" : new Uri(fixture.BaseUrl).GetLeftPart(UriPartial.Authority));
        using var response = await client.SendAsync(request);
        Assert.AreEqual((HttpStatusCode)expected, response.StatusCode);
        var keeps = await fixture.Data.Store.ReadAllAsync<KeepRequest>();
        Assert.AreEqual(expected == 200 ? 2 : 0, keeps.Length);
        if (expected == 200)
        {
            var result = (await response.Content.ReadFromJsonAsync<PublicKeepBulkResult>())!;
            Assert.AreEqual(2, result.RequestedCount);
            Assert.AreEqual(2, result.CreatedCount);
            Assert.IsTrue(keeps.All(keep => keep.PersonId == "first" && keep.Reason == ""));
            var keep = keeps[0];
            using var accepted = await fixture.PostAsync($"api/v1/keep-requests/{keep.Id}/decision",
                new { decision = "accepted", expectedVersion = 0, expectedPlanRevision = batch.Revision });
            Assert.AreEqual(HttpStatusCode.OK, accepted.StatusCode);
            var row = (await accepted.Content.ReadFromJsonAsync<KeepRequestRow>())!;
            Assert.AreEqual(1, row.DecisionVersion);
            Assert.AreEqual("first", row.PersonName);
            Assert.IsTrue(row.CanChangeDecision);
            using var stale = await fixture.PostAsync($"api/v1/keep-requests/{keep.Id}/decision",
                new { decision = "declined", expectedVersion = 0, expectedPlanRevision = batch.Revision, reason = "Changed answer" });
            Assert.AreEqual(HttpStatusCode.Conflict, stale.StatusCode);
            using var missingVersions = await fixture.PostAsync($"api/v1/keep-requests/{keep.Id}/decision", new { decision = "declined" });
            Assert.AreEqual(HttpStatusCode.BadRequest, missingVersions.StatusCode);
        }
        Assert.AreEqual(0, fixture.Data.Sender.Calls);
    }
}
