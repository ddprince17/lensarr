using System.Diagnostics;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Core;

/// <summary>Formats bounded exception evidence without persisting credentials or upstream payloads.</summary>
internal static partial class SyncDiagnosticFormatter
{
    internal const int MaximumLength = 16_384;
    private const int MaximumExceptions = 6;

    internal static string Format(Exception exception, Connection connection, ISecretProtector protector)
    {
        var credentials = new List<string>();
        var readable = true;
        foreach (var ciphertext in new[] { connection.SecretCiphertext, connection.PlexAccountSecretCiphertext })
        {
            if (string.IsNullOrEmpty(ciphertext))
            {
                continue;
            }

            credentials.Add(ciphertext);
            try
            {
                var plaintext = protector.Unprotect(ciphertext);
                if (!string.IsNullOrEmpty(plaintext))
                {
                    credentials.Add(plaintext);
                    credentials.Add(JsonEncodedText.Encode(plaintext).ToString());
                    credentials.Add(Uri.EscapeDataString(plaintext));
                    credentials.Add(System.Net.WebUtility.UrlEncode(plaintext));
                    credentials.Add(Convert.ToBase64String(Encoding.UTF8.GetBytes(plaintext)));
                }
            }
            catch (CryptographicException)
            {
                // Without the key ring, omit messages rather than risk exposing an unknown credential.
                readable = false;
            }
        }

        var output = new StringBuilder();
        var pending = new Queue<Exception>();
        var visited = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        pending.Enqueue(exception);
        while (pending.Count > 0 && visited.Count < MaximumExceptions)
        {
            var current = pending.Dequeue();
            if (!visited.Add(current))
            {
                continue;
            }

            if (output.Length > 0)
            {
                output.AppendLine().AppendLine("Caused by:");
            }

            output.AppendLine(current.GetType().FullName);
            output.AppendLine(readable ? Sanitize(current.Message, credentials) : "Message omitted because saved credentials could not be checked.");
            output.AppendLine($"HResult: 0x{current.HResult:X8}");
            if (current is ProviderHttpException provider)
            {
                output.AppendLine($"HTTP status: {(int)provider.ProviderStatusCode} ({provider.ProviderStatusCode})");
            }

            if (current is HttpRequestException http)
            {
                if (http.StatusCode is { } status)
                {
                    output.AppendLine($"HTTP status: {(int)status} ({status})");
                }

                output.AppendLine($"HTTP request error: {http.HttpRequestError}");
            }
            if (current is SocketException socket)
            {
                output.AppendLine($"Socket error: {socket.SocketErrorCode} (native code {socket.NativeErrorCode})");
            }

            var trace = new StackTrace(current, false).ToString();
            if (!string.IsNullOrWhiteSpace(trace))
            {
                output.AppendLine("Stack trace:").AppendLine(Sanitize(trace, credentials));
            }

            if (current is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions.Take(MaximumExceptions))
                {
                    pending.Enqueue(inner);
                }
            }
            else if (current.InnerException is { } inner)
            {
                pending.Enqueue(inner);
            }

            if (output.Length >= MaximumLength)
            {
                break;
            }
        }
        if (pending.Count > 0 || output.Length > MaximumLength)
        {
            const string suffix = "\n[Additional exception details omitted.]";
            if (output.Length > MaximumLength - suffix.Length)
            {
                output.Length = MaximumLength - suffix.Length;
            }

            output.Append(suffix);
        }
        return output.ToString().TrimEnd();
    }

    private static string Sanitize(string value, List<string> credentials)
    {
        // Do not truncate input before scrubbing: a partial credential could otherwise survive.
        if (value.Length > 8192)
        {
            return "[Text omitted because it exceeded the diagnostic limit.]";
        }

        try
        {
            foreach (var credential in credentials.Distinct().OrderByDescending(item => item.Length))
            {
                value = value.Replace(credential, "[redacted]", StringComparison.Ordinal);
            }

            value = Url().Replace(value, match =>
            {
                if (!Uri.TryCreate(match.Value, UriKind.Absolute, out var uri))
                {
                    return "[URL redacted]";
                }

                return new UriBuilder(uri) { UserName = "", Password = "", Query = "", Fragment = "" }.Uri.GetLeftPart(UriPartial.Path);
            });
            value = Query().Replace(value, "?[redacted]");
            value = Authorization().Replace(value, "$1[redacted]");
            value = Credential().Replace(value, "$1[redacted]");
            return Controls().Replace(value, "");
        }
        catch (RegexMatchTimeoutException)
        {
            return "[Text omitted because credential redaction could not finish.]";
        }
    }

    [GeneratedRegex("https?://[^\\s<>\\\"']+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex Url();
    [GeneratedRegex("[?#][^\\s<>\\\"']+", RegexOptions.CultureInvariant, 100)]
    private static partial Regex Query();
    [GeneratedRegex("((?:authorization\\s*[:=]\\s*|\\b(?:bearer|basic)\\s+))[^\\r\\n]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex Authorization();
    [GeneratedRegex("((?:[\\\"']?)(?:x-plex-token|x-emby-token|x-api-key|api[_-]?key|access[_-]?token|refresh[_-]?token|token|password|secret)(?:[\\\"']?)\\s*[:=]\\s*)(?:\\\"[^\\\"\\r\\n]*\\\"|'[^'\\r\\n]*'|[^\\s,;\\\"'}\\]&]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex Credential();
    [GeneratedRegex("[\\x00-\\x08\\x0B\\x0C\\x0E-\\x1F\\x7F]", RegexOptions.CultureInvariant, 100)]
    private static partial Regex Controls();
}
