using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.Extensions.Caching.Memory;

namespace DavidHome.MediaLibrary.Reporting.PlexSetup;

/// <summary>Retains at most one expiring, in-memory setup session for each administrator.</summary>
/// <param name="cache">The application-managed memory cache that expires abandoned sessions.</param>
/// <param name="clock">The clock used to enforce authorization deadlines.</param>
public sealed class PlexSetupSessions(IMemoryCache cache, TimeProvider clock)
{
    private readonly IMemoryCache _cache = cache ?? throw new ArgumentNullException(nameof(cache));
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly object _sync = new();

    internal void Set(string owner, PlexSetupSession session)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        lock (_sync)
        {
            _cache.Set((typeof(PlexSetupSessions), owner), session, session.ExpiresAt);
        }
    }

    internal PlexSetupSession Get(string owner, string id)
    {
        lock (_sync)
        {
            if (!_cache.TryGetValue<PlexSetupSession>((typeof(PlexSetupSessions), owner), out var session) || session?.Id != id)
            {
                throw new ReportingException("Plex sign-in is no longer available. Start sign-in again.", 410);
            }
            if (session.ExpiresAt <= _clock.GetUtcNow())
            {
                _cache.Remove((typeof(PlexSetupSessions), owner));
                throw new ReportingException("Plex sign-in expired. Start sign-in again.", 410);
            }
            return session;
        }
    }

    internal void Remove(string owner, string id)
    {
        lock (_sync)
        {
            if (_cache.TryGetValue<PlexSetupSession>((typeof(PlexSetupSessions), owner), out var session) && session?.Id == id)
            {
                _cache.Remove((typeof(PlexSetupSessions), owner));
            }
        }
    }
}
