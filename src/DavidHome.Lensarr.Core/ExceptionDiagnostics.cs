using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.Extensions.Logging;

namespace DavidHome.Lensarr.Core;

/// <summary>Captures useful exception evidence without passing credentials to logging providers.</summary>
/// <param name="store">Saved connections and settings containing protected credentials.</param>
/// <param name="secrets">Decrypts credentials solely to redact their representations.</param>
/// <param name="logger">Reports failures encountered while preparing diagnostics.</param>
public sealed class ExceptionDiagnostics(IReportingStore store, ISecretProtector secrets, ILogger<ExceptionDiagnostics> logger) : IExceptionDiagnostics
{
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly ISecretProtector _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
    private readonly ILogger<ExceptionDiagnostics> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    /// <inheritdoc />
    public Exception Sanitize(Exception exception, Connection connection, params string[] additionalCiphertexts)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(connection);
        return Capture(exception, new[] { connection.SecretCiphertext, connection.PlexAccountSecretCiphertext }.Concat(additionalCiphertexts));
    }

    /// <inheritdoc />
    public string SanitizeText(string text, Connection connection, params string[] additionalCiphertexts)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(connection);
        var (credentials, readable) = ReadCredentials(new[] { connection.SecretCiphertext, connection.PlexAccountSecretCiphertext }.Concat(additionalCiphertexts));
        return readable ? SyncDiagnosticFormatter.Sanitize(text, credentials, LogDiagnosticFailure)
            : "Details omitted because credentials could not be checked.";
    }

    /// <inheritdoc />
    public async Task<Exception> SanitizeAsync(Exception exception, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(exception);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        Connection[] connections;
        AppSettings? settings;
        try
        {
            connections = await _store.ReadAllAsync<Connection>(timeout.Token).ConfigureAwait(false);
            settings = await _store.ReadAsync<AppSettings>("settings", timeout.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            LogDiagnosticFailure(error);
            return new DiagnosticException(SyncDiagnosticFormatter.Format(exception, [], false, LogDiagnosticFailure));
        }

        return Capture(exception, connections.SelectMany(connection => new[] { connection.SecretCiphertext, connection.PlexAccountSecretCiphertext })
            .Concat([settings?.AiKeyCiphertext, settings?.Smtp.PasswordCiphertext]));
    }

    /// <summary>Preserves diagnostic causes and stacks while omitting all unverified exception messages.</summary>
    /// <param name="exception">The failure whose messages cannot safely be inspected.</param>
    /// <returns>A sanitized snapshot suitable for a final application logging boundary.</returns>
    public static Exception WithoutMessages(Exception exception) =>
        new DiagnosticException(SyncDiagnosticFormatter.Format(exception, [], false));

    private Exception Capture(Exception exception, IEnumerable<string?> ciphertexts)
    {
        var (credentials, readable) = ReadCredentials(ciphertexts);
        return new DiagnosticException(SyncDiagnosticFormatter.Format(exception, credentials, readable, LogDiagnosticFailure));
    }

    private (List<string> Credentials, bool Readable) ReadCredentials(IEnumerable<string?> ciphertexts)
    {
        var credentials = new List<string>();
        var readable = true;
        foreach (var ciphertext in ciphertexts.Where(value => !string.IsNullOrEmpty(value)).Distinct())
        {
            credentials.Add(ciphertext!);
            try
            {
                var plaintext = _secrets.Unprotect(ciphertext!);
                if (!string.IsNullOrEmpty(plaintext))
                {
                    credentials.Add(plaintext);
                    credentials.Add(JsonEncodedText.Encode(plaintext).ToString());
                    credentials.Add(Uri.EscapeDataString(plaintext));
                    credentials.Add(System.Net.WebUtility.UrlEncode(plaintext));
                    credentials.Add(Convert.ToBase64String(Encoding.UTF8.GetBytes(plaintext)));
                }
            }
            catch (CryptographicException error)
            {
                readable = false;
                LogDiagnosticFailure(error);
            }
        }

        return (credentials, readable);
    }

    private void LogDiagnosticFailure(Exception exception)
    {
        // Configuration or redaction failures must be visible without recursively inspecting their messages.
        _logger.LogWarning(new DiagnosticException(SyncDiagnosticFormatter.Format(exception, [], false)),
            "Exception messages were omitted because credentials or redaction could not be verified.");
    }
}
