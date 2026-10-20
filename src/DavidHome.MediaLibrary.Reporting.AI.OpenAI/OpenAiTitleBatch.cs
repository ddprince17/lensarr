namespace DavidHome.MediaLibrary.Reporting.AI.OpenAI;

/// <summary>Typed AI output for a complete bounded catalog slice.</summary>
internal sealed record OpenAiTitleBatch(OpenAiTitleChoice[] Selections, string Explanation, string[] UnresolvedTerms);
