using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.AI.OpenAI;

/// <summary>Proposes explicit titles using every catalog entry and locally validated Structured Outputs.</summary>
/// <param name="client">The injected factory-managed typed HTTP client.</param>
/// <param name="secrets">The application's protected OpenAI API credential.</param>
public sealed class OpenAiTitleSelector(HttpClient client, ISecretProtector secrets) : IExceptionTitleSelector
{
    private readonly OpenAiStructuredResponse _responses = new(client, secrets);

    /// <inheritdoc />
    public async Task<TitleSelectionDraft> SelectAsync(string prompt, IReadOnlyList<TitleSelectionCandidate> candidates, AppSettings settings, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        PreservationAiPrompts.ValidatePrompt(prompt);
        OpenAiStructuredResponse.Validate(settings);
        if (candidates.Count == 0)
        {
            return new([], "There are no available movies or TV series to review.", []);
        }

        var batches = PreservationAiPrompts.TitleBatches(candidates);
        var results = new TitleSelectionDraft[batches.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, batches.Length), new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = ct },
            async (index, token) => results[index] = await SelectBatchAsync(prompt, batches[index], settings, batches.Length > 1, token).ConfigureAwait(false)).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return new TitleSelectionDraft([.. results.SelectMany(result => result.Selections).DistinctBy(selection => selection.ItemKey)],
            string.Join("\n", results.Select(result => result.Explanation).Distinct()).Trim(),
            [.. results.SelectMany(result => result.UnresolvedTerms).Distinct(StringComparer.OrdinalIgnoreCase)]);
    }

    private async Task<TitleSelectionDraft> SelectBatchAsync(string prompt, TitleSelectionCandidate[] candidates, AppSettings settings, bool multipleBatches, CancellationToken ct)
    {
        var definition = PreservationAiPrompts.Titles(prompt, candidates, multipleBatches);
        var response = await _responses.GenerateAsync<JsonElement>(settings, definition.Instructions, definition.Input,
            definition.SchemaName, definition.Schema, definition.MaximumOutputTokens, ct).ConfigureAwait(false);
        return PreservationAiResponses.Titles(response, candidates, 502);
    }
}
