using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Coordinates global SMTP starts through one serialized durable lease, without holding a transaction during I/O.</summary>
/// <param name="store">The canonical transactional document store.</param>
/// <param name="clock">The authoritative dispatch clock.</param>
/// <param name="options">Validated host pacing limits.</param>
public sealed class SmtpDispatchLease(IReportingStore store, TimeProvider clock, SmtpDeliveryOptions options)
{
    /// <summary>The fixed global SMTP coordination key, shared across application processes.</summary>
    public const string StateId = "smtp";
    /// <summary>The renewed claim lifetime, longer than the bounded SMTP submission deadline.</summary>
    public static readonly TimeSpan Duration = TimeSpan.FromMinutes(2);

    /// <summary>Returns a finite global cooldown after a known temporary rejection; invalid hints use the configured fallback.</summary>
    /// <param name="hint">A reliable structured hint between zero and one day, never response text.</param>
    public DateTimeOffset CooldownUntil(TimeSpan? hint)
    {
        var seconds = Math.Max(options.RetryDelaySeconds, hint >= TimeSpan.Zero && hint <= TimeSpan.FromDays(1) ? hint.Value.TotalSeconds : 0);
        var now = clock.GetUtcNow();
        return now > DateTimeOffset.MaxValue.AddSeconds(-seconds) ? DateTimeOffset.MaxValue : now.AddSeconds(seconds);
    }


    /// <summary>Atomically reserves the next global send opportunity or returns null without waiting.</summary>
    public async Task<string?> TryAcquireAsync(CancellationToken ct)
    {
        var owner = Guid.NewGuid().ToString("N");
        var acquired = false;
        await store.MutateAsync<SmtpDispatchState>(StateId, current =>
        {
            var now = clock.GetUtcNow();
            current ??= new() { Id = StateId };
            if (current.LeaseUntil > now || current.NextStartAt > now)
            {
                return current;
            }
            acquired = true;
            return current with { Owner = owner, LeaseUntil = now + Duration, NextStartAt = now.AddSeconds(options.MinimumIntervalSeconds) };
        }, ct).ConfigureAwait(false);
        return acquired ? owner : null;
    }

    /// <summary>Renews only the still-current, unexpired SMTP claim.</summary>
    public async Task<bool> RenewAsync(string owner, CancellationToken ct)
    {
        var renewed = false;
        await store.MutateAsync<SmtpDispatchState>(StateId, current =>
        {
            var now = clock.GetUtcNow();
            if (current is null || current.Owner != owner || current.LeaseUntil <= now)
            {
                return current;
            }
            renewed = true;
            return current with { LeaseUntil = now + Duration };
        }, ct).ConfigureAwait(false);
        return renewed;
    }

    /// <summary>Releases only its own claim while preserving pacing and any structured server-wide cooldown.</summary>
    public Task ReleaseAsync(string owner, DateTimeOffset? deferUntil, CancellationToken ct) =>
        store.MutateAsync<SmtpDispatchState>(StateId, current =>
        {
            if (current is null || current.Owner != owner)
            {
                return current;
            }
            var next = clock.GetUtcNow().AddSeconds(options.MinimumIntervalSeconds);
            if (current.NextStartAt > next)
            {
                next = current.NextStartAt;
            }
            if (deferUntil > next)
            {
                next = deferUntil.Value;
            }
            return current with { Owner = "", LeaseUntil = default, NextStartAt = next };
        }, ct);
}
