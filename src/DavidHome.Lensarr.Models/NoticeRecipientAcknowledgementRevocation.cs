namespace DavidHome.Lensarr.Models;

/// <summary>Durable invalidation of an approval; restoration of old fields cannot revive its authority.</summary>
public sealed record NoticeRecipientAcknowledgementRevocation : Entity
{
    /// <summary>The first observed permanent invalidation time.</summary>
    public DateTimeOffset At { get; init; }
}
