using System.Text;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Selects an explicit email presentation without changing the full canonical report.</summary>
public static class NoticeEmail
{
    /// <summary>Orders related items first, then other items, by title and stable key within each section.</summary>
    /// <param name="report">The full authorized report.</param>
    /// <returns>The deterministic full sequence.</returns>
    public static IEnumerable<(ReportItem Item, bool Requested)> Ordered(RecipientReport report) =>
        report.Requested.OrderBy(item => item.Title, StringComparer.OrdinalIgnoreCase).ThenBy(item => item.ItemKey, StringComparer.Ordinal)
            .Select(item => (item, true)).Concat(report.Other.OrderBy(item => item.Title, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.ItemKey, StringComparer.Ordinal).Select(item => (item, false)));

    /// <summary>Creates matching capped HTML-model and text presentations.</summary>
    /// <param name="report">The full report, which is never modified.</param>
    /// <param name="limit">The total limit across both sections, between one and one hundred.</param>
    /// <param name="fullListUrl">The private full-list link for an overflow report.</param>
    /// <returns>The email-only presentation.</returns>
    public static EmailNotice Create(RecipientReport report, int limit, string? fullListUrl)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 100);
        var total = report.Requested.Length + report.Other.Length;
        if (total > limit && (fullListUrl is null || !Uri.TryCreate(fullListUrl, UriKind.Absolute, out var link) ||
            link.Scheme is not ("http" or "https") || link.UserInfo.Length > 0 || link.Query.Length > 0))
        {
            throw new ArgumentException("A valid private full-list URL is required for an overflow email.", nameof(fullListUrl));
        }
        var selected = Ordered(report).Take(limit).ToArray();
        var shown = report with
        {
            Requested = [.. selected.Where(item => item.Requested).Select(item => item.Item)],
            Other = [.. selected.Where(item => !item.Requested).Select(item => item.Item)]
        };
        var text = new StringBuilder();
        text.AppendLine("Planned library cleanup").AppendLine("Plan: " + report.BatchName)
            .AppendLine($"Showing {selected.Length} of {total} planned items.")
            .AppendLine($"The administrator will wait {report.NoticeDays} days after all required notices are complete before a final review.")
            .AppendLine("Files remain until a separate administrator decision confirms deletion.");
        foreach (var entry in selected)
        {
            text.AppendLine().AppendLine(entry.Requested ? "Related to your requests" : "Other planned items")
                .AppendLine(entry.Item.Title).AppendLine(entry.Item.Reason);
            if (entry.Item.RequestContext is not null)
            {
                text.AppendLine(entry.Item.RequestContext);
            }
            foreach (var label in entry.Item.EpisodeLabels)
            {
                text.AppendLine(label);
            }
        }
        if (total > selected.Length && fullListUrl is not null)
        {
            text.AppendLine().AppendLine("View all " + total + " planned items: " + fullListUrl)
                .AppendLine("Anyone with this private link can read the notice until the plan’s waiting deadline or earlier revocation.");
        }
        foreach (var warning in report.Warnings)
        {
            text.AppendLine(warning);
        }
        return new EmailNotice(shown, selected.Length, total, fullListUrl, text.ToString(), report.Requested.Length, report.Other.Length);
    }
}
