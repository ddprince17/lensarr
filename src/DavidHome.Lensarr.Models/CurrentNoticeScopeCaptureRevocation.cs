namespace DavidHome.Lensarr.Models;

/// <summary>Permanently invalidates one new-send current-scope capture after a later privacy or identity epoch change.</summary>
public sealed record CurrentNoticeScopeCaptureRevocation : Entity
{
    /// <summary>The unchanged notice plan.</summary>
    public string BatchId { get; init; } = "";
    /// <summary>The unchanged notice revision.</summary>
    public int Revision { get; init; }
    /// <summary>The exact captured canonical person.</summary>
    public string PersonId { get; init; } = "";
    /// <summary>The time the changed epoch permanently invalidated this capture.</summary>
    public DateTimeOffset At { get; init; }
}
