using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.MediaLibrary.Reporting.Storage.Sqlite;

internal static class ReportingMetrics
{
    internal static int Number(SqliteDataReader reader, string column) => reader[column] is DBNull ? 0 : Convert.ToInt32(reader[column]);
    internal static double? Hours(SqliteDataReader reader, string column) => reader[column] is DBNull ? null : Convert.ToDouble(reader[column]);
    internal static DateTimeOffset? Last(SqliteDataReader reader, string column) => reader[column] is DBNull || Convert.ToDouble(reader[column]) < 0 ? null : ReportingDb.Date(reader[column]);

    internal static WatchTimeMetrics Watch(SqliteDataReader reader, bool person = false)
    {
        var known = Number(reader, "known_n");
        var runtime = Number(reader, "runtime_n");
        var activity = Number(reader, "activity_n");
        var primary = person && Number(reader, "plex_primary") > 0;
        var measured = person ? Number(reader, "measured_n") : known;
        var parts = new List<string>();
        if (primary)
        {
            parts.Add(measured > 0 ? "Plex server totals and measured sessions on other servers" : "Plex server totals (all time)");
        }
        else if (known > 0)
        {
            parts.Add("Measured sessions");
        }

        if (runtime > 0)
        {
            parts.Add("Runtime estimates (full viewing assumed)");
        }

        if (activity > 0)
        {
            parts.Add("Jellyfin playback activity estimates (elapsed time; includes pauses)");
        }

        return new WatchTimeMetrics
        {
            Hours = known + runtime + activity > 0 ? (Hours(reader, "known") ?? 0) + (Hours(reader, "runtime") ?? 0) + (Hours(reader, "activity") ?? 0) : null,
            KnownHours = known > 0 ? Hours(reader, "known") : null,
            EstimatedHours = runtime + activity > 0 ? (Hours(reader, "runtime") ?? 0) + (Hours(reader, "activity") ?? 0) : null,
            EstimatedPlays = runtime + activity,
            ActivityEstimatedHours = activity > 0 ? Hours(reader, "activity") : null,
            ActivityEstimatedPlays = activity,
            MissingDurationPlays = Number(reader, "missing"),
            Source = parts.Count > 0 ? string.Join(" and ", parts) : "Duration unavailable",
            PlexAllTimeHours = person && Hours(reader, "plex_movie") is { } movie ? movie + (Hours(reader, "plex_series") ?? 0) : null,
            PlexAllTimeMovieHours = person ? Hours(reader, "plex_movie") : null,
            PlexAllTimeSeriesHours = person ? Hours(reader, "plex_series") : null,
            PlexUpdatedAt = person ? Last(reader, "plex_updated") : null
        };
    }
}
