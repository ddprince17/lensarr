using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Validates bounded user-entered keep and decision explanations without interpreting markup.</summary>
public static class KeepReasons
{
    /// <summary>Normalizes line endings and whitespace and validates optional or required text.</summary>
    /// <param name="reason">The untrusted explanation.</param>
    /// <param name="required">Whether an empty explanation is invalid.</param>
    /// <returns>Bounded normalized text.</returns>
    public static string Normalize(string? reason, bool required)
    {
        reason = (reason ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (reason.Length > 1000 || reason.Length is > 0 and < 3 || required && reason.Length == 0 ||
            reason.Any(character => char.IsControl(character) && character is not ('\n' or '\t')))
        {
            throw new ReportingException(required ? "Explain the request or answer change using 3 to 1,000 characters." : "Use an empty reason or 3 to 1,000 characters.");
        }
        return reason;
    }
}
