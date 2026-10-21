using System.Globalization;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Integrations.Jellyfin;

/// <summary>Pairs native playback activity conservatively without treating client online time or mutable watched flags as viewing.</summary>
internal static class JellyfinActivityMatcher
{
    internal static readonly TimeSpan MaximumInterval = TimeSpan.FromHours(12);

    internal static List<PlayEvent> Match(Connection connection, IEnumerable<JellyfinActivityLogEntry> entries, IReadOnlyList<SourceItem> items)
    {
        var sources = items.Where(item => item.Kind is MediaKind.Movie or MediaKind.Episode).DistinctBy(item => item.ExternalId).ToDictionary(item => item.ExternalId);
        var result = new List<PlayEvent>();
        var relevant = entries.Where(entry => entry.Type is "VideoPlayback" or "VideoPlaybackStopped" &&
            !string.IsNullOrWhiteSpace(entry.UserId) && Normalize(entry.UserId!) != Guid.Empty.ToString("N") && !string.IsNullOrWhiteSpace(entry.ItemId))
            .Where(entry => sources.ContainsKey(Normalize(entry.ItemId!)))
            .GroupBy(entry => (User: Normalize(entry.UserId!), Item: Normalize(entry.ItemId!)));
        foreach (var group in relevant)
        {
            var pending = new Queue<PlayEvent>();
            var ambiguous = false;
            foreach (var entry in group.OrderBy(entry => entry.Date).ThenBy(entry => entry.Id))
            {
                var date = entry.Date!.Value;
                // A missing stop must not poison unrelated playbacks indefinitely.
                while (pending.TryPeek(out var stale) && date - stale.StartedAt > MaximumInterval)
                {
                    pending.Dequeue();
                }

                if (pending.Count == 0)
                {
                    ambiguous = false;
                }

                if (entry.Type == "VideoPlayback")
                {
                    var source = sources[Normalize(entry.ItemId!)];
                    var eventId = "activity:" + entry.Id.ToString(CultureInfo.InvariantCulture);
                    var play = new PlayEvent
                    {
                        Id = PlatformConnector.Id(connection.Id, eventId),
                        ConnectionId = connection.Id,
                        MediaServerConnectionId = connection.Id,
                        ExternalEventId = eventId,
                        ExternalItemId = source.ExternalId,
                        ExternalUserId = Normalize(entry.UserId!),
                        StartedAt = date,
                        RuntimeSeconds = source.RuntimeSeconds,
                        Title = source.Title,
                        Evidence = EvidenceKind.NativeHistory
                    };
                    ambiguous |= pending.Count > 0;
                    pending.Enqueue(play);
                    result.Add(play);
                }
                else if (pending.TryDequeue(out var play) && !ambiguous)
                {
                    play.EndedAt = date;
                    var elapsed = (date - play.StartedAt).TotalSeconds;
                    play.ActivityEstimatedSeconds = play.RuntimeSeconds is > 0 && double.IsFinite(play.RuntimeSeconds.Value)
                        ? Math.Min(elapsed, play.RuntimeSeconds.Value) : elapsed;
                }
                // Concurrent starts have no structured device/session identity in this API.
                // Every member of that overlapping cohort remains unknown until all stops arrive or it expires.
            }
        }
        return result;
    }

    private static string Normalize(string id) => Guid.TryParse(id, out var guid) ? guid.ToString("N") : id;
}
