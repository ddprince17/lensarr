using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using DavidHome.Lensarr.Api;
using DavidHome.Lensarr.Configuration;
using DavidHome.Lensarr.Controllers;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class ApplicationUrlTests
{
    [DataTestMethod]
    [DataRow(null, true)]
    [DataRow("", true)]
    [DataRow("  ", true)]
    [DataRow("https://library.example.test/", true)]
    [DataRow("http://192.0.2.10:8080", true)]
    [DataRow("https://library.example.test/lens/", true)]
    [DataRow("/relative", false)]
    [DataRow("ftp://library.example.test", false)]
    [DataRow("https://user:password@library.example.test", false)]
    [DataRow("https://library.example.test?token=value", false)]
    [DataRow("https://library.example.test#fragment", false)]
    public void HostConfigurationValidatesPublicUrlOverrides(string? url, bool expected)
    {
        var options = new ReportingOptions { ApplicationUrl = url };
        var errors = new List<ValidationResult>();
        Assert.AreEqual(expected, Validator.TryValidateObject(options, new ValidationContext(options), errors, true));
        if (!expected)
        {
            Assert.IsTrue(errors.Any(error => error.MemberNames.Contains(nameof(ReportingOptions.ApplicationUrl))));
        }
    }

    [TestMethod]
    public void OverlongPublicUrlOverridesAreRejected()
    {
        var options = new ReportingOptions { ApplicationUrl = "https://library.example.test/" + new string('a', 2000) };
        Assert.IsFalse(Validator.TryValidateObject(options, new ValidationContext(options), [], true));
    }

    [TestMethod]
    public void DoubleUnderscoreEnvironmentConfigurationBindsAndOverridesOtherHostConfiguration()
    {
        var prefix = "LENSARR_URL_TEST_" + Guid.NewGuid().ToString("N") + "_";
        var key = prefix + "Reporting__ApplicationUrl";
        try
        {
            Environment.SetEnvironmentVariable(key, "https://environment.example.test/");
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Reporting:ApplicationUrl"] = "https://configuration.example.test" })
                .AddEnvironmentVariables(prefix).Build();
            var options = configuration.GetSection(ReportingOptions.SectionName).Get<ReportingOptions>()!;
            var runtime = new ReportingRuntime(false, ApplicationUrl: options.ApplicationUrl);
            Assert.AreEqual("https://environment.example.test", runtime.ResolveApplicationUrl("https://saved.example.test"));
            Assert.IsTrue(runtime.ApplicationUrlManaged);
        }
        finally
        {
            Environment.SetEnvironmentVariable(key, null);
        }
    }

    [DataTestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("  ")]
    public void EmptyOverridesUseTheSavedPublicUrl(string? url)
    {
        var runtime = new ReportingRuntime(false, ApplicationUrl: url);
        Assert.IsFalse(runtime.ApplicationUrlManaged);
        Assert.AreEqual("https://saved.example.test", runtime.ResolveApplicationUrl("https://saved.example.test"));
    }

    [TestMethod]
    public async Task SettingsShowTheOverrideAndPreserveTheSavedUrlWhenOtherPreferencesAreUpdated()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(new AppSettings { ApplicationUrl = "https://saved.example.test" });
        var controller = Controller(fixture, new(false, ApplicationUrl: " https://environment.example.test/lens/ "));
        var initial = Response(await controller.SettingsAsync(default));
        Assert.AreEqual("https://environment.example.test/lens", initial.GetProperty("applicationUrl").GetString());
        Assert.IsTrue(initial.GetProperty("applicationUrlManaged").GetBoolean());

        var input = new SettingsInput(15, 120, 7, "https://attempted-change.example.test", true, false, "custom-model", null,
            new SmtpInput("", 587, "starttls", "", null, "", "Lensarr", false));
        var updated = Response(await controller.SaveSettingsAsync(input, default));
        Assert.AreEqual("https://environment.example.test/lens", updated.GetProperty("applicationUrl").GetString());
        var stored = (await fixture.Store.ReadAsync<AppSettings>("settings"))!;
        Assert.AreEqual("https://saved.example.test", stored.ApplicationUrl);
        Assert.AreEqual(15, stored.SyncMinutes);
        Assert.AreEqual("custom-model", stored.AiModel);

        var editable = Controller(fixture, new(false));
        var restored = Response(await editable.SettingsAsync(default));
        Assert.AreEqual("https://saved.example.test", restored.GetProperty("applicationUrl").GetString());
        Assert.IsFalse(restored.GetProperty("applicationUrlManaged").GetBoolean());
        await editable.SaveSettingsAsync(input with
        {
            ApplicationUrl = "https://edited.example.test/"
        }, default);
        Assert.AreEqual("https://edited.example.test", (await fixture.Store.ReadAsync<AppSettings>("settings"))!.ApplicationUrl);
    }

    [TestMethod]
    public async Task ReportsUseTheSameOverrideForHtmlExportsAndQueuedNotices()
    {
        await using var fixture = new TestFixture(applicationUrl: "https://environment.example.test/");
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(new AppSettings { ApplicationUrl = "https://saved.example.test", Smtp = new() { Host = "smtp.example.test" } });
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.SeedAsync(fixture.Movie("plex"));
        var snapshot = await fixture.Catalog.ReadAsync();
        var title = snapshot.Titles.Single();
        var frozen = CleanupScopes.Build(title, title.Sources, title.Leaves, snapshot.Connections, CleanupScopeKind.WholeTitle, null, null);
        await fixture.Store.WriteAsync(new Person
        {
            Id = "recipient",
            Name = "Recipient",
            Email = "recipient@example.test",
            ReportEnabled = true,
            LibraryAccessConfirmed = true,
            AllowedLibraryIds = ["*"]
        });
        await fixture.Store.WriteAsync(new CleanupBatch
        {
            Id = "batch",
            Status = BatchStatus.Notices,
            NoticesStartedAt = fixture.Clock.GetUtcNow(),
            Revision = 1,
            NoticeRecipientIds = ["recipient"],
            Targets = [new CleanupTarget
            {
                ItemKey = frozen.Key, Title = frozen.Title, ScopeKind = frozen.ScopeKind, LibraryIds = frozen.LibraryIds,
                Fingerprint = frozen.Fingerprint, SourceItemIds = [.. frozen.Sources.Select(source => source.Id)], AssetKeys = frozen.AssetKeys
            }]
        });
        var report = new RecipientReport("batch", "recipient", "Recipient", null, null, [], [], []);

        await fixture.Reports.RenderHtmlAsync(report, "https://saved.example.test", default);
        Assert.AreEqual("https://environment.example.test", fixture.Renderer.ApplicationUrl);
        await fixture.Reports.QueueAsync("batch", "admin", default);
        Assert.AreEqual("https://environment.example.test", fixture.Renderer.ApplicationUrl);
        Assert.AreEqual(2, fixture.Renderer.Calls);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Length);

        await using var fallback = new TestFixture(applicationUrl: null);
        await fallback.InitializeAsync();
        await fallback.Reports.RenderHtmlAsync(report, "https://saved.example.test", default);
        Assert.AreEqual("https://saved.example.test", fallback.Renderer.ApplicationUrl);
    }

    private static SettingsController Controller(TestFixture fixture, ReportingRuntime runtime)
    {
        var dispatch = new SmtpDispatchLease(fixture.Store, fixture.Clock, runtime.SmtpDelivery);
        var session = new SmtpDispatchSession(dispatch, fixture.Clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<SmtpDispatchSession>.Instance, fixture.Diagnostics);
        return new(fixture.Gate, fixture.Store, fixture.Cleanup, new PlainSecrets(), runtime, fixture.Sender, dispatch, session)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
    }

    private static JsonElement Response(IActionResult result) => JsonSerializer.SerializeToElement(((OkObjectResult)result).Value, ModelJson.Options);
}
