namespace DavidHome.MediaLibrary.Reporting.AI.OpenAI;

/// <summary>The Responses API completion state and optional output entries.</summary>
internal sealed record OpenAiResponse(string Status, OpenAiOutput?[]? Output = null);
