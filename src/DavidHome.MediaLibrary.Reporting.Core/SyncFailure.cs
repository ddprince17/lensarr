using System.Net;
using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Core;

internal sealed record SyncFailure(string Code, string Message, string[] Remediation)
{
    internal static SyncFailure From(Exception exception, ProviderKind kind)
    {
        var status = exception is ProviderHttpException provider ? provider.ProviderStatusCode : (exception as HttpRequestException)?.StatusCode;
        if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return new("authentication", "The provider rejected the credential or its permissions.",
                [kind == ProviderKind.Plex ? "Sign in with the Plex server owner's account again, or replace the API token." :
                    $"Verify the {kind} API key and the account's administrator permissions in Settings.",
                    "Confirm that the Base URL points to the intended service, then retry this connection."]);
        }
        if (status == HttpStatusCode.NotFound)
        {
            return new("endpoint", "The provider API endpoint was not found.",
                ["Check the Base URL and any reverse-proxy path prefix.", "Confirm that the provider and any configured history plugin are installed and up to date."]);
        }
        if (status == HttpStatusCode.TooManyRequests)
        {
            return new("rate-limit", "The provider temporarily limited API requests.",
                ["Wait before retrying. Increase the sync interval if this repeats."]);
        }
        if ((int?)status >= 500)
        {
            return new("provider-unavailable", "The provider or its reverse proxy returned a server error.",
                ["Check the provider's health and logs, then retry after it recovers."]);
        }
        return exception switch
        {
            HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError } => new("dns", "The provider's host name could not be resolved.",
                ["Check the Base URL host name and the application's Docker network or DNS settings.", "Use a host name or address reachable from inside the application container."]),
            HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } => new("tls", "A secure connection to the provider could not be established.",
                ["Check the server certificate, host name and certificate trust inside the container.", "Correct the certificate or use a valid provider address."]),
            HttpRequestException or IOException => new("connectivity", "The provider could not be reached or its response was interrupted.",
                ["Check that the provider is running and that its port is reachable from the application container.", "Verify the Base URL, Docker network and firewall, then retry."]),
            OperationCanceledException => new("timeout", "The provider did not respond before the request deadline.",
                ["Check the provider's load and network connection, then retry.", "Reduce the initial history window if a large history import repeatedly times out."]),
            JsonException => new("response-format", "The provider returned an invalid or unsupported response.",
                ["Check that the Base URL points to the API rather than a proxy sign-in page.", "Update the provider and application, then retry."]),
            ReportingException known => new("provider-configuration", known.Message.Length <= 500 ? known.Message : known.Message[..500],
                ["Review this connection's settings, library scope and provider capabilities.", "Check provider and application updates, then retry."]),
            _ => new("interrupted", "The import did not finish.", ["Inspect the application logs and retry this connection."])
        };
    }
}
