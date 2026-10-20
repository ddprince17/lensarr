namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>An administrator or background operation recorded for later review.</summary>
public record AuditEntry : Entity
{
    /// <summary>The UTC timestamp of this audit event.</summary>
    public DateTimeOffset At { get; set; }
    /// <summary>The account name or background actor responsible for the operation.</summary>
    public string Actor { get; set; } = "";
    /// <summary>The structured audit action identifier.</summary>
    public string Action { get; set; } = "";
    /// <summary>A user-safe audit description without credentials or raw provider responses.</summary>
    public string Detail { get; set; } = "";
}
