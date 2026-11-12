using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

internal static class ReportingTvSearch
{
    internal static async Task<(string Full, string Own)> ExpressionsAsync(SqliteConnection connection, SqliteTransaction transaction,
        TvSearchQuery query, CancellationToken ct)
    {
        if (!query.HasTerms)
        {
            return ("", "");
        }
        var words = new HashSet<string>(StringComparer.Ordinal);
        var prefixes = query.Terms.Where(term => term.Length is >= 3 and <= 64).SelectMany(Prefixes).Distinct(StringComparer.Ordinal).Take(192).ToArray();
        if (prefixes.Length > 0)
        {
            await using var command = ReportingDb.Command(connection, transaction, "");
            var branches = prefixes.Select((prefix, index) =>
            {
                command.Parameters.AddWithValue("$prefix" + index, prefix.ToLowerInvariant());
                command.Parameters.AddWithValue("$end" + index, prefix.ToLowerInvariant() + char.MaxValue);
                return "SELECT term FROM (SELECT term FROM reporting_tv_discovery_words WHERE col='terms' AND term>=$prefix" + index + " AND term<$end" + index + " LIMIT 64)";
            });
            command.CommandText = string.Join(" UNION ALL ", branches);
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                words.Add(reader.GetString(0).ToUpperInvariant());
            }
        }
        var groups = query.Terms.Select(term =>
        {
            var alternatives = words.Where(word => term.Any(char.IsLetter) && word != term && TvSearchParser.Near(term, word)).Order(StringComparer.Ordinal).Take(16);
            return "(" + string.Join(" OR ", alternatives.Select(Quote).Prepend(Quote(term) + "*")) + ")";
        }).ToArray();
        var full = "terms: (" + string.Join(" AND ", groups) + ")";
        if (query.Compact.Length > 0)
        {
            full = "(" + full + " OR compact: " + Quote(query.Compact) + "*)";
        }
        return (full, "own_terms: (" + string.Join(" OR ", groups) + ")");
    }

    private static IEnumerable<string> Prefixes(string term)
    {
        yield return term[..2];
        yield return string.Concat(term[0], term[2]);
        yield return string.Concat(term[1], term[0]);
        yield return string.Concat(term[1], term[2]);
        // Bound dictionary expansion globally; it is never a cap on catalog matches or browse rows.
        for (var letter = 'A'; letter <= 'Z'; letter++)
        {
            yield return string.Concat(term[0], letter);
            yield return string.Concat(letter, term[1]);
            yield return string.Concat(letter, term[0]);
        }
    }

    private static string Quote(string term) => "\"" + term.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}
