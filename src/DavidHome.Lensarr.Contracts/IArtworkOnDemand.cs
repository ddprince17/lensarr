namespace DavidHome.Lensarr.Contracts;

/// <summary>Loads an authorized retained TV artwork reference only when its image is requested.</summary>
public interface IArtworkOnDemand
{
    /// <summary>Populates the existing validated cache for a retained opaque image identity.</summary>
    /// <param name="key">Previously authorized cache key.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <returns>A task completing after a bounded lazy refresh, or immediately for an unavailable reference.</returns>
    Task LoadAsync(string key, CancellationToken ct);
}
