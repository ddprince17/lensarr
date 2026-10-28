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
    public async Task SmtpFailuresRedactUnsavedTestPasswordsAndRetainDiagnosticEvidence()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var secrets = new SecretProtector(new EphemeralDataProtectionProvider());
        var diagnostics = new ExceptionDiagnostics(fixture.Store, secrets, NullLogger<ExceptionDiagnostics>.Instance);
        var sender = new SmtpReportSender(secrets, diagnostics);
        const string password = "unsaved-smtp-password";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var rejection = RejectAsync(listener, password, timeout.Token);

        var failure = await Assert.ThrowsExceptionAsync<ReportingException>(() => sender.SendAsync(new()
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
        Assert.IsNotNull(failure.InnerException);
        StringAssert.Contains(failure.InnerException.ToString(), "SmtpCommandException");
        StringAssert.Contains(failure.InnerException.ToString(), "Stack trace:");
        Assert.IsFalse(failure.ToString().Contains(password));
        Assert.IsFalse(failure.ToString().Contains(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(password))));
        Assert.IsNull(failure.InnerException.InnerException);
    }

    private static async Task RejectAsync(TcpListener listener, string password, CancellationToken ct)
    {
        using var client = await listener.AcceptTcpClientAsync(ct);
        await using var writer = new StreamWriter(client.GetStream());
        await writer.WriteAsync($"554 Rejected {password} {Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(password))}\r\n".AsMemory(), ct);
        await writer.FlushAsync(ct);
    }
}
