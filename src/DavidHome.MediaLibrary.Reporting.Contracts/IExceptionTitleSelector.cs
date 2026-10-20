using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Contracts;

/// <summary>Optional AI proposals for a fixed set of available movies and series.</summary>
public interface IExceptionTitleSelector
{
    /// <summary>Proposes individual titles for review without persisting a protection or changing media.</summary>
    /// <param name="prompt">The administrator's preservation request.</param>
    /// <param name="candidates">All available logical titles, containing only approved catalog metadata.</param>
    /// <param name="settings">The configured OpenAI model and protected API credential.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>Proposed keys, reasons and limitations.</returns>
    Task<TitleSelectionDraft> SelectAsync(string prompt, IReadOnlyList<TitleSelectionCandidate> candidates, AppSettings settings, CancellationToken ct);
}
