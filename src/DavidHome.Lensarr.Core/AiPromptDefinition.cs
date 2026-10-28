using System.Text.Json;

namespace DavidHome.Lensarr.Core;

/// <summary>A provider-independent preservation prompt and its required response schema.</summary>
/// <param name="Instructions">Instructions separated from untrusted user and catalog data.</param>
/// <param name="Input">The serialized request and permitted library context.</param>
/// <param name="SchemaName">The structured response's name.</param>
/// <param name="Schema">The required JSON response shape.</param>
/// <param name="MaximumOutputTokens">The connected provider's output budget.</param>
public sealed record AiPromptDefinition(string Instructions, string Input, string SchemaName, JsonElement Schema, int MaximumOutputTokens);
