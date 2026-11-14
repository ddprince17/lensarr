namespace DavidHome.Lensarr.Models;

/// <summary>Policy decisions kept separate from finite inventory proof, action limits and deletion authorization.</summary>
public sealed record CleanupEligibility
{
    /// <summary>Known current safeguards that prevent selection, independently of policy and inventory proof.</summary>
    public string[] BlockingReasons { get; init; } = [];
    /// <summary>True for evaluated policy pass, false for known failure, or null for unavailable/unevaluated facts.</summary>
    public bool? PolicyEligible { get; init; }
    /// <summary>Structured own-scope policy failures or missing facts.</summary>
    public CleanupPolicyIssue[] OwnReasons { get; init; } = [];
    /// <summary>The combined evaluated ancestor decision; a known failure takes precedence over unknown facts.</summary>
    public bool? AncestorPolicyEligible { get; init; }
    /// <summary>Structured reasons retaining the series or season identity where they arose.</summary>
    public CleanupPolicyIssue[] AncestorReasons { get; init; } = [];
}
