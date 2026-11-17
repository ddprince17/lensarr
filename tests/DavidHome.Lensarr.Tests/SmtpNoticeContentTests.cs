using System.Text;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Notifications.Email;
using MimeKit;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class SmtpNoticeContentTests
{
    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ProtectedNoticeIsSubmittedAsMatchingHtmlAndPlainTextAlternativesToTheFakeServer(bool keepEnabled)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var token = NoticeTokens.Create();
        var keepProof = keepEnabled ? NoticeTokens.Create() : null;
        var report = new RecipientReport("batch", "person", "Recipient", "recipient@example.test", null, [],
            [.. Enumerable.Range(0, 12).Select(index => new ReportItem(index.ToString(), "Media " + index, "Reason", null, null))], []);
        var email = NoticeEmail.Create(report, 10, PublicNoticeService.Link("https://local.test", token, keepProof), keepEnabled);
        await using var rendering = new RazorRenderingFixture();
        var html = await rendering.Renderer.RenderEmailAsync(email, "https://local.test", default);
        using var certificate = SmtpTestCertificates.Create();
        await using var server = new SmtpTlsFixture(certificate, "ssl", NullLogger<SmtpTlsFixture>.Instance, fixture.Diagnostics);
        var sender = new SmtpReportSender(new PlainSecrets(), fixture.Diagnostics, NullLogger<SmtpReportSender>.Instance, fixture.NoticeProtection);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await sender.SendAsync(new ReportDelivery
        {
            Id = "synthetic-notice",
            Recipient = "recipient@example.test",
            Subject = "Private notice",
            NoticeContentCiphertext = fixture.NoticeProtection.ProtectMail(new(html, email.Text, token, keepProof))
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
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(server.Message));
        var message = await MimeMessage.LoadAsync(stream, timeout.Token);
        Assert.IsTrue(message.Body is MultipartAlternative);
        var htmlBody = message.HtmlBody ?? throw new AssertFailedException("Expected an HTML alternative.");
        var textBody = message.TextBody ?? throw new AssertFailedException("Expected a text alternative.");
        Assert.IsTrue(htmlBody.Contains("Showing 10 of 12 planned items.", StringComparison.Ordinal));
        Assert.IsTrue(textBody.Contains("Showing 10 of 12 planned items.", StringComparison.Ordinal));
        Assert.AreEqual(keepEnabled, htmlBody.Contains("request to keep an item", StringComparison.Ordinal));
        Assert.AreEqual(keepEnabled, textBody.Contains("request to keep an item", StringComparison.Ordinal));
        Assert.IsTrue(keepProof is null || htmlBody.Contains(keepProof, StringComparison.Ordinal) && textBody.Contains(keepProof, StringComparison.Ordinal));
        Assert.AreEqual(10, System.Text.RegularExpressions.Regex.Matches(htmlBody, "<strong>").Count);
        Assert.AreEqual(10, System.Text.RegularExpressions.Regex.Matches(textBody, "^Media ", System.Text.RegularExpressions.RegexOptions.Multiline).Count);
    }
}
