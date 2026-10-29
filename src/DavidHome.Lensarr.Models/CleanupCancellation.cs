namespace DavidHome.Lensarr.Models;

/// <summary>An immutable stop request stored separately so progress writes cannot erase it.</summary>
public sealed record CleanupCancellation : Entity
{
    /// <summary>The exact plan revision to stop.</summary>
    public int Revision { get; init; }
    /// <summary>When the stop request won the side-effect claim coordinator.</summary>
    public DateTimeOffset RequestedAt { get; init; }
    /// <summary>The administrator requesting cancellation.</summary>
    public string RequestedBy { get; init; } = "";
}
