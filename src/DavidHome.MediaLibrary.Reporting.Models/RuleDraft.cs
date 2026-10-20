namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>An AI-proposed metadata rule with its explanation and unresolved terms for human review.</summary>
/// <param name="Rule">The metadata rule evaluated locally, or null for a manual title exception.</param>
/// <param name="Explanation">The interpretation of an AI rule proposal shown before administrator review.</param>
/// <param name="UnresolvedTerms">Prompt terms that could not be safely mapped to supported local metadata.</param>
public record RuleDraft(
    MetadataRule Rule,
    string Explanation,
    string[] UnresolvedTerms);
