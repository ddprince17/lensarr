using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class RazorReportTests
{
    [TestMethod]
    public async Task CompiledMvcViewsEncodeUserContentAndKeepExactlyTwoSections()
    {
        await using var fixture = new RazorRenderingFixture();
        var report = new RecipientReport("batch&detail", "person", "<script>alert(1)</script>", null,
            new DateTimeOffset(2026, 10, 20, 14, 30, 0, TimeSpan.FromHours(2)),
            [new("requested", "<img src=x onerror=alert(1)>", "<svg onload=alert(1)>", null, "<a href=bad>Season 2</a>")],
            [new("other", "Other movie", "Not played recently", 1000, null)], ["<script>warning</script>"]);

        var html = await fixture.Renderer.RenderAsync(report, "https://local.test/library", default);

        Assert.IsFalse(html.Contains("<script>"));
        Assert.IsFalse(html.Contains("<img src="));
        Assert.IsFalse(html.Contains("<svg onload="));
        Assert.IsFalse(html.Contains("<a href=bad>"));
        Assert.IsTrue(html.Contains("&lt;script&gt;"));
        Assert.AreEqual(2, System.Text.RegularExpressions.Regex.Matches(html, "<h2>").Count);
        Assert.IsTrue(html.Contains("Items you requested"));
        Assert.IsTrue(html.Contains("Other planned items"));
        Assert.IsTrue(html.Contains("2026-10-20 12:30 UTC"));
        Assert.IsTrue(html.Contains("https://local.test/library/#reports?batch=batch%26detail"));
    }

    [DataTestMethod]
    [DataRow("")]
    [DataRow("javascript:alert(1)")]
    [DataRow("https://user:password@local.test")]
    [DataRow("https://local.test?token=secret")]
    [DataRow("https://local.test#unexpected")]
    public async Task EmptySectionsRenderAndUnsafePublicUrlsDoNotBecomeLinks(string applicationUrl)
    {
        await using var fixture = new RazorRenderingFixture();
        var report = new RecipientReport("batch", "person", "Person", null, null, [], [], []);

        var html = await fixture.Renderer.RenderAsync(report, applicationUrl, default);

        Assert.AreEqual(2, System.Text.RegularExpressions.Regex.Matches(html, "No items in this section").Count);
        Assert.IsFalse(html.Contains("href="));
        Assert.IsTrue(html.Contains("Awaiting approval and notice period"));
    }

    [TestMethod]
    public async Task CancelledRenderingDoesNotProduceHtml()
    {
        await using var fixture = new RazorRenderingFixture();
        var report = new RecipientReport("batch", "person", "Person", null, null, [], [], []);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() =>
            fixture.Renderer.RenderAsync(report, "https://local.test", cancellation.Token));
    }
}
