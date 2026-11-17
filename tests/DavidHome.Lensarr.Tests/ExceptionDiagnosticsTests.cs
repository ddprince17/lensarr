using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Security;
using Microsoft.AspNetCore.DataProtection;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class ExceptionDiagnosticsTests
{
    [TestMethod]
    public async Task IndependentNoticeProofsAreRedactedTogetherWithoutDroppingFailureCauses()
    {
        await using var fixture = new TestFixture();
        var protector = new PlainSecrets();
        const string password = "synthetic-smtp-password";
        const string readProof = "synthetic-read-proof";
        const string writeProof = "synthetic-keep-proof";
        var failure = new IOException("Read link " + readProof, new InvalidOperationException("Keep proof " + writeProof + " password " + password));
        var connection = fixture.Connection("smtp") with { SecretCiphertext = protector.Protect(password), PlexAccountSecretCiphertext = protector.Protect(readProof) };
        var snapshot = fixture.Diagnostics.Sanitize(failure, connection, protector.Protect(writeProof)).ToString();
        Assert.IsFalse(snapshot.Contains(password, StringComparison.Ordinal));
        Assert.IsFalse(snapshot.Contains(readProof, StringComparison.Ordinal));
        Assert.IsFalse(snapshot.Contains(writeProof, StringComparison.Ordinal));
        StringAssert.Contains(snapshot, "System.IO.IOException");
        StringAssert.Contains(snapshot, "System.InvalidOperationException");
        var text = fixture.Diagnostics.SanitizeText(readProof + ":" + writeProof + ":" + password, connection, protector.Protect(writeProof));
        Assert.IsFalse(text.Contains(readProof, StringComparison.Ordinal));
        Assert.IsFalse(text.Contains(writeProof, StringComparison.Ordinal));
        Assert.IsFalse(text.Contains(password, StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task UnreadableCredentialsAreLoggedAndCauseExceptionMessagesToBeOmitted()
    {
        await using var fixture = new TestFixture();
        var logger = new RecordingLogger<ExceptionDiagnostics>();
        var diagnostics = new ExceptionDiagnostics(fixture.Store, new SecretProtector(new EphemeralDataProtectionProvider()), logger);
        var failure = new IOException("An unknown credential must not escape.");

        var snapshot = diagnostics.Sanitize(failure, fixture.Connection("plex") with { SecretCiphertext = "broken-protected-key" });

        StringAssert.Contains(snapshot.ToString(), "System.IO.IOException");
        StringAssert.Contains(snapshot.ToString(), "Message omitted");
        Assert.IsFalse(snapshot.ToString().Contains(failure.Message));
        StringAssert.Contains(logger.Exceptions.Single()!.ToString(), "CryptographicException");
        Assert.IsFalse(logger.Exceptions.Single()!.ToString().Contains("broken-protected-key"));
    }

    [TestMethod]
    public async Task CancelledCredentialLookupPreservesTheOriginalFailureAndLogsTheLookupFailure()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var failure = new InvalidOperationException("Potentially private message.");

        var snapshot = await fixture.Diagnostics.SanitizeAsync(failure, cancellation.Token);

        StringAssert.Contains(snapshot.ToString(), "System.InvalidOperationException");
        Assert.IsFalse(snapshot.ToString().Contains(failure.Message));
        Assert.AreEqual(1, fixture.DiagnosticsLogger.Exceptions.Count);
        StringAssert.Contains(fixture.DiagnosticsLogger.Exceptions.Single()!.ToString(), "CanceledException");
    }

    [TestMethod]
    public async Task ProviderTextPreservesUsefulRejectionDetailsAndRedactsUnsavedCredentials()
    {
        await using var fixture = new TestFixture();
        var secrets = new SecretProtector(new EphemeralDataProtectionProvider());
        var diagnostics = new ExceptionDiagnostics(fixture.Store, secrets, NullLogger<ExceptionDiagnostics>.Instance);
        const string password = "unsaved-password+with/symbols";
        var connection = fixture.Connection("smtp") with { SecretCiphertext = secrets.Protect(password) };
        var encoded = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(password));
        var text = $"535 5.7.139 SMTP AUTH disabled. {password} {encoded} {Uri.EscapeDataString(password)} https://user:private@example.test/help?token=private Authorization: Bearer private-value";

        var safe = diagnostics.SanitizeText(text, connection);

        StringAssert.Contains(safe, "535 5.7.139 SMTP AUTH disabled");
        Assert.IsFalse(safe.Contains(password));
        Assert.IsFalse(safe.Contains(encoded));
        Assert.IsFalse(safe.Contains(Uri.EscapeDataString(password)));
        Assert.IsFalse(safe.Contains("private"));
        Assert.IsFalse(safe.Contains("Stack trace:"));
        StringAssert.Contains(safe, "[redacted]");
    }

    [TestMethod]
    public async Task ProviderTextIsOmittedWhenTheCredentialCannotBeReadOrTheTextExceedsTheLimit()
    {
        await using var fixture = new TestFixture();
        var secrets = new SecretProtector(new EphemeralDataProtectionProvider());
        var logger = new RecordingLogger<ExceptionDiagnostics>();
        var diagnostics = new ExceptionDiagnostics(fixture.Store, secrets, logger);
        var broken = diagnostics.SanitizeText("A credential must not escape.", fixture.Connection("smtp") with { SecretCiphertext = "unreadable" });
        StringAssert.Contains(broken, "omitted");
        Assert.IsFalse(broken.Contains("escape"));
        Assert.AreEqual(1, logger.Exceptions.Count);
        var oversized = diagnostics.SanitizeText(new string('a', 9000), fixture.Connection("smtp"));
        StringAssert.Contains(oversized, "omitted");
        Assert.IsTrue(oversized.Length < 100);
    }
}
