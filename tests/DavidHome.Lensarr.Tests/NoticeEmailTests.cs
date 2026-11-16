using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;
using DavidHome.Lensarr.Configuration;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Extensions.Configuration;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class NoticeEmailTests
{
    [DataTestMethod]
    [DataRow(0, 0, 10)]
    [DataRow(4, 5, 10)]
    [DataRow(4, 6, 10)]
    [DataRow(5, 6, 10)]
    [DataRow(7, 7, 10)]
    [DataRow(15, 15, 10)]
    [DataRow(2, 7, 3)]
    [DataRow(60, 60, 100)]
    public async Task EmailLimitIsTotalAcrossSectionsAndFullExportsRemainFull(int requestedCount, int otherCount, int limit)
    {
        var requested = Items("Related", requestedCount);
        var other = Items("Other", otherCount);
        var report = new RecipientReport("batch", "person", "Recipient", "recipient@example.test", null, requested, other, [])
        {
            BatchName = "Reviewed plan",
            NoticeDays = 7
        };
        var total = requestedCount + otherCount;
        var shown = Math.Min(total, limit);
        var email = NoticeEmail.Create(report, limit, total > limit ? "https://local.test/lensarr/notice/#test-capability" : null);
        await using var rendering = new RazorRenderingFixture();

        var html = await rendering.Renderer.RenderEmailAsync(email, "https://local.test/lensarr", default);
        var export = await rendering.Renderer.RenderAsync(report, "https://local.test/lensarr", default);
        var csv = ReportService.RenderCsv(report);

        Assert.AreEqual(shown, email.Report.Requested.Length + email.Report.Other.Length);
        Assert.AreEqual(shown, Regex.Matches(html, "<strong>").Count);
        Assert.AreEqual(shown, Regex.Matches(email.Text, "^(Related|Other) item ", RegexOptions.Multiline).Count);
        Assert.IsTrue(html.Contains($"Showing {shown} of {total} planned items.", StringComparison.Ordinal));
        Assert.IsTrue(email.Text.Contains($"Showing {shown} of {total} planned items.", StringComparison.Ordinal));
        Assert.AreEqual(total > limit, html.Contains("View all " + total + " planned items", StringComparison.Ordinal));
        Assert.AreEqual(total > limit, email.Text.Contains("View all " + total + " planned items", StringComparison.Ordinal));
        Assert.AreEqual(total, Regex.Matches(export, "<strong>").Count);
        Assert.AreEqual(total + 1, csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.AreSame(requested, report.Requested);
        Assert.AreSame(other, report.Other);
        CollectionAssert.AreEqual(requested.OrderBy(item => item.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.ItemKey, StringComparer.Ordinal).Take(email.Report.Requested.Length).ToArray(), email.Report.Requested);
        if (otherCount > 0 && email.Report.Other.Length == 0)
        {
            Assert.IsTrue(html.Contains("Additional items in this section", StringComparison.Ordinal));
        }
    }

    [DataTestMethod]
    [DataRow(0)]
    [DataRow(-1)]
    [DataRow(101)]
    public void InvalidEmailLimitHasAnExplicitConfigurationError(int limit)
    {
        var options = new ReportingOptions { DataPath = Path.GetTempPath(), EmailItemLimit = limit };
        var errors = new List<ValidationResult>();

        Assert.IsFalse(Validator.TryValidateObject(options, new ValidationContext(options), errors, true));
        Assert.IsTrue(errors.Any(error => error.ErrorMessage == "Reporting:EmailItemLimit must be between 1 and 100."));
    }

    [TestMethod]
    public void StandardEnvironmentMappingOverridesTheDefaultAndInvalidTextIsRejected()
    {
        Assert.AreEqual(10, new ReportingOptions().EmailItemLimit);
        const string key = "LensarrNoticeTest_Reporting__EmailItemLimit";
        var previous = Environment.GetEnvironmentVariable(key);
        try
        {
            Environment.SetEnvironmentVariable(key, "3");
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Reporting:EmailItemLimit"] = "10"
            }).AddEnvironmentVariables("LensarrNoticeTest_").Build();
            Assert.AreEqual(3, configuration.GetSection("Reporting").Get<ReportingOptions>()!.EmailItemLimit);
            Environment.SetEnvironmentVariable(key, "invalid");
            var invalid = new ConfigurationBuilder().AddEnvironmentVariables("LensarrNoticeTest_").Build();
            Assert.ThrowsException<InvalidOperationException>(() => invalid.GetSection("Reporting").Get<ReportingOptions>());
        }
        finally
        {
            Environment.SetEnvironmentVariable(key, previous);
        }
    }

    [TestMethod]
    public void OverflowCannotRenderWithoutItsFullListLink()
    {
        var report = new RecipientReport("batch", "person", "Recipient", null, null, [], Items("Other", 11), []);

        Assert.ThrowsException<ArgumentException>(() => NoticeEmail.Create(report, 10, null));
        Assert.ThrowsException<ArgumentException>(() => NoticeEmail.Create(report, 10, "javascript:invalid"));
    }

    private static ReportItem[] Items(string section, int count) =>
        [.. Enumerable.Range(0, count).Reverse().Select(index => new ReportItem(section + index, $"{section} item {index:D3}", "Reviewed reason", null, null))];
}
