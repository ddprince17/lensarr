using System.Net;
using System.Net.Sockets;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Notifications.Email;
using DavidHome.Lensarr.Security;
using Microsoft.AspNetCore.DataProtection;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class SmtpReportSenderTests
{
    [TestMethod]
    public async Task ExplicitSmtpAcceptanceRemainsSuccessfulWhenQuitFailsAfterSubmission()
    {
        await using var fixture = new TestFixture();
        using var certificate = SmtpTestCertificates.Create();
        await using var server = new SmtpTlsFixture(certificate, "ssl", NullLogger<SmtpTlsFixture>.Instance, fixture.Diagnostics)
        {
            FailQuitAfterAcceptance = true
        };
        var logger = new RecordingLogger<SmtpReportSender>();
        var sender = new SmtpReportSender(new PlainSecrets(), fixture.Diagnostics, logger);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await sender.SendAsync(new ReportDelivery
        {
            Id = "accepted-before-quit",
            Recipient = "recipient@example.test",
            Subject = "Synthetic acceptance test",
            Html = "<p>Already accepted</p>"
        }, new SmtpSettings
        {
            Host = "localhost",
            Port = server.Port,
            Security = "ssl",
            AllowSelfSignedCertificates = true,
            FromAddress = "sender@example.test"
        }, timeout.Token);
        await server.Completion;
        Assert.IsTrue(server.Submitted);
        Assert.IsTrue(server.QuitReceived);
        Assert.IsNull(server.Failure, "The fixture rejected QUIT only after its positive final DATA response.");
    }

    [DataTestMethod]
    [DataRow("starttls", false)]
    [DataRow("starttls", true)]
    [DataRow("ssl", false)]
    [DataRow("ssl", true)]
    public async Task SelfSignedTlsRequiresAnExplicitOptIn(string security, bool allow)
    {
        await using var fixture = new TestFixture();
        using var certificate = SmtpTestCertificates.Create();
        await using var server = new SmtpTlsFixture(certificate, security, NullLogger<SmtpTlsFixture>.Instance, fixture.Diagnostics);
        var sender = new SmtpReportSender(new PlainSecrets(), fixture.Diagnostics, NullLogger<SmtpReportSender>.Instance);
        var smtp = new SmtpSettings
        {
            Host = "localhost",
            Port = server.Port,
            Security = security,
            AllowSelfSignedCertificates = allow,
            FromAddress = "sender@example.test"
        };
        var delivery = new ReportDelivery { Id = CleanupReadyNotification.ForPlan(new CleanupBatch { Id = "readiness-plan", Revision = 1 }), Recipient = "recipient@example.test", Subject = "TLS test", Html = "<p>Test</p>" };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        if (allow)
        {
            await sender.SendAsync(delivery, smtp, timeout.Token);
        }
        else
        {
            var failure = await Assert.ThrowsExceptionAsync<SmtpSubmissionException>(() => sender.SendAsync(delivery, smtp, timeout.Token));
            StringAssert.Contains(failure.Message, "TLS negotiation failed");
        }
        await server.Completion;
        Assert.AreEqual(allow, server.Submitted);
        if (allow)
        {
            Assert.IsNull(server.Failure);
        }
    }

    [DataTestMethod]
    [DataRow("starttls", "expired")]
    [DataRow("ssl", "expired")]
    [DataRow("starttls", "hostname")]
    [DataRow("ssl", "hostname")]
    public async Task SelfSignedOptInStillRejectsExpiredOrMismatchedCertificates(string security, string invalid)
    {
        await using var fixture = new TestFixture();
        using var certificate = invalid == "expired"
            ? SmtpTestCertificates.Create(notBefore: DateTimeOffset.UtcNow.AddDays(-7), notAfter: DateTimeOffset.UtcNow.AddDays(-1))
            : SmtpTestCertificates.Create("other.example.test");
        await using var server = new SmtpTlsFixture(certificate, security, NullLogger<SmtpTlsFixture>.Instance, fixture.Diagnostics);
        var sender = new SmtpReportSender(new PlainSecrets(), fixture.Diagnostics, NullLogger<SmtpReportSender>.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var failure = await Assert.ThrowsExceptionAsync<SmtpSubmissionException>(() => sender.SendAsync(new()
        {
            Recipient = "recipient@example.test"
        }, new()
        {
            Host = "localhost",
            Port = server.Port,
            Security = security,
            AllowSelfSignedCertificates = true,
            FromAddress = "sender@example.test"
        }, timeout.Token));
        await server.Completion;
        StringAssert.Contains(failure.Message, "TLS negotiation failed");
        Assert.IsFalse(server.Submitted);
    }

    [TestMethod]
    public async Task SmtpFailuresRedactUnsavedTestPasswordsAndRetainDiagnosticEvidence()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var secrets = new SecretProtector(new EphemeralDataProtectionProvider());
        var diagnostics = new ExceptionDiagnostics(fixture.Store, secrets, NullLogger<ExceptionDiagnostics>.Instance);
        var sender = new SmtpReportSender(secrets, diagnostics, NullLogger<SmtpReportSender>.Instance);
        const string password = "unsaved-smtp-password";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var rejection = RejectAsync(listener, password, timeout.Token);

        var failure = await Assert.ThrowsExceptionAsync<SmtpSubmissionException>(() => sender.SendAsync(new()
        {
            Recipient = "recipient@example.test",
            Subject = "Test email",
            Html = "<p>Test</p>"
        }, new()
        {
            Host = "127.0.0.1",
            Port = ((IPEndPoint)listener.LocalEndpoint).Port,
            FromAddress = "sender@example.test",
            PasswordCiphertext = secrets.Protect(password)
        }, timeout.Token));
        await rejection;

        Assert.AreEqual(502, failure.StatusCode);
        StringAssert.Contains(failure.Message, "SMTP connection failed for 127.0.0.1:");
        StringAssert.Contains(failure.Message, "STARTTLS");
        StringAssert.Contains(failure.Message, "SMTP 554");
        StringAssert.Contains(failure.Message, "Server detail: Rejected");
        Assert.IsNotNull(failure.InnerException);
        StringAssert.Contains(failure.InnerException.ToString(), "SmtpCommandException");
        StringAssert.Contains(failure.InnerException.ToString(), "Stack trace:");
        Assert.IsFalse(failure.ToString().Contains(password));
        Assert.IsFalse(failure.ToString().Contains(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(password))));
        Assert.IsNull(failure.InnerException.InnerException);
    }

    [TestMethod]
    public async Task ReflectedPrivateNoticeBearersAreRedactedWithCompleteSmtpEvidence()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var token = NoticeTokens.Create();
        var sender = new SmtpReportSender(new PlainSecrets(), fixture.Diagnostics, NullLogger<SmtpReportSender>.Instance, fixture.NoticeProtection);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var rejection = RejectAsync(listener, token, timeout.Token);
        var delivery = new ReportDelivery
        {
            Recipient = "recipient@example.test",
            NoticeContentCiphertext = fixture.NoticeProtection.ProtectMail(new("<p>Private notice</p>", "Private notice", token))
        };
        var error = await Assert.ThrowsExceptionAsync<SmtpSubmissionException>(() => sender.SendAsync(delivery, new()
        {
            Host = "127.0.0.1",
            Port = ((IPEndPoint)listener.LocalEndpoint).Port,
            FromAddress = "sender@example.test"
        }, timeout.Token));
        await rejection;
        Assert.IsFalse(error.ToString().Contains(token, StringComparison.Ordinal));
        Assert.IsFalse(error.ToString().Contains(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(token)), StringComparison.Ordinal));
        Assert.IsTrue(error.InnerException!.ToString().Contains("SmtpCommandException", StringComparison.Ordinal));
        Assert.IsTrue(error.InnerException.ToString().Contains("Stack trace:", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task ConnectionRefusalIdentifiesTheServerPortAndSocketFailure()
    {
        await using var fixture = new TestFixture();
        var sender = new SmtpReportSender(new PlainSecrets(), fixture.Diagnostics, NullLogger<SmtpReportSender>.Instance);
        using var reserved = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        reserved.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)reserved.LocalEndPoint!).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var failure = await Assert.ThrowsExceptionAsync<SmtpSubmissionException>(() => sender.SendAsync(new()
        {
            Recipient = "recipient@example.test"
        }, new()
        {
            Host = "127.0.0.1",
            Port = port,
            Security = "ssl",
            FromAddress = "sender@example.test"
        }, timeout.Token));

        StringAssert.Contains(failure.Message, $"127.0.0.1:{port}");
        StringAssert.Contains(failure.Message, "TLS on connect");
        StringAssert.Contains(failure.Message, "ConnectionRefused");
        StringAssert.Contains(failure.Message, "firewall");
    }

    [TestMethod]
    public async Task MissingStartTlsCapabilityExplainsTheSecurityMismatch()
    {
        await using var fixture = new TestFixture();
        var sender = new SmtpReportSender(new PlainSecrets(), fixture.Diagnostics, NullLogger<SmtpReportSender>.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var exchange = NoStartTlsAsync(listener, timeout.Token);

        var failure = await Assert.ThrowsExceptionAsync<SmtpSubmissionException>(() => sender.SendAsync(new()
        {
            Recipient = "recipient@example.test"
        }, new()
        {
            Host = "127.0.0.1",
            Port = ((IPEndPoint)listener.LocalEndpoint).Port,
            FromAddress = "sender@example.test"
        }, timeout.Token));
        await exchange;

        StringAssert.Contains(failure.Message, "STARTTLS");
        StringAssert.Contains(failure.Message, "does not support");
        StringAssert.Contains(failure.Message, "security mode");
        StringAssert.Contains(failure.Message, "Server detail:");
    }

    private static async Task NoStartTlsAsync(TcpListener listener, CancellationToken ct)
    {
        using var client = await listener.AcceptTcpClientAsync(ct);
        await using var writer = new StreamWriter(client.GetStream());
        using var reader = new StreamReader(client.GetStream());
        await writer.WriteAsync("220 localhost SMTP fixture\r\n".AsMemory(), ct);
        await writer.FlushAsync(ct);
        var hello = await reader.ReadLineAsync(ct);
        StringAssert.StartsWith(hello!, "EHLO ");
        await writer.WriteAsync("250 localhost\r\n".AsMemory(), ct);
        await writer.FlushAsync(ct);
        // Keep the socket open until the client rejects the missing STARTTLS capability.
        await reader.ReadLineAsync(ct);
    }

    private static async Task RejectAsync(TcpListener listener, string password, CancellationToken ct)
    {
        using var client = await listener.AcceptTcpClientAsync(ct);
        await using var writer = new StreamWriter(client.GetStream());
        await writer.WriteAsync($"554 Rejected {password} {Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(password))}\r\n".AsMemory(), ct);
        await writer.FlushAsync(ct);
    }
}
