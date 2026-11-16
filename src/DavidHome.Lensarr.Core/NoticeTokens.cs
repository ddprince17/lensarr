using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Creates opaque read-only secrets and deterministic privacy/search bindings without logging their values.</summary>
public static class NoticeTokens
{
    /// <summary>Creates a cryptographically random 256-bit URL-fragment bearer.</summary>
    /// <returns>The opaque bearer, which must only be persisted in protected mail.</returns>
    public static string Create() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Hashes a canonical-length bearer for indexed lookup, rejecting unsupported input.</summary>
    /// <param name="token">The untrusted bearer.</param>
    /// <returns>The token hash, or null for malformed input.</returns>
    public static string? Hash(string token) => token.Length == 43 && token.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_')
        ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))) : null;

    /// <summary>Compares fixed-size fingerprints without value-dependent comparisons.</summary>
    /// <param name="first">The expected fingerprint.</param>
    /// <param name="second">The current fingerprint.</param>
    /// <returns>Whether both fingerprints match.</returns>
    public static bool Equal(string first, string second) => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(first), Encoding.UTF8.GetBytes(second));

    /// <summary>Captures the recipient's current privacy and delivery preferences, excluding display-only changes.</summary>
    /// <param name="person">The canonical recipient.</param>
    /// <returns>A non-secret fingerprint; any relevant preference change revokes the old grant.</returns>
    public static string Preferences(Person person)
    {
        var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            person.Id,
            person.Email,
            person.MergedIntoId,
            person.ReportEnabled,
            person.LibraryAccessConfirmed,
            libraries = person.AllowedLibraryIds.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray()
        }, ModelJson.Options)));
        return person.LibraryAccessInvalidatedAt is null ? fingerprint : Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(fingerprint + ":" + person.LibraryAccessInvalidatedAt.Value.ToString("O"))));
    }

    /// <summary>Normalizes bounded word-prefix search without allowing FTS operators.</summary>
    /// <param name="search">The single global search input.</param>
    /// <returns>Normalized words, or a nonmatching sentinel for punctuation-only input.</returns>
    public static string Search(string? search)
    {
        search = search?.Trim() ?? "";
        if (search.Length > 200 || search.Any(character => char.IsControl(character) && !char.IsWhiteSpace(character)))
        {
            throw new ReportingException("Use at most 200 characters in the planned-item search.");
        }
        var words = Regex.Matches(search.Normalize(NormalizationForm.FormKC), @"[\p{L}\p{N}]+")
            .Select(match => match.Value.ToLowerInvariant()).Distinct(StringComparer.Ordinal).ToArray();
        if (words.Length > 16)
        {
            throw new ReportingException("Use at most 16 words in the planned-item search.");
        }
        return words.Length == 0 && search.Length > 0 ? "\0" : string.Join(' ', words);
    }
}
