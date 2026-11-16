using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class NoticeSectionTests
{
    [DataTestMethod]
    [DataRow(15, 15, 10, 5, 5)]
    [DataRow(2, 20, 10, 2, 8)]
    [DataRow(20, 2, 10, 8, 2)]
    [DataRow(15, 15, 1, 1, 0)]
    [DataRow(5, 5, 10, 5, 5)]
    public async Task BothSectionsShareOneBudgetAndOnlyTruncatedSectionsHaveTheirOwnLink(int related, int other, int limit, int shownRelated, int shownOther)
    {
        var report = new RecipientReport("batch", "person", "Recipient", null, null, Items("Related", related), Items("Other", other), []);
        var email = NoticeEmail.Create(report, limit, related + other > limit ? "https://example.test/prefix/notice/#test-capability" : null);
        await using var rendering = new RazorRenderingFixture();
        var html = await rendering.Renderer.RenderEmailAsync(email, "https://example.test/prefix", default);

        Assert.AreEqual(shownRelated, email.Report.Requested.Length);
        Assert.AreEqual(shownOther, email.Report.Other.Length);
        Assert.AreEqual(Math.Min(limit, related + other), email.Shown);
        Assert.AreEqual(related > shownRelated, html.Contains("filter=related#test-capability", StringComparison.Ordinal));
        Assert.AreEqual(other > shownOther, html.Contains("filter=other#test-capability", StringComparison.Ordinal));
        Assert.AreEqual(related > shownRelated, email.Text.Contains("filter=related#test-capability", StringComparison.Ordinal));
        Assert.AreEqual(other > shownOther, email.Text.Contains("filter=other#test-capability", StringComparison.Ordinal));
        Assert.AreEqual(related, report.Requested.Length);
        Assert.AreEqual(other, report.Other.Length);
    }

    private static ReportItem[] Items(string section, int count) =>
        [.. Enumerable.Range(0, count).Select(index => new ReportItem(section + index, section + " " + index.ToString("D3"), "Reason", null, null))];
}
