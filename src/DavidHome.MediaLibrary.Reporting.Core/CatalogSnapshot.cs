using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Core;

/// <summary>Catalog metadata without loading playback history, people, requests or cleanup workflows.</summary>
/// <param name="Connections">Connections used to determine available sources.</param>
/// <param name="Sources">Retained provider source items.</param>
/// <param name="Titles">Available reconciled movie and series titles.</param>
/// <param name="Identities">Retained canonical identities and aliases.</param>
public sealed record CatalogSnapshot(Connection[] Connections, SourceItem[] Sources, CatalogTitle[] Titles, ContentIdentity[] Identities);
