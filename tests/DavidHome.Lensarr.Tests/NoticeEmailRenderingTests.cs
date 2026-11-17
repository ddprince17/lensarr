using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class NoticeEmailRenderingTests
{
    [DataTestMethod]
    [DataRow(0, 2)]
    [DataRow(2, 2)]
    [DataRow(8, 8)]
    public async Task EmailRetainsCountsLinksAndEscapedContentWithoutChangingExport(int related, int other)
    {
        const string link = "https://example.test/notice/#read-proof.write-proof";
        var title = "Été <script>alert('x')</script> " + new string('x', 180);
        var report = new RecipientReport("batch", "person", "Recipient <name>", null, null,
            Items(related, title), Items(other, title), [])
        {
            BatchName = new string('P', 180) + " <plan>",
            BatchRevision = 3,
            NoticeDays = 7
        };
        var email = NoticeEmail.Create(report, 10, link, true);
        await using var rendering = new RazorRenderingFixture();
        var html = await rendering.Renderer.RenderEmailAsync(email, "https://example.test", default);
        var export = await rendering.Renderer.RenderAsync(report, "https://example.test", default);

        StringAssert.Contains(html, $"Showing {Math.Min(10, related + other)} of {related + other} planned items.");
        StringAssert.Contains(html, $"Showing {email.Report.Requested.Length} of {related} items in this section.");
        StringAssert.Contains(html, $"Showing {email.Report.Other.Length} of {other} items in this section.");
        StringAssert.Contains(html, "&lt;script&gt;");
        StringAssert.Contains(html, "&lt;plan&gt;");
        Assert.IsFalse(html.Contains("<script>", StringComparison.Ordinal));
        StringAssert.Contains(html, link);
        StringAssert.Contains(email.Text, link);
        StringAssert.Contains(email.Text, title);
        Assert.AreEqual(related > email.Report.Requested.Length, html.Contains("filter=related#read-proof.write-proof", StringComparison.Ordinal));
        Assert.AreEqual(other > email.Report.Other.Length, html.Contains("filter=other#read-proof.write-proof", StringComparison.Ordinal));
        Assert.IsFalse(export.Contains("role=\"presentation\"", StringComparison.Ordinal));
    }

    private static ReportItem[] Items(int count, string title) =>
        [.. Enumerable.Range(0, count).Select(index => new ReportItem(index.ToString(), title + index, "Reason", null, null))];
}
