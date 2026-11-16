using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class PublicNoticeFilterTests
{
    [TestMethod]
    public async Task PublicFiltersUseOnlyThisRecipientsFrozenSectionBeforeSearchAndPaging()
    {
        await using var fixture = new PublicNoticeWebFixture();
        await fixture.StartAsync("/prefix");
        var (batch, token, otherToken) = await QueueMixedAsync(fixture);
        using var client = fixture.PublicClient();
        var page = await PageAsync(client, token, "related", pageSize: 3);
        Assert.AreEqual(15, page.GetProperty("total").GetInt32());
        Assert.AreEqual(8, page.GetProperty("filterTotal").GetInt32());
        Assert.AreEqual(8, page.GetProperty("matches").GetInt32());
        Assert.AreEqual(3, page.GetProperty("items").GetArrayLength());
        Assert.IsTrue(page.GetProperty("items").EnumerateArray().All(item => item.GetProperty("requested").GetBoolean() && item.GetProperty("relationship").GetString() == "directMovie"));
        var cursor = page.GetProperty("nextCursor").GetString()!;
        var titles = new HashSet<string>(page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("title").GetString()!));
        var next = cursor;
        while (next is not null)
        {
            var continuation = await PageAsync(client, token, "related", cursor: next, pageSize: 3);
            Assert.AreEqual(titles.Count + 1, continuation.GetProperty("start").GetInt32());
            foreach (var item in continuation.GetProperty("items").EnumerateArray())
            {
                Assert.IsTrue(titles.Add(item.GetProperty("title").GetString()!));
            }
            next = continuation.GetProperty("nextCursor").GetString();
        }
        Assert.AreEqual(8, titles.Count);
        await StatusAsync(client, token, "notice/items?filter=other&cursor=" + Uri.EscapeDataString(cursor), HttpStatusCode.BadRequest);
        await StatusAsync(client, otherToken, "notice/items?filter=related&cursor=" + Uri.EscapeDataString(cursor), HttpStatusCode.BadRequest);
        await StatusAsync(client, token, "notice/items?filter=related&search=Feature%20001&cursor=" + Uri.EscapeDataString(cursor), HttpStatusCode.BadRequest);
        var tampered = cursor[..(cursor.Length / 2)] + "!" + cursor[(cursor.Length / 2 + 1)..];
        await StatusAsync(client, token, "notice/items?filter=related&cursor=" + Uri.EscapeDataString(tampered), HttpStatusCode.BadRequest);
        var other = await PageAsync(client, token, "other", search: "Feature 00");
        Assert.AreEqual(7, other.GetProperty("filterTotal").GetInt32());
        Assert.AreEqual(2, other.GetProperty("matches").GetInt32());
        Assert.IsTrue(other.GetProperty("items").EnumerateArray().All(item => !item.GetProperty("requested").GetBoolean() && item.GetProperty("relationship").GetString() == "noMatchingRequest"));
        Assert.IsFalse(other.GetRawText().Contains("Other private requester", StringComparison.Ordinal));
        Assert.IsFalse(other.GetRawText().Contains("/movies/", StringComparison.Ordinal));
        var storedRequests = await fixture.Data.Store.ReadAllAsync<MediaRequest>();
        await fixture.Data.Store.CommitAsync(storedRequests.Select(request => new StoredChange(nameof(MediaRequest), request.Id, null)));
        var frozen = await PageAsync(client, token, "related");
        Assert.AreEqual(8, frozen.GetProperty("matches").GetInt32());
        Assert.IsTrue(frozen.GetProperty("items").EnumerateArray().All(item => item.GetProperty("relationship").GetString() == "directMovie"));
        Assert.AreEqual(batch.Revision, (await fixture.Data.Store.ReadAsync<CleanupBatch>(batch.Id))!.Revision);
        Assert.AreEqual(0, fixture.Data.Sender.Calls);
    }

    [TestMethod]
    public async Task InvalidFiltersNeverChangeAuthorityAndConfirmedEmptyAccessRemainsDenied()
    {
        await using var fixture = new PublicNoticeWebFixture();
        await fixture.StartAsync();
        var (batch, token, _) = await QueueMixedAsync(fixture);
        using var client = fixture.PublicClient();
        foreach (var invalid in new[] { "requested", "0", "ALL", "related|all", "\" OR 1=1" })
        {
            await StatusAsync(client, token, "notice/items?filter=" + Uri.EscapeDataString(invalid), HttpStatusCode.BadRequest);
        }
        var person = (await fixture.Data.Store.ReadAsync<Person>("first"))!;
        await fixture.Data.Store.WriteAsync(person with { AllowedLibraryIds = [] });
        Assert.IsTrue(person.LibraryAccessConfirmed);
        var denied = (await fixture.Data.Reports.PreviewAsync(batch.Id, default)).Single(report => report.PersonId == person.Id);
        Assert.AreEqual(0, denied.Requested.Length + denied.Other.Length);
        foreach (var filter in new[] { "all", "related", "other" })
        {
            await StatusAsync(client, token, "notice/items?filter=" + filter + "&personId=second", HttpStatusCode.NotFound);
        }
        Assert.AreEqual(0, fixture.Data.Sender.Calls);
    }

    private static async Task<(CleanupBatch Batch, string Token, string OtherToken)> QueueMixedAsync(PublicNoticeWebFixture fixture)
    {
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture.Data);
        await NoticeRequestFixture.SeedAsync(fixture.Data);
        using var queued = await fixture.PostAsync($"api/v1/reports/{batch.Id}/send", new { });
        queued.EnsureSuccessStatusCode();
        var deliveries = await fixture.Data.Store.ReadAllAsync<ReportDelivery>();
        return (batch, fixture.Protection.ReadMail(deliveries.Single(row => row.PersonId == "first").NoticeContentCiphertext).Token!,
            fixture.Protection.ReadMail(deliveries.Single(row => row.PersonId == "second").NoticeContentCiphertext).Token!);
    }

    private static async Task<JsonElement> PageAsync(HttpClient client, string token, string filter, string? cursor = null, string? search = null, int pageSize = 10)
    {
        var route = "notice/items?filter=" + filter + "&pageSize=" + pageSize;
        if (cursor is not null)
        {
            route += "&cursor=" + Uri.EscapeDataString(cursor);
        }
        if (search is not null)
        {
            route += "&search=" + Uri.EscapeDataString(search);
        }
        using var request = PublicNoticeWebFixture.Read(route, token);
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task StatusAsync(HttpClient client, string token, string route, HttpStatusCode status)
    {
        using var request = PublicNoticeWebFixture.Read(route, token);
        using var response = await client.SendAsync(request);
        Assert.AreEqual(status, response.StatusCode);
    }
}
