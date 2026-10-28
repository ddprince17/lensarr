using System.Text.Json;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Validates untrusted AI proposals locally, independently of provider schema enforcement.</summary>
public static class PreservationAiResponses
{
    /// <summary>Parses a complete rule proposal and validates its conditions against imported metadata.</summary>
    /// <param name="response">The untrusted structured proposal.</param>
    /// <param name="vocabulary">The current supported metadata vocabulary.</param>
    /// <param name="statusCode">The boundary's status for invalid provider or pasted output.</param>
    /// <returns>A validated rule with its explanation and review limitations.</returns>
    public static RuleDraft Rule(JsonElement response, RuleVocabulary vocabulary, int statusCode = 400)
    {
        Object(response, ["rule", "explanation", "unresolvedTerms"], statusCode);
        var value = response.GetProperty("rule");
        Object(value, ["match", "genres", "tags", "collections", "ratings", "libraryIds", "kinds"], statusCode);
        var kinds = Strings(value.GetProperty("kinds"), 2, 10, statusCode);
        if (kinds.Any(kind => kind is not ("movie" or "series")))
        {
            throw Invalid(statusCode);
        }
        var rule = new MetadataRule
        {
            Match = Text(value.GetProperty("match"), 3, statusCode),
            Genres = Strings(value.GetProperty("genres"), 100, 1000, statusCode),
            Tags = Strings(value.GetProperty("tags"), 100, 1000, statusCode),
            Collections = Strings(value.GetProperty("collections"), 100, 1000, statusCode),
            Ratings = Strings(value.GetProperty("ratings"), 100, 1000, statusCode),
            LibraryIds = Strings(value.GetProperty("libraryIds"), 100, 1000, statusCode),
            Kinds = [.. kinds.Select(kind => kind == "movie" ? MediaKind.Movie : MediaKind.Series)]
        };
        var explanation = Text(response.GetProperty("explanation"), 4000, statusCode);
        var unresolved = Strings(response.GetProperty("unresolvedTerms"), 30, 600, statusCode);
        try
        {
            ProtectionService.Validate(rule, vocabulary);
        }
        catch (ReportingException error)
        {
            throw new ReportingException("The AI rule contains empty, unsupported or unavailable metadata conditions. Ask the AI to use the supplied vocabulary.", statusCode, error);
        }
        return new(rule, explanation.Trim(), unresolved);
    }

    /// <summary>Resolves unique slice-local title indices without accepting invented identities.</summary>
    /// <param name="response">The untrusted structured title proposal.</param>
    /// <param name="candidates">The exact catalog slice supplied with the prompt.</param>
    /// <param name="statusCode">The boundary's status for invalid provider or pasted output.</param>
    /// <returns>Validated canonical title selections and review evidence.</returns>
    public static TitleSelectionDraft Titles(JsonElement response, TitleSelectionCandidate[] candidates, int statusCode = 400)
    {
        Object(response, ["selections", "explanation", "unresolvedTerms"], statusCode);
        var choices = response.GetProperty("selections");
        if (choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() > candidates.Length)
        {
            throw Invalid(statusCode);
        }
        var selected = new HashSet<int>();
        var selections = new List<TitleSelection>();
        foreach (var choice in choices.EnumerateArray())
        {
            Object(choice, ["candidateIndex", "reason"], statusCode);
            var index = choice.GetProperty("candidateIndex");
            if (index.ValueKind != JsonValueKind.Number || !index.TryGetInt32(out var number) || number < 0 || number >= candidates.Length || !selected.Add(number))
            {
                throw new ReportingException("The AI reply contains invalid or duplicate title indices. Use only candidateIndex values from this prompt part.", statusCode);
            }
            selections.Add(new(candidates[number].Key, Text(choice.GetProperty("reason"), 600, statusCode).Trim()));
        }
        return new([.. selections], Text(response.GetProperty("explanation"), 4000, statusCode).Trim(),
            Strings(response.GetProperty("unresolvedTerms"), 30, 600, statusCode));
    }

    internal static void Object(JsonElement value, string[] properties, int statusCode = 400)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw Invalid(statusCode);
        }
        var names = value.EnumerateObject().Select(property => property.Name).ToArray();
        if (names.Length != properties.Length || names.Distinct(StringComparer.Ordinal).Count() != names.Length || properties.Except(names, StringComparer.Ordinal).Any())
        {
            throw Invalid(statusCode);
        }
    }

    private static string Text(JsonElement value, int maximum, int statusCode)
    {
        if (value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()) || value.GetString()!.Length > maximum)
        {
            throw Invalid(statusCode);
        }
        return value.GetString()!;
    }

    private static string[] Strings(JsonElement value, int maximumCount, int maximumLength, int statusCode)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > maximumCount)
        {
            throw Invalid(statusCode);
        }
        return [.. value.EnumerateArray().Select(item => Text(item, maximumLength, statusCode))];
    }

    private static ReportingException Invalid(int statusCode) =>
        new("The AI reply does not match the requested format or size limits. Return every required field with the types shown in the prompt, without extra fields.", statusCode);
}
