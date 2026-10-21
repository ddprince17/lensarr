using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Core;

/// <summary>Validates and evaluates manual and metadata-based cleanup exceptions locally.</summary>
public static class ProtectionService
{
    /// <summary>The maximum number of nodes in one metadata expression.</summary>
    public const int MaximumConditions = 100;
    /// <summary>The maximum nesting depth, counting the root expression as depth one.</summary>
    public const int MaximumConditionDepth = 6;

    /// <summary>Evaluates explicit nested groups, retaining the semantics of legacy any/all rules.</summary>
    /// <param name="rule">Metadata predicates to validate or evaluate locally.</param>
    /// <param name="item">The catalog title or source item being evaluated or verified.</param>
    /// <returns>Whether the title matches the expression, or the legacy conditions and their media-kind restriction.</returns>
    public static bool Matches(MetadataRule rule, CatalogTitle item)
    {
        if (rule.Expression is not null)
        {
            var count = 0;
            return MatchCondition(rule.Expression, item, 1, ref count);
        }
        if (rule.Kinds.Length > 0 && !rule.Kinds.Contains(item.Kind))
        {
            return false;
        }
        var checks = new List<bool>();
        Add(rule.Genres, item.Genres);
        Add(rule.Tags, item.Tags);
        Add(rule.Collections, item.Collections);
        Add(rule.Ratings, item.Ratings);
        Add(rule.LibraryIds, item.LibraryIds);
        return checks.Count == 0 ? rule.Kinds.Length > 0 : rule.Match == "all" ? checks.All(x => x) : checks.Any(x => x);
        void Add(string[] selected, string[] actual)
        {
            if (selected.Length > 0)
            {
                checks.Add(selected.Intersect(actual, StringComparer.OrdinalIgnoreCase).Any());
            }
        }
    }

    /// <summary>Finds active manual or metadata exceptions for a title, including retained identity aliases.</summary>
    /// <param name="item">The catalog title or source item being evaluated or verified.</param>
    /// <param name="protections">Persisted manual exceptions and metadata rules.</param>
    /// <param name="now">The current evaluation or observation timestamp.</param>
    /// <returns>Names of currently applicable preservation exceptions.</returns>
    public static string[] Reasons(CatalogTitle item, IEnumerable<Protection> protections, DateTimeOffset now) =>
    [
        .. protections.Where(x => x.ExpiresAt is null || x.ExpiresAt > now)
            .Where(x => x.ItemKey == item.Key || x.ItemKey is not null && item.Aliases.Contains(x.ItemKey) ||
                        (x.ItemKeys ?? []).Any(key => key == item.Key || item.Aliases.Contains(key)) ||
                        x.Rule is not null && Matches(x.Rule, item)).Select(x => x.Name)
    ];

    /// <summary>Combines legacy single-title exceptions with explicit grouped title selections.</summary>
    /// <param name="protection">The saved preservation entry.</param>
    /// <returns>Distinct explicit title keys, including any legacy key.</returns>
    public static string[] ItemKeys(Protection protection) =>
    [
        .. (protection.ItemKeys ?? [])
        .Concat(protection.ItemKey is null ? [] : [protection.ItemKey]).Distinct()
    ];

    /// <summary>Extracts supported local metadata values for rule editing and AI interpretation.</summary>
    /// <param name="titles">Logical catalog titles supplying the supported metadata vocabulary.</param>
    /// <param name="connections">Optional connection names used to distinguish libraries with the same name.</param>
    /// <returns>Distinct supported genre, tag, collection, rating and library values.</returns>
    public static RuleVocabulary Vocabulary(IEnumerable<CatalogTitle> titles, IEnumerable<Connection>? connections = null)
    {
        var all = titles.ToArray();
        var servers = (connections ?? []).ToDictionary(connection => connection.Id, connection => connection.Name);
        var libraries = all.SelectMany(title => title.Sources).DistinctBy(source => source.ConnectionId + ":" + source.LibraryId).ToArray();
        var duplicateNames = libraries.GroupBy(source => source.LibraryName, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new RuleVocabulary(All(x => x.Genres), All(x => x.Tags), All(x => x.Collections), All(x => x.Ratings), All(x => x.LibraryIds))
        {
            LibraryNames = libraries.ToDictionary(source => source.ConnectionId + ":" + source.LibraryId,
                source => duplicateNames.Contains(source.LibraryName) ? source.LibraryName + " · " + servers.GetValueOrDefault(source.ConnectionId, source.ConnectionId) : source.LibraryName)
        };
        string[] All(Func<CatalogTitle, string[]> selector) => [.. all.SelectMany(selector).Distinct(StringComparer.OrdinalIgnoreCase).Order()];
    }

    /// <summary>Rejects empty rules, unsupported operators and values absent from the local vocabulary.</summary>
    /// <param name="rule">Metadata predicates to validate or evaluate locally.</param>
    /// <param name="vocabulary">Supported metadata values from the current local library.</param>
    public static void Validate(MetadataRule rule, RuleVocabulary vocabulary)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(vocabulary);
        if (rule.Match is not ("any" or "all") || rule.Kinds.Any(x => x is not (MediaKind.Movie or MediaKind.Series)))
        {
            throw new ReportingException("Use any/all matching and whole movie/series kinds.");
        }
        var legacyConditions = rule.Genres.Length + rule.Tags.Length + rule.Collections.Length + rule.Ratings.Length + rule.LibraryIds.Length + rule.Kinds.Length;
        if (rule.Expression is not null)
        {
            if (legacyConditions > 0)
            {
                throw new ReportingException("Use either a grouped expression or legacy metadata selections, not both.");
            }

            var count = 0;
            ValidateCondition(rule.Expression, vocabulary, 1, ref count);
            return;
        }
        if (legacyConditions == 0)
        {
            throw new ReportingException("Choose at least one metadata condition.");
        }
        Check(rule.Genres, vocabulary.Genres);
        Check(rule.Tags, vocabulary.Tags);
        Check(rule.Collections, vocabulary.Collections);
        Check(rule.Ratings, vocabulary.Ratings);
        Check(rule.LibraryIds, vocabulary.LibraryIds);
        void Check(string[] values, string[] allowed)
        {
            if (values.Length > 100 || values.Except(allowed, StringComparer.OrdinalIgnoreCase).Any())
            {
                throw new ReportingException("The rule contains values that are not present in the library metadata.");
            }
        }
    }

    private static void ValidateCondition(MetadataCondition? node, RuleVocabulary vocabulary, int depth, ref int count)
    {
        if (node is null || depth > MaximumConditionDepth || ++count > MaximumConditions)
        {
            throw new ReportingException($"Use at most {MaximumConditions} conditions and {MaximumConditionDepth} levels of grouping.");
        }

        if (node.Conditions is null)
        {
            throw new ReportingException("Condition groups must contain a list of conditions.");
        }

        if (node.Field is null)
        {
            if (node.Value is not null || node.Match is not ("all" or "any") || node.Conditions.Length == 0)
            {
                throw new ReportingException("Each group needs AND or OR and at least one condition.");
            }

            foreach (var child in node.Conditions)
            {
                ValidateCondition(child, vocabulary, depth + 1, ref count);
            }

            return;
        }
        if (node.Match is not null || node.Conditions.Length > 0 || string.IsNullOrWhiteSpace(node.Value) || node.Value.Length > 1000)
        {
            throw new ReportingException("Each condition needs one metadata field and one exact value.");
        }

        var allowed = node.Field switch
        {
            "genre" => vocabulary.Genres,
            "tag" => vocabulary.Tags,
            "collection" => vocabulary.Collections,
            "rating" => vocabulary.Ratings,
            "library" => vocabulary.LibraryIds,
            "kind" => ["movie", "series"],
            _ => throw new ReportingException("Choose Genre, Tag, Collection, Rating, Library or Media type.")
        };
        if (!allowed.Contains(node.Value, StringComparer.OrdinalIgnoreCase))
        {
            throw new ReportingException("The rule contains values that are not present in the library metadata.");
        }
    }

    private static bool MatchCondition(MetadataCondition node, CatalogTitle item, int depth, ref int count)
    {
        if (depth > MaximumConditionDepth || ++count > MaximumConditions)
        {
            count = MaximumConditions + 1;
            return false;
        }
        if (node.Field is not null)
        {
            var actual = node.Field switch
            {
                "genre" => item.Genres,
                "tag" => item.Tags,
                "collection" => item.Collections,
                "rating" => item.Ratings,
                "library" => item.LibraryIds,
                "kind" => [item.Kind.ToString()],
                _ => []
            };
            return node.Value is not null && actual.Contains(node.Value, StringComparer.OrdinalIgnoreCase);
        }
        if (node.Conditions is null || node.Conditions.Length == 0 || node.Match is not ("all" or "any"))
        {
            return false;
        }
        // Evaluate each bounded child so limits cannot be bypassed by short-circuiting a malformed saved expression.
        var result = node.Match == "all";
        foreach (var child in node.Conditions)
        {
            var matches = child is not null && MatchCondition(child, item, depth + 1, ref count);
            if (count > MaximumConditions)
            {
                return false;
            }

            result = node.Match == "all" ? result && matches : result || matches;
        }
        return result;
    }
}
