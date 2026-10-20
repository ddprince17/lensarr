namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>A reviewable AI selection that does not create or modify a preservation rule.</summary>
/// <param name="Selections">Titles proposed from the supplied local catalog.</param>
/// <param name="Explanation">The selection approach and limitations.</param>
/// <param name="UnresolvedTerms">Prompt concepts that need further administrator review.</param>
public sealed record TitleSelectionDraft(TitleSelection[] Selections, string Explanation, string[] UnresolvedTerms);
