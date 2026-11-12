using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Parses bounded TV discovery text without manufacturing canonical identity relationships.</summary>
public static partial class TvSearchParser
{
    /// <summary>Parses season/episode syntax and normalizes remaining discovery words.</summary>
    /// <param name="text">At most 300 characters of raw user search text.</param>
    /// <returns>Order-independent words and optional exact coordinate filters.</returns>
    public static TvSearchQuery Parse(string? text)
    {
        if (text?.Length > 300)
        {
            throw new ReportingException("Search text must be at most 300 characters.");
        }
        int? season = null;
        int? episode = null;
        var remaining = ScopePattern().Replace(text ?? "", match =>
        {
            var parsedSeason = int.Parse(match.Groups["season"].Value, CultureInfo.InvariantCulture);
            var parsedEpisode = match.Groups["episode"].Success ? int.Parse(match.Groups["episode"].Value, CultureInfo.InvariantCulture) : (int?)null;
            if (season is not null && season != parsedSeason || episode is not null && parsedEpisode is not null && episode != parsedEpisode || parsedEpisode == 0)
            {
                throw new ReportingException("Choose one nonnegative season and one positive episode per search.");
            }
            season = parsedSeason;
            episode ??= parsedEpisode;
            return " ";
        });
        var terms = Normalize(remaining).Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).ToArray();
        if (terms.Length > 24)
        {
            throw new ReportingException("Use at most 24 search terms.");
        }
        return new() { Terms = terms, Compact = Compact(remaining), SeasonNumber = season, EpisodeNumber = episode };
    }

    /// <summary>Normalizes case, punctuation, diacritics and standalone conjunctions for indexed discovery.</summary>
    /// <param name="text">Retained display metadata or bounded search text.</param>
    /// <returns>Space-separated normalized words.</returns>
    public static string Normalize(string? text)
    {
        var builder = new StringBuilder();
        foreach (var rune in (text ?? "").Normalize(NormalizationForm.FormKD).EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }
            builder.Append(Rune.IsLetterOrDigit(rune) ? Rune.ToUpperInvariant(rune).ToString() : " ");
        }
        return string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(word => word != "AND"));
    }

    /// <summary>Creates a joined-name search alternative without changing stored title identities.</summary>
    /// <param name="text">The display name or raw title portion of a search.</param>
    /// <returns>A compact normalized name used only for discovery matching.</returns>
    public static string Compact(string? text) => Normalize(text).Replace(" ", "", StringComparison.Ordinal).Replace("AND", "", StringComparison.Ordinal);

    /// <summary>Tests one bounded typo or transposition for candidate dictionary words.</summary>
    /// <param name="query">A normalized query term.</param>
    /// <param name="candidate">A normalized indexed dictionary word.</param>
    /// <returns>Whether at most one insertion, deletion, substitution or adjacent transposition is needed.</returns>
    public static bool Near(string query, string candidate)
    {
        if (query.Length is < 3 or > 64 || candidate.Length is < 3 or > 64 || Math.Abs(query.Length - candidate.Length) > 1)
        {
            return query == candidate;
        }
        var a = 0;
        var b = 0;
        var edits = 0;
        while (a < query.Length && b < candidate.Length)
        {
            if (query[a] == candidate[b])
            {
                a++;
                b++;
                continue;
            }
            if (++edits > 1)
            {
                return false;
            }
            if (query.Length == candidate.Length && a + 1 < query.Length && query[a] == candidate[b + 1] && query[a + 1] == candidate[b])
            {
                a += 2;
                b += 2;
            }
            else if (query.Length > candidate.Length)
            {
                a++;
            }
            else if (candidate.Length > query.Length)
            {
                b++;
            }
            else
            {
                a++;
                b++;
            }
        }
        return edits + query.Length - a + candidate.Length - b <= 1;
    }

    [GeneratedRegex(@"season\s*(?<season>[0-9]{1,4})(?:\s*(?:episode|e)\s*(?<episode>[0-9]{1,4}))?|(?<![\p{L}\p{N}])s\s*(?<season>[0-9]{1,4})(?:\s*e\s*(?<episode>[0-9]{1,4}))?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ScopePattern();
}
