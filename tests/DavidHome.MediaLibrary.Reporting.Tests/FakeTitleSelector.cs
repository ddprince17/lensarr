using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Tests;

internal sealed class FakeTitleSelector : IExceptionTitleSelector
{
    public IReadOnlyList<TitleSelectionCandidate> Candidates { get; private set; } = [];
    public AppSettings? Settings { get; private set; }
    public int Calls { get; private set; }
    public TitleSelectionDraft Draft { get; set; } = new([], "No matches", []);
    public Task<TitleSelectionDraft> SelectAsync(string prompt, IReadOnlyList<TitleSelectionCandidate> candidates, AppSettings settings, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Calls++;
        Candidates = candidates;
        Settings = settings;
        return Task.FromResult(Draft);
    }
}
