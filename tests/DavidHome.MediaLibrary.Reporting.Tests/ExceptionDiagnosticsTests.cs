using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Security;
using Microsoft.AspNetCore.DataProtection;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class ExceptionDiagnosticsTests
{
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
}
