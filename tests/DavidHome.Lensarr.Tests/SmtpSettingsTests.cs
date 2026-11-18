using System.Text.Json;
using DavidHome.Lensarr.Api;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Controllers;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class SmtpSettingsTests
{
    private static SmtpInput Draft(string? password = null) =>
        new(" smtp.draft.example.test ", 465, "ssl", "draft-user", password, "sender@example.test", "Draft sender", false);

    [TestMethod]
    public async Task SelfSignedPreferenceDefaultsOffAndRoundTripsWithoutDraftTestsSavingIt()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var controller = Controller(fixture);
        var initial = JsonSerializer.SerializeToElement(((OkObjectResult)await controller.SettingsAsync(default)).Value, ModelJson.Options);
        Assert.IsFalse(initial.GetProperty("smtp").GetProperty("allowSelfSignedCertificates").GetBoolean());
        var baseline = initial.Deserialize<SettingsInput>(ModelJson.Options)!;
        foreach (var enabled in new[] { true, false })
        {
            var smtp = Draft() with { AllowSelfSignedCertificates = enabled };
            var result = (OkObjectResult)await controller.SaveSettingsAsync(baseline with { Smtp = smtp }, default);
            var response = JsonSerializer.SerializeToElement(result.Value, ModelJson.Options);
            Assert.AreEqual(enabled, response.GetProperty("smtp").GetProperty("allowSelfSignedCertificates").GetBoolean());
            await controller.TestSmtpAsync(new(smtp with { AllowSelfSignedCertificates = !enabled }, "recipient@example.test"), default);
            Assert.AreEqual(!enabled, fixture.Sender.Settings!.AllowSelfSignedCertificates);
            Assert.AreEqual(enabled, (await fixture.Store.ReadAsync<AppSettings>("settings"))!.Smtp.AllowSelfSignedCertificates);
        }
    }

    [DataTestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("draft-password")]
    public async Task TestUsesDraftSettingsAndTheExpectedPasswordWithoutSavingAnything(string? password)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var secrets = new SecretProtector(new EphemeralDataProtectionProvider());
        var saved = new AppSettings
        {
            NoticeDays = 14,
            Smtp = new()
            {
                Host = "smtp.saved.example.test",
                Username = "saved-user",
                PasswordCiphertext = secrets.Protect("saved-password"),
                FromAddress = "saved@example.test"
            }
        };
        await fixture.Store.WriteAsync(saved);
        var controller = Controller(fixture, secrets);
        using var cancellation = new CancellationTokenSource();
        CancellationToken received = default;
        fixture.Sender.Send = ct =>
        {
            received = ct;
            return Task.CompletedTask;
        };

        var response = (OkObjectResult)await controller.TestSmtpAsync(new(Draft(password), " recipient@example.test "), cancellation.Token);

        Assert.AreEqual(1, fixture.Sender.Calls);
        Assert.IsTrue(received.CanBeCanceled, "The sender receives the supervised caller/deadline cancellation token.");
        var smtp = fixture.Sender.Settings!;
        Assert.AreEqual("smtp.draft.example.test", smtp.Host);
        Assert.AreEqual(465, smtp.Port);
        Assert.AreEqual("ssl", smtp.Security);
        Assert.AreEqual("draft-user", smtp.Username);
        Assert.AreEqual("sender@example.test", smtp.FromAddress);
        Assert.AreEqual("Draft sender", smtp.FromName);
        Assert.AreEqual(string.IsNullOrEmpty(password) ? "saved-password" : password, secrets.Unprotect(smtp.PasswordCiphertext));
        Assert.AreNotEqual(password, smtp.PasswordCiphertext);
        Assert.AreEqual("recipient@example.test", fixture.Sender.Delivery!.Recipient);
        Assert.AreEqual("Lensarr SMTP test", fixture.Sender.Delivery.Subject);
        StringAssert.Contains(fixture.Sender.Delivery.Html, "test email from Lensarr");
        var responseText = JsonSerializer.Serialize(response.Value, ModelJson.Options);
        StringAssert.Contains(responseText, "SMTP server accepted");
        Assert.IsFalse(responseText.Contains("password", StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual(saved, await fixture.Store.ReadAsync<AppSettings>("settings"));
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<CleanupBatch>()).Length);
    }

    [DataTestMethod]
    [DataRow("host")]
    [DataRow("long-host")]
    [DataRow("low-port")]
    [DataRow("high-port")]
    [DataRow("security")]
    [DataRow("recipient")]
    [DataRow("sender")]
    public async Task InvalidConfigurationIsRejectedBeforeSending(string invalid)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var smtp = invalid switch
        {
            "host" => Draft() with { Host = "  " },
            "long-host" => Draft() with { Host = new string('a', 254) },
            "low-port" => Draft() with { Port = 0 },
            "high-port" => Draft() with { Port = 65536 },
            "security" => Draft() with { Security = "none" },
            "sender" => Draft() with { FromAddress = "" },
            _ => Draft()
        };
        var failure = await Assert.ThrowsExceptionAsync<ReportingException>(() =>
            Controller(fixture).TestSmtpAsync(new(smtp, invalid == "recipient" ? "" : "recipient@example.test"), default));

        Assert.AreEqual(400, failure.StatusCode);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [TestMethod]
    public async Task DemoModeBlocksTestsBeforeCallingTheSender()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();

        var failure = await Assert.ThrowsExceptionAsync<ReportingException>(() =>
            Controller(fixture, demo: true).TestSmtpAsync(new(Draft(), "recipient@example.test"), default));

        StringAssert.Contains(failure.Message, "isolated demo");
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [TestMethod]
    public async Task FailuresAndCancellationPropagateWithoutChangingSavedSettings()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var saved = await fixture.Store.ReadAsync<AppSettings>("settings");
        var failure = new ReportingException("SMTP submission failed.", 502, new IOException("SMTP rejected the message."));
        fixture.Sender.Send = _ => Task.FromException(failure);
        var controller = Controller(fixture);

        var thrown = await Assert.ThrowsExceptionAsync<ReportingException>(() =>
            controller.TestSmtpAsync(new(Draft("draft-password"), "recipient@example.test"), default));

        Assert.AreSame(failure, thrown);
        using var cancellation = new CancellationTokenSource();
        fixture.Sender.Send = ct =>
        {
            cancellation.Cancel();
            return Task.FromCanceled(ct);
        };
        await Assert.ThrowsExceptionAsync<TaskCanceledException>(() =>
            controller.TestSmtpAsync(new(Draft(), "recipient@example.test"), cancellation.Token));
        Assert.AreEqual(saved, await fixture.Store.ReadAsync<AppSettings>("settings"));
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Length);
    }

    [TestMethod]
    public async Task BlockedExplicitTestHoldsOnlySmtpLeaseAndCallerCancellationStopsTransportWithoutCreatingNoticeState()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Sender.Send = ct =>
        {
            entered.TrySetResult();
            return release.Task.WaitAsync(ct);
        };
        using var cancellation = new CancellationTokenSource();
        var sending = Controller(fixture).TestSmtpAsync(new(Draft(), "recipient@example.test"), cancellation.Token);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using (await fixture.Gate.EnterAsync().WaitAsync(TimeSpan.FromSeconds(1)))
            {
                Assert.IsNotNull(await fixture.Store.ReadAsync<AppSettings>("settings"));
            }
            var busy = await Assert.ThrowsExceptionAsync<ReportingException>(() => Controller(fixture).TestSmtpAsync(new(Draft(), "recipient@example.test"), default));
            Assert.AreEqual(429, busy.StatusCode);
            Assert.AreEqual(1, fixture.Sender.Calls);
            cancellation.Cancel();
            await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => sending);
        }
        finally
        {
            release.TrySetResult();
        }
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<CleanupReadyNotification>()).Length);
    }

    private static SettingsController Controller(TestFixture fixture, ISecretProtector? secrets = null, bool demo = false)
    {
        var runtime = new ReportingRuntime(demo) { SmtpDelivery = new() { MinimumIntervalSeconds = 0 } };
        var dispatch = new SmtpDispatchLease(fixture.Store, fixture.Clock, runtime.SmtpDelivery);
        var session = new SmtpDispatchSession(dispatch, fixture.Clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<SmtpDispatchSession>.Instance, fixture.Diagnostics);
        return new(fixture.Gate, fixture.Store, fixture.Cleanup, secrets ?? new PlainSecrets(), runtime, fixture.Sender, dispatch, session)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
    }
}
