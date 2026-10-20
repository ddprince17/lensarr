namespace DavidHome.MediaLibrary.Reporting.AI.OpenAI;

/// <summary>A message content entry, including output text or a refusal.</summary>
internal sealed record OpenAiContent(string Type, string? Text = null);
