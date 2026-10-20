using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Integrations;

/// <summary>A provider HTTP error that retains only the status code, excluding response secrets.</summary>
/// <param name="code">The provider&apos;s HTTP status, retained without its response body.</param>
public sealed class PlatformResponseException(HttpStatusCode code)
    : ProviderHttpException(code);
