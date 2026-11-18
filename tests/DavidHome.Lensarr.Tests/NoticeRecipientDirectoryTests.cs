using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class NoticeRecipientDirectoryTests
{
    [TestMethod]
    public async Task OneCapturedDirectoryPreservesMissingRowsAcrossPagesAndExactIndependentSummary()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 2, recipientCount: 30);
        var first = (await fixture.Store.ReadAsync<Person>("first"))!;
        await fixture.Store.WriteAsync(first with { LibraryAccessInvalidatedAt = batch.NoticesStartedAt!.Value.AddTicks(1), Email = null });
        await fixture.Store.WriteAsync(new Person { Id = "recipient-29", Name = "Unavailable current preview", MergedIntoId = "second" });
        var seen = new List<NoticeRecipientStatus>();
        string? cursor = null;
        do
        {
            var page = await fixture.Queries.NoticeRecipientStatusesAsync(batch.Id, new() { PageSize = 6, Cursor = cursor }, DateTimeOffset.UtcNow);
            seen.AddRange(page.Items);
            Assert.AreEqual(30, page.Summary.Total);
            Assert.AreEqual(28, page.Summary.Eligible);
            Assert.AreEqual(1, page.Summary.HeldReview);
            Assert.AreEqual(1, page.Summary.HeldBlocked);
            Assert.AreEqual(page.Summary.Total, page.Summary.Eligible + page.Summary.HeldReview + page.Summary.HeldBlocked + page.Summary.Excludable + page.Summary.Existing);
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        Assert.AreEqual(30, seen.Count);
        CollectionAssert.AreEqual(batch.NoticeRecipientIds.Order(StringComparer.Ordinal).ToArray(), seen.Select(row => row.PersonId).ToArray());
        var missing = seen.Single(row => row.PersonId == "recipient-29");
        Assert.IsNull(missing.Report);
        Assert.AreEqual("identityChanged", missing.Reason);
        var contact = seen.Single(row => row.PersonId == "first");
        Assert.IsTrue(contact.MissingEmail);
        Assert.IsTrue(contact.RequiresReview);
        Assert.IsFalse(contact.CanApprove);
        Assert.IsTrue(contact.CanExclude);
        var search = await fixture.Queries.NoticeRecipientStatusesAsync(batch.Id, new() { Search = "second@example.test" }, DateTimeOffset.UtcNow);
        Assert.AreEqual(1, search.Items.Length);
        Assert.AreEqual("second", search.Items[0].PersonId);
        Assert.IsNotNull(search.Items[0].Report);
        Assert.AreEqual(30, search.Summary.Total);
        var summary = await fixture.Queries.NoticePreparationAsync(batch.Id, DateTimeOffset.UtcNow);
        Assert.IsTrue(summary.CanQueue, "Recipient warnings must not disable stable eligible contacts.");
        Assert.AreEqual(28, summary.Summary.Eligible);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }
}
