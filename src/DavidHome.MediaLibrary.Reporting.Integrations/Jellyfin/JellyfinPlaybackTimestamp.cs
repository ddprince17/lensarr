using System.Globalization;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Integrations.Jellyfin;

/// <summary>Combines Playback Reporting's user/day route with its time-only row values, including AM/PM times.</summary>
internal static class JellyfinPlaybackTimestamp
{
    private static readonly string[] TimeFormats =
        ["h:mm tt", "hh:mm tt", "h:mm:ss tt", "hh:mm:ss tt", "H:mm", "HH:mm", "H:mm:ss", "HH:mm:ss", "H:mm:ss.FFFFFFF", "HH:mm:ss.FFFFFFF"];

    /// <summary>Uses the requested UTC day for time-only values and honors offsets on complete provider timestamps.</summary>
    /// <param name="date">The yyyy-MM-dd day requested with timezoneOffset=0.</param>
    /// <param name="time">The provider's clock time or complete timestamp.</param>
    /// <returns>The playback instant without borrowing today's date or the application host's time zone.</returns>
    internal static DateTimeOffset Parse(string date, string time)
    {
        if (DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) &&
            TimeOnly.TryParseExact(time.Trim(), TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var clock))
        {
            return new DateTimeOffset(day.ToDateTime(clock, DateTimeKind.Utc));
        }
        if (time.Length >= 10 && DateOnly.TryParseExact(time.AsSpan(0, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) &&
            DateTimeOffset.TryParse(time, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var timestamp))
        {
            return timestamp;
        }
        throw new ReportingException("Playback Reporting supplied an invalid playback timestamp.", 502);
    }
}
