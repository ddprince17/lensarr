namespace DavidHome.Lensarr.Models;

/// <summary>Safe context from the actual failed execution call; never inferred from planned actions.</summary>
public sealed record CleanupExecutionFailure
{
    /// <summary>The bounded execution stage that failed.</summary>
    public string Phase { get; init; } = "";
    /// <summary>The provider adapter actually called.</summary>
    public ProviderKind Provider { get; init; }
    /// <summary>The actual configured connection identifier.</summary>
    public string ConnectionId { get; init; } = "";
    /// <summary>The display name of the actual connection.</summary>
    public string ConnectionName { get; init; } = "";
    /// <summary>The upstream HTTP status when supplied by the failure.</summary>
    public int? HttpStatus { get; init; }
}
