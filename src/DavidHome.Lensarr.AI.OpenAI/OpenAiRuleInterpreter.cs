using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.AI.OpenAI;

/// <summary>Uses strict-schema OpenAI Responses to propose metadata rules without action tools.</summary>
/// <param name="client">The injected typed HTTP client with credential-safe handlers.</param>
/// <param name="secrets">Persistent application secret protection.</param>
public sealed class OpenAiRuleInterpreter(HttpClient client, ISecretProtector secrets) : IExceptionRuleInterpreter
{
    private readonly OpenAiStructuredResponse _responses = new(client, secrets);

    /// <inheritdoc />
    public async Task<RuleDraft> InterpretAsync(string prompt, RuleVocabulary vocabulary, AppSettings settings, CancellationToken ct)
    {
        OpenAiStructuredResponse.Validate(settings);
        var definition = PreservationAiPrompts.Rule(prompt, vocabulary);
        var response = await _responses.GenerateAsync<JsonElement>(settings, definition.Instructions, definition.Input,
            definition.SchemaName, definition.Schema, definition.MaximumOutputTokens, ct).ConfigureAwait(false);
        return PreservationAiResponses.Rule(response, vocabulary, 502);
    }
}
