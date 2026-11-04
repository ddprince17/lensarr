using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Reads and reconciles logical titles while preserving source and physical-file identities.</summary>
/// <param name="store">Transactional application document persistence.</param>
public sealed class CatalogService(IReportingStore store)
{
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    /// <summary>Reads catalog metadata without loading historical playback, people or workflow documents.</summary>
    /// <param name="cancellationToken">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>Available titles, retained source metadata and identity aliases.</returns>
    public async Task<CatalogSnapshot> ReadCatalogAsync(CancellationToken cancellationToken = default)
    {
        var connections = await _store.ReadAllAsync<Connection>(cancellationToken).ConfigureAwait(false);
        var sources = await _store.ReadAllAsync<SourceItem>(cancellationToken).ConfigureAwait(false);
        var identities = await _store.ReadAllAsync<ContentIdentity>(cancellationToken).ConfigureAwait(false);
        return BuildCatalog(connections, sources, identities);
    }

    /// <summary>Builds catalog metadata from a bounded set of source identities.</summary>
    public static CatalogSnapshot BuildCatalog(Connection[] connections, SourceItem[] sources, ContentIdentity[] identities)
    {
        var connectionMap = connections.ToDictionary(x => x.Id);
        var sourceMap = sources.ToDictionary(x => x.Id);
        var enabled = connections.Where(x => x.Enabled).Select(x => x.Id).ToHashSet();
        var episodes = sources.Where(source => source.Available && source.Kind == MediaKind.Episode)
            .ToLookup(source => (source.ConnectionId, source.SeriesExternalId));
        var titles = new List<CatalogTitle>();
        foreach (var identity in identities)
        {
            var roots = identity.SourceItemIds.Where(sourceMap.ContainsKey).Select(x => sourceMap[x])
                .Where(x => x.Available && enabled.Contains(x.ConnectionId)).ToArray();
            if (roots.Length == 0)
            {
                continue;
            }
            var parentIds = roots.Select(source => (source.ConnectionId, (string?)source.ExternalId)).Distinct();
            var leaves = identity.Kind == MediaKind.Movie ? roots :
            [
                .. parentIds.SelectMany(parent => episodes[parent])
                    .OrderBy(source => source.Id, StringComparer.Ordinal)
            ];
            var assets = new TitleAssetIdentity(identity.Id, leaves, connectionMap);
            var files = leaves.SelectMany(item => item.Files.Select(file =>
            {
                var key = assets.Key(item, file, out var mapped);
                return (Item: item, File: file, Key: key, Mapped: mapped);
            })).ToArray();
            var groups = files.GroupBy(x => x.Key).ToArray();
            var consistent = groups.All(x => x.Select(f => f.File.SizeBytes).Where(s => s.HasValue).Distinct().Count() <= 1);
            var metadataConsistent = roots.SelectMany(x => x.ProviderIds).Where(x => !string.IsNullOrWhiteSpace(x.Value))
                .GroupBy(x => x.Key, StringComparer.OrdinalIgnoreCase).All(x => x.Select(p => p.Value).Distinct(StringComparer.OrdinalIgnoreCase).Count() <= 1);
            var multiServer = roots.Select(x => x.ConnectionId).Distinct().Count() > 1;
            var sourceDates = roots.Select(x => x.SourceAddedAt).Where(x => x.HasValue).Select(x => x!.Value).ToArray();
            var allItems = roots.Concat(leaves).DistinctBy(x => x.Id).ToArray();
            titles.Add(new CatalogTitle
            {
                Key = identity.Id,
                Aliases = identity.Aliases,
                Title = roots.OrderBy(x => x.FirstObservedAt).First().Title,
                Kind = identity.Kind,
                Year = roots.First().Year,
                Sources = roots,
                Leaves = leaves,
                Genres = [.. allItems.SelectMany(x => x.Genres).Distinct(StringComparer.OrdinalIgnoreCase).Order()],
                Tags = [.. allItems.SelectMany(x => x.Tags).Distinct(StringComparer.OrdinalIgnoreCase).Order()],
                Collections = [.. roots.SelectMany(x => x.Collections).Distinct(StringComparer.OrdinalIgnoreCase).Order()],
                Ratings = [.. roots.Select(x => x.ContentRating).Where(x => !string.IsNullOrWhiteSpace(x)).Cast<string>().Distinct()],
                LibraryIds = [.. roots.Select(x => x.ConnectionId + ":" + x.LibraryId).Distinct()],
                FirstAvailableAt = sourceDates.Length > 0 ? sourceDates.Min() : null,
                FirstObservedAt = allItems.Min(x => x.FirstObservedAt),
                LatestAddedAt = allItems.Max(x => x.SourceAddedAt ?? x.FirstObservedAt),
                EstimatedBytes = groups.Length == 0 || groups.Any(x => x.All(f => f.File.SizeBytes is null)) ? null :
                    groups.Sum(x => x.Max(f => f.File.SizeBytes ?? 0)),
                AssetKeys = [.. groups.Select(x => x.Key).Order()],
                FileReferenceKeys = assets.FileReferenceKeys,
                AmbiguousFileNames = assets.AmbiguousFileNames,
                SharedAssetsVerified = files.Length > 0 && consistent && metadataConsistent && files.All(x => !x.Key.StartsWith("unknown:")) &&
                    (!multiServer || files.All(x => x.Mapped)),
                Fingerprint = Identity.For([
                    .. allItems.Select(x => Identity.For(x.Id, x.Kind.ToString(), x.LibraryId, x.SeriesExternalId ?? "",
                        x.Title, x.Year?.ToString() ?? "", x.SourceAddedAt?.ToString("O") ?? "",
                        x.SeasonNumber?.ToString() ?? "", x.EpisodeNumber?.ToString() ?? "", x.EpisodeEndNumber?.ToString() ?? "", x.ContentGuid ?? "",
                        string.Join('|', x.ProviderIds.OrderBy(p => p.Key).Select(p => p.Key.ToLowerInvariant() + "=" + p.Value)))).Order(),

                    .. files.Select(x => $"{x.Item.Id}|{AssetIdentity.Normalize(x.File.Path) ?? x.File.Path}|{x.Key}|{x.File.SizeBytes}|{x.File.MediaId}|{x.File.PartId}").Order()
                ])
            });
        }
        return new CatalogSnapshot(connections, sources, [.. titles.OrderBy(x => x.Title)], identities);
    }

    /// <summary>Reads the complete catalog, playback evidence, people and workflow provenance.</summary>
    /// <param name="cancellationToken">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A complete snapshot for analytics, reporting and cleanup evaluation.</returns>
    public async Task<LibrarySnapshot> ReadAsync(CancellationToken cancellationToken = default)
    {
        var catalog = await ReadCatalogAsync(cancellationToken).ConfigureAwait(false);
        return new LibrarySnapshot(catalog.Connections, catalog.Sources, catalog.Titles,
            await _store.ReadAllAsync<ExternalUser>(cancellationToken).ConfigureAwait(false), await _store.ReadAllAsync<Person>(cancellationToken).ConfigureAwait(false),
            await _store.ReadAllAsync<PlayEvent>(cancellationToken).ConfigureAwait(false), await _store.ReadAllAsync<UsageCounter>(cancellationToken).ConfigureAwait(false),
            await _store.ReadAllAsync<MediaRequest>(cancellationToken).ConfigureAwait(false), await _store.ReadAllAsync<Protection>(cancellationToken).ConfigureAwait(false), catalog.Identities)
        {
            WatchTimes = await _store.ReadAllAsync<ServerWatchTime>(cancellationToken).ConfigureAwait(false)
        };
    }

    /// <summary>Persists stable logical identities and aliases after complete source imports.</summary>
    /// <param name="cancellationToken">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    public async Task ReconcileAsync(CancellationToken cancellationToken = default)
    {
        var previous = await _store.ReadAllAsync<ContentIdentity>(cancellationToken).ConfigureAwait(false);
        var identities = Identity.Reconcile(await _store.ReadAllAsync<SourceItem>(cancellationToken).ConfigureAwait(false), previous, DateTimeOffset.UtcNow);
        var ids = identities.Select(x => x.Id).ToHashSet();
        await _store.CommitAsync(identities.Select(ModelJson.Change).Concat(previous.Where(x => !ids.Contains(x.Id))
            .Select(x => new StoredChange(nameof(ContentIdentity), x.Id, null))), cancellationToken).ConfigureAwait(false);
    }
}
