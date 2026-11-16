using System.Security.Cryptography;
using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.AspNetCore.DataProtection;

namespace DavidHome.Lensarr.Security;

/// <summary>Separates private mail and cursor cryptographic purposes using the durable application key ring.</summary>
/// <param name="provider">The application Data Protection provider.</param>
/// <param name="logger">Reports rejected protected input without exposing its contents.</param>
public sealed class NoticeProtection(IDataProtectionProvider provider, ILogger<NoticeProtection> logger) : INoticeProtection
{
    private readonly IDataProtector _mail = provider.CreateProtector("Lensarr.NoticeMail.v1");
    private readonly IDataProtector _cursor = provider.CreateProtector("Lensarr.NoticeCursor.v1");
    private readonly ILogger<NoticeProtection> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    /// <inheritdoc />
    public string ProtectMail(NoticeMailContent content) => _mail.Protect(JsonSerializer.Serialize(content, ModelJson.Options));

    /// <inheritdoc />
    public NoticeMailContent ReadMail(string ciphertext) =>
        JsonSerializer.Deserialize<NoticeMailContent>(_mail.Unprotect(ciphertext), ModelJson.Options)
        ?? throw new CryptographicException("The prepared notice mail could not be read.");

    /// <inheritdoc />
    public string ProtectCursor(PublicNoticeCursor cursor) => _cursor.Protect(JsonSerializer.Serialize(cursor, ModelJson.Options));

    /// <inheritdoc />
    public PublicNoticeCursor? ReadCursor(string ciphertext)
    {
        if (ciphertext.Length > 4096)
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize<PublicNoticeCursor>(_cursor.Unprotect(ciphertext), ModelJson.Options);
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException)
        {
            _logger.LogDebug(ExceptionDiagnostics.WithoutMessages(exception), "A private notice paging cursor was rejected.");
            return null;
        }
    }
}
