using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Core;

/// <summary>Resolves explicit preservation selections while retaining unavailable titles and identity aliases.</summary>
public static class PreservationTitles
{
    /// <summary>The maximum number of explicit titles in one reviewed preservation rule.</summary>
    public const int MaximumTitles = 5000;

    /// <summary>Validates the size and shape of explicit title identifiers.</summary>
    /// <param name="keys">The requested identifiers, before catalog resolution.</param>
    public static void Validate(string[] keys)
    {
        if (keys is null || keys.Length > MaximumTitles || keys.Any(key => string.IsNullOrWhiteSpace(key) || key.Length > 200))
        {
            throw new ReportingException($"Choose up to {MaximumTitles} valid individual titles.");
        }
    }

    /// <summary>Returns canonical or retained display metadata without making unavailable selections disappear.</summary>
    /// <param name="snapshot">The current library and retained source identities.</param>
    /// <param name="keys">The requested canonical keys or aliases.</param>
    /// <returns>Distinct resolved title labels, including unavailable placeholders when necessary.</returns>
    public static PreservationTitle[] Resolve(CatalogSnapshot snapshot, IEnumerable<string> keys)
    {
        var available = snapshot.Titles.SelectMany(title => title.Aliases.Append(title.Key).Select(key => (key, title)))
            .GroupBy(entry => entry.key).ToDictionary(group => group.Key, group => group.First().title);
        var identities = snapshot.Identities.SelectMany(identity => identity.Aliases.Append(identity.Id).Select(key => (key, identity)))
            .GroupBy(entry => entry.key).ToDictionary(group => group.Key, group => group.First().identity);
        var sources = snapshot.Sources.ToDictionary(item => item.Id);
        return
        [
            .. keys.Distinct().Select(key =>
            {
                if (available.TryGetValue(key, out var title))
                {
                    return new PreservationTitle(title.Key, title.Title, title.Kind, title.Year, true);
                }
                var identity = identities.GetValueOrDefault(key);
                var source = identity?.SourceItemIds.Select(id => sources.GetValueOrDefault(id)).FirstOrDefault(item => item is not null);
                return new PreservationTitle(identity?.Id ?? key, source?.Title ?? "Unavailable title", source?.Kind ?? identity?.Kind, source?.Year, false);
}).DistinctBy(title => title.Key)
        ];
    }

    /// <summary>Resolves selections from an existing complete reporting snapshot.</summary>
    /// <param name="snapshot">The complete reporting snapshot.</param>
    /// <param name="keys">The requested canonical keys or aliases.</param>
    /// <returns>Distinct title labels, retaining unavailable selections.</returns>
    public static PreservationTitle[] Resolve(LibrarySnapshot snapshot, IEnumerable<string> keys) =>
        Resolve(new CatalogSnapshot(snapshot.Connections, snapshot.Sources, snapshot.Titles, snapshot.Identities), keys);
}
