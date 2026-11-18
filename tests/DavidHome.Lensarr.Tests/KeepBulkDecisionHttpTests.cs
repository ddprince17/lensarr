using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class KeepBulkDecisionHttpTests
{
    [DataTestMethod]
    [DataRow("valid", 200)]
    [DataRow("anonymous", 401)]
    [DataRow("csrf", 400)]
    [DataRow("reason", 400)]
    [DataRow("missingVersion", 400)]
    [DataRow("missing", 409)]
    [DataRow("conflictingDuplicate", 400)]
    [DataRow("oversized", 400)]
    public async Task AdministratorCsrfStrictBodyAndSafeConflictAreRequired(string variant, int expected)
    {
        await using var fixture = new PublicNoticeWebFixture();
        await fixture.StartAsync();
        var (batch, _) = await fixture.QueueAsync(items: 2);
        var mail = fixture.Protection.ReadMail((await fixture.Data.Store.ReadAllAsync<ReportDelivery>()).Single(delivery => delivery.PersonId == "first").NoticeContentCiphertext);
        await fixture.Data.PublicKeeps.CreateBulkAsync(mail.Token!, mail.KeepProof!, [0, 1], "Please retain", default);
        var keeps = await fixture.Data.Store.ReadAllAsync<KeepRequest>();
        var item = new KeepDecisionSelection(keeps[0].Id, 0, batch.Revision, "pending");
        object body = new { decision = "accepted", items = new[] { item, item } };
        if (variant == "reason")
        {
            body = new { decision = "accepted", items = new[] { item }, reason = "Not supported" };
        }
        else if (variant == "missingVersion")
        {
            body = new { decision = "accepted", items = new[] { new { id = item.Id, expectedPlanRevision = batch.Revision, expectedStatus = "pending" } } };
        }
        else if (variant == "missing")
        {
            body = new { decision = "accepted", items = new[] { item, item with { Id = "unavailable-selected-id" } } };
        }
        else if (variant == "conflictingDuplicate")
        {
            body = new { decision = "accepted", items = new[] { item, item with { ExpectedVersion = 1 } } };
        }
        else if (variant == "oversized")
        {
            body = new { decision = "accepted", items = Enumerable.Repeat(item, 101).ToArray() };
        }
        const string route = "api/v1/keep-requests/decisions/bulk";
        using var anonymous = fixture.PublicClient();
        using var response = variant == "anonymous" ? await anonymous.PostAsJsonAsync(route, body)
            : variant == "csrf" ? await fixture.Admin.PostAsJsonAsync(route, body) : await fixture.PostAsync(route, body);
        Assert.AreEqual((HttpStatusCode)expected, response.StatusCode);
        Assert.AreEqual(expected == 200 ? 1 : 0, (await fixture.Data.Store.ReadAllAsync<Protection>()).Length);
        if (expected == 409)
        {
            var conflict = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.AreEqual("selectionUnavailable", conflict.GetProperty("keepDecision").GetProperty("reason").GetString());
            Assert.AreEqual(2, conflict.GetProperty("keepDecision").GetProperty("affectedIds").GetArrayLength());
        }
        Assert.AreEqual(0, fixture.Data.Sender.Calls);
    }
}
