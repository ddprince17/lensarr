namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>One planned removal entry with its reason, estimated space and optional request context.</summary>
/// <param name="ItemKey">The stable logical-title identifier, resolved through retained aliases.</param>
/// <param name="Title">The display title supplied by the catalog or approved plan.</param>
/// <param name="Reason">The reviewed removal or preservation justification.</param>
/// <param name="EstimatedBytes">Estimated unique physical bytes; null preserves unknown size information.</param>
/// <param name="RequestContext">Explicit season or edition context from a matched provider request.</param>
public record ReportItem(
    string ItemKey,
    string Title,
    string Reason,
    long? EstimatedBytes,
    string? RequestContext);
