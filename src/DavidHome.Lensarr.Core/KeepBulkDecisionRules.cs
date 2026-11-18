using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Bounds explicit pending selections without widening decision or preservation authority.</summary>
public static class KeepBulkDecisionRules
{
    /// <summary>Validates all input and deduplicates only identical expectations in deterministic key order.</summary>
    /// <param name="decision">The shared answer.</param>
    /// <param name="items">At most one hundred explicit items before deduplication.</param>
    /// <returns>The complete normalized selection.</returns>
    public static KeepDecisionSelection[] Normalize(string decision, KeepDecisionSelection[]? items)
    {
        if (decision is not ("accepted" or "declined") || items is null || items.Length is < 1 or > 100)
        {
            throw new ReportingException("Select between one and 100 pending requests and choose Keep or Decline.");
        }
        var selected = new Dictionary<string, KeepDecisionSelection>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Id) || item.Id.Length > 256 ||
                item.ExpectedVersion < 0 || item.ExpectedPlanRevision < 0 || string.IsNullOrWhiteSpace(item.ExpectedStatus))
            {
                throw new ReportingException("Each selected request needs its current key, status and decision and plan versions.");
            }
            if (selected.TryGetValue(item.Id, out var previous) && previous != item)
            {
                throw new ReportingException("The same request was selected with conflicting expectations. Refresh and review the selection.");
            }
            selected[item.Id] = item;
        }
        var result = selected.Values.OrderBy(item => item.Id, StringComparer.Ordinal).ToArray();
        if (result.Any(item => item.ExpectedStatus != "pending"))
        {
            throw Conflict("notPending", result.Where(item => item.ExpectedStatus != "pending").Select(item => item.Id),
                "Bulk decisions apply only to pending requests. Change existing answers individually.");
        }
        return result;
    }

    /// <summary>Creates an explicitly projected safe conflict; never serializes exception Data or stored entities.</summary>
    /// <param name="reason">The stable reason.</param>
    /// <param name="ids">Only caller-selected keys.</param>
    /// <param name="message">Safe review guidance.</param>
    /// <returns>A conflict without any implied partial success.</returns>
    public static ReportingException Conflict(string reason, IEnumerable<string> ids, string message) => new(message, 409)
    {
        KeepDecision = new(reason, ids.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray())
    };
}
