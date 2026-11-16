using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Storage.Sqlite;

internal sealed class ReportingChanges
{
    internal bool TvChanged { get; private set; }
    internal bool AllTitles { get; private set; }
    internal bool AllEvents { get; private set; }
    internal bool Accounts { get; private set; }
    internal bool Usage { get; private set; }
    internal bool People { get; private set; }
    internal bool Items { get; private set; }
    internal HashSet<(string Server, string Item)> TvItems { get; } = [];
    internal HashSet<string> PersonIds { get; } = [];
    internal HashSet<string> CounterIds { get; } = [];
    internal HashSet<string> SourceIds { get; } = [];
    internal HashSet<string> TitleIds { get; } = [];
    internal HashSet<string> IdentityIds { get; } = [];
    internal HashSet<string> HistoryServers { get; } = [];
    internal HashSet<(string Server, string Before, string After)> CoverageWindows { get; } = [];
    internal HashSet<string> BatchIds { get; } = [];
    internal HashSet<string> KeepIds { get; } = [];
    internal HashSet<string> ConnectionIds { get; } = [];
    internal HashSet<string> RuleIds { get; } = [];
    internal HashSet<(string Connection, string User)> EvidenceUsers { get; } = [];
    internal HashSet<(string Server, string Item)> ForcePartitions { get; } = [];
    internal HashSet<(string Server, string Item)> Partitions { get; } = [];

    internal void Add(StoredChange change, string? before)
    {
        if (before == change.Json)
        {
            return;
        }

        if (change.Type is nameof(SourceItem) or nameof(ContentIdentity) or nameof(Connection) or nameof(PlayEvent) or nameof(UsageCounter) or
            nameof(AppSettings) or nameof(Person) or nameof(ExternalUser) or nameof(Protection) or nameof(KeepRequest) or nameof(CleanupBatch))
        {
            TvChanged = true;
        }
        using var old = before is null ? null : JsonDocument.Parse(before);
        using var updated = change.Json is null ? null : JsonDocument.Parse(change.Json);
        bool Changed(params string[] fields) => fields.Any(field => Value(old?.RootElement, field) != Value(updated?.RootElement, field));
        if (change.Type == nameof(KeepRequest))
        {
            KeepIds.Add(change.Id);
        }
        if (change.Type == nameof(Connection))
        {
            ConnectionIds.Add(change.Id);
            if (Changed("enabled", "kind", "storageRoots", "sharedMediaGroupId"))
            {
                AllTitles = true;
            }

            if (Changed("enabled", "kind", "libraryIds", "estimateWatchTime", "detailedHistoryFrom", "mediaServerConnectionId"))
            {
                foreach (var document in new[] { old, updated }.OfType<JsonDocument>())
                {
                    var server = Get(document.RootElement, "mediaServerConnectionId");
                    HistoryServers.Add(server.Length > 0 ? server : change.Id);
                }
            }
            else if ((Get(old?.RootElement, "detailedHistoryFrom").Length > 0 || Get(updated?.RootElement, "detailedHistoryFrom").Length > 0) && Changed("lastSuccessfulSync"))
            {
                var server = Get(updated?.RootElement, "mediaServerConnectionId");
                server = server.Length > 0 ? server : change.Id;
                var beforeThrough = Get(old?.RootElement, "lastSuccessfulSync");
                var afterThrough = Get(updated?.RootElement, "lastSuccessfulSync");
                if (beforeThrough.Length > 0 && afterThrough.Length > 0)
                {
                    CoverageWindows.Add((server, beforeThrough, afterThrough));
                }
                else
                {
                    HistoryServers.Add(server);
                }
            }

            if (Changed("enabled"))
            {
                Usage = true;
            }
        }
        if (change.Type == nameof(Person) && old is not null && updated is not null &&
            old.RootElement.EnumerateObject().Select(property => property.Name)
                .Union(updated.RootElement.EnumerateObject().Select(property => property.Name))
                .Where(name => name is not "libraryAccessConfirmed" and not "reportEnabled" and not "allowedLibraryIds" and not "libraryAccess" and not "libraryGrants" and not "libraryAccessInvalidatedAt" and not "nameOverridden" and not "emailOverridden")
                .All(name => !Changed(name)))
        {
            PersonIds.Add(change.Id);
        }
        else if (change.Type is nameof(Person) or nameof(ExternalUser))
        {
            Accounts = Usage = People = true;
        }

        if (change.Type == nameof(AppSettings) && Changed("minimumPlaySeconds"))
        {
            AllEvents = true;
        }

        if (change.Type == nameof(ContentIdentity))
        {
            Items = Usage = true;
            TitleIds.Add(change.Id);
            IdentityIds.Add(change.Id);
        }
        if (change.Type == nameof(UsageCounter))
        {
            CounterIds.Add(change.Id);
        }

        if (change.Type == nameof(CleanupBatch))
        {
            BatchIds.Add(change.Id);
        }

        if (change.Type == nameof(Protection))
        {
            RuleIds.Add(change.Id);
        }

        foreach (var document in new[] { old, updated })
        {
            if (document is null)
            {
                continue;
            }

            var root = document.RootElement;
            if (change.Type == nameof(SourceItem))
            {
                if (Changed("connectionId", "externalId", "seriesExternalId", "kind"))
                {
                    Items = Usage = true;
                    HistoryServers.Add(Get(root, "connectionId"));
                }

                if (Changed("connectionId", "externalId", "seriesExternalId", "kind", "title", "year", "libraryId", "libraryName", "genres", "tags",
                    "collections", "contentRating", "providerIds", "contentGuid", "sourceAddedAt", "firstObservedAt", "available", "files", "posterImage", "poster", "seasonPoster", "seasonExternalId", "seasonNumber", "episodeNumber", "episodeEndNumber"))
                {
                    SourceIds.Add(change.Id);
                    var parent = Get(root, "seriesExternalId");
                    if (parent.Length > 0)
                    {
                        SourceIds.Add(Identity.For(Get(root, "connectionId"), parent));
                    }
                }
                if (Changed("runtimeSeconds", "libraryId", "kind"))
                {
                    var partition = (Get(root, "connectionId"), Get(root, "externalId"));
                    Partitions.Add(partition);
                    ForcePartitions.Add(partition);
                }
            }
            if (change.Type == nameof(UsageCounter))
            {
                TvItems.Add((Get(root, "connectionId"), Get(root, "externalItemId")));
            }
            if (change.Type == nameof(PlayEvent))
            {
                Partitions.Add((Get(root, "mediaServerConnectionId"), Get(root, "externalItemId")));
            }

            if (change.Type is nameof(PlayEvent) or nameof(UsageCounter) or nameof(MediaRequest))
            {
                EvidenceUsers.Add((Get(root, "connectionId"), Get(root, "externalUserId")));
            }

            if (change.Type == nameof(ServerWatchTime) && root.TryGetProperty("users", out var users))
            {
                foreach (var user in users.EnumerateArray())
                {
                    EvidenceUsers.Add((Get(root, "connectionId"), Get(user, "externalUserId")));
                }
            }
        }
    }

    private static string Get(JsonElement? element, string key) => element is { } root && root.TryGetProperty(key, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
    private static string? Value(JsonElement? element, string key) => element is { } root && root.TryGetProperty(key, out var value) ? value.GetRawText() : null;
}
