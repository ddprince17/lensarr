using System.Text.Json;
using System.Text.Json.Serialization;

namespace DavidHome.Lensarr.Models;

/// <summary>A user-safe domain error with the HTTP status used by the application API.</summary>
/// <param name="message">A credential-safe description suitable for the authenticated API caller.</param>
/// <param name="statusCode">The HTTP status used to represent this domain failure.</param>
/// <param name="innerException">The original failure for diagnostics; its message must not be exposed to callers.</param>
public class ReportingException(string message, int statusCode = 400, Exception? innerException = null) : Exception(message, innerException)
{
    /// <summary>Optional bounded administrator ownership conflicts; never contains physical paths.</summary>
    public CleanupPlanConflict[]? CleanupPlans { get; init; }
    /// <summary>Optional typed notice routing, projected explicitly by the HTTP boundary; exception Data is never serialized.</summary>
    public NoticePreparationProblem? NoticePreparation { get; init; }
    /// <summary>Safe selected-key conflict metadata for atomic administrator decisions.</summary>
    public KeepDecisionConflict? KeepDecision { get; init; }
    /// <summary>The API HTTP status associated with this user-safe domain error.</summary>
    public int StatusCode { get; } = statusCode;
}
