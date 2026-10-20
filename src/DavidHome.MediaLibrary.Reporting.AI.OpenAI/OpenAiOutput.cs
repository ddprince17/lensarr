namespace DavidHome.MediaLibrary.Reporting.AI.OpenAI;

/// <summary>An output entry; reasoning entries can omit message content.</summary>
internal sealed record OpenAiOutput(OpenAiContent?[]? Content = null);
