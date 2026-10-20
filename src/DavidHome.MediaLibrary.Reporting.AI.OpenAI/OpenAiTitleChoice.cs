namespace DavidHome.MediaLibrary.Reporting.AI.OpenAI;

/// <summary>A schema-constrained request-local title index and its review explanation.</summary>
internal sealed record OpenAiTitleChoice(int CandidateIndex, string Reason);
