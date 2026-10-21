using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Integrations.Plex;

/// <summary>Reads Plex's year-resolution duration buckets without adding overlapping daily/monthly rollups.</summary>
/// <param name="http">Injected bounded typed HTTP transport with provider authentication.</param>
internal sealed class PlexWatchTimeReader(PlatformHttp http)
{
    private readonly PlatformHttp _http = http ?? throw new ArgumentNullException(nameof(http));

    internal async Task<ServerWatchTime> ReadAsync(Connection connection, string serverIdentity,
        Dictionary<string, ExternalUser> users, CancellationToken ct)
    {
        // No history cursor: these are replaceable all-time snapshots, never incremental deltas.
        const string path = "statistics/media?timespan=0";
        var response = await _http.GetAsync<PlexResponse<PlexMediaStatistics>>(connection, path, ct).ConfigureAwait(false);
        var container = response.MediaContainer ?? throw InvalidResponse();
        var rows = Rows(container);
        var accounts = (container.Account ?? []).Select(account => account ?? throw InvalidResponse())
            .GroupBy(account => account.Id).ToDictionary(group => group.Key, group => group.First());
        string LocalId(long accountId)
        {
            var id = accountId.ToString(CultureInfo.InvariantCulture);
            return users.Values.FirstOrDefault(user => user.ProviderAccountId == id)?.ExternalId ?? id;
        }
        var received = rows.Length;
        var buckets = new Dictionary<string, PlexMediaStatistic>(StringComparer.Ordinal);
        var pages = new HashSet<PlexMediaStatistic>();
        if (rows.Length > 0)
        {
            pages.Add(rows[0]);
        }
        Add(rows, buckets, LocalId);
        // This endpoint normally returns the complete year-resolution set. Respect explicit pagination if supplied.
        while (container.TotalSize is int total && received < total)
        {
            if (received >= 2_000_000)
            {
                throw InvalidResponse();
            }
            response = await _http.GetAsync<PlexResponse<PlexMediaStatistics>>(connection, path, ct, received, 1000).ConfigureAwait(false);
            container = response.MediaContainer ?? throw InvalidResponse();
            rows = Rows(container);
            if (rows.Length == 0 || !pages.Add(rows[0]))
            {
                throw InvalidResponse();
            }
            Add(rows, buckets, LocalId);
            foreach (var account in container.Account ?? [])
            {
                if (account is null)
                {
                    throw InvalidResponse();
                }
                accounts.TryAdd(account.Id, account);
            }
            received += rows.Length;
            if (container.TotalSize != total)
            {
                throw InvalidResponse();
            }
        }
        if (buckets.Count == 0 && received > 0 && rows.All(row => row.Timespan != 0))
        {
            throw InvalidResponse();
        }
        var accepted = buckets.Values.Where(row => row.Timespan == 0 && row.MetadataType is 1 or 4 && row.AccountId > 0).ToArray();
        var groups = accepted.GroupBy(row => LocalId(row.AccountId!.Value)).ToArray();
        var totals = groups.Select(group => new ServerUserWatchTime
        {
            ExternalUserId = group.Key,
            MovieSeconds = SumSeconds(group.Where(row => row.MetadataType == 1)),
            SeriesSeconds = SumSeconds(group.Where(row => row.MetadataType == 4))
        }).ToArray();
        // Validate every total before adding or enriching accounts from this optional response.
        foreach (var group in groups)
        {
            var first = group.First();
            var name = accounts.GetValueOrDefault(first.AccountId!.Value)?.Name?.Trim();
            if (!string.IsNullOrWhiteSpace(name) && users.TryGetValue(group.Key, out var existing) && !existing.IdentityResolved)
            {
                users[group.Key] = existing with
                {
                    Name = name,
                    IdentityResolved = true
                };
            }
            users.TryAdd(group.Key, new ExternalUser
            {
                Id = Id(connection.Id, group.Key),
                ConnectionId = connection.Id,
                ExternalId = group.Key,
                Name = string.IsNullOrWhiteSpace(name) ? "Plex account " + group.Key : name,
                IdentityResolved = !string.IsNullOrWhiteSpace(name)
            });
        }
        return new ServerWatchTime
        {
            Id = Id(connection.Id, "watch-time"),
            ConnectionId = connection.Id,
            ServerIdentity = serverIdentity,
            ObservedAt = DateTimeOffset.UtcNow,
            BucketCount = accepted.Length,
            Users = totals
        };
    }

    private static PlexMediaStatistic[] Rows(PlexMediaStatistics container)
    {
        var rows = container.StatisticsMedia ?? (container.Size == 0 ? [] : throw InvalidResponse());
        if (container.Size is < 0 || container.TotalSize is < 0 || container.TotalSize < rows.Length ||
            rows.Length == 0 && container.Size > 0)
        {
            throw InvalidResponse();
        }
        return rows;
    }

    private static void Add(PlexMediaStatistic[] rows, Dictionary<string, PlexMediaStatistic> buckets, Func<long, string> localId)
    {
        foreach (var row in rows)
        {
            if (row is null || row.Timespan is null)
            {
                throw InvalidResponse();
            }
            if (row.Timespan != 0 || row.MetadataType is not (1 or 4) || row.AccountId is null or <= 0)
            {
                continue;
            }
            if (row.Duration is null or < 0 || row.At is null or < 0 || row.DeviceId is null)
            {
                throw InvalidResponse();
            }
            var key = string.Join(':', localId(row.AccountId.Value), row.DeviceId, row.At, row.MetadataType);
            if (buckets.TryGetValue(key, out var previous))
            {
                if (previous.Duration != row.Duration)
                {
                    throw InvalidResponse();
                }
            }
            else
            {
                buckets.Add(key, row);
            }
        }
    }

    private static long SumSeconds(IEnumerable<PlexMediaStatistic> rows)
    {
        long total = 0;
        foreach (var row in rows)
        {
            if (row.Duration!.Value > long.MaxValue - total)
            {
                throw InvalidResponse();
            }
            total += row.Duration.Value;
        }
        return total;
    }

    private static string Id(string connection, string key) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(connection + '\0' + key)));

    private static ReportingException InvalidResponse() => new("Plex returned incomplete or unsupported media statistics.", 502);
}
