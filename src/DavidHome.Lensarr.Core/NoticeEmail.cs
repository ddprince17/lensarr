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
    /// <param name="fullListUrl">The private recipient link for new keep-enabled mail or read-only overflow presentation.</param>
    /// <param name="keepRequestsEnabled">Whether the URL includes a separately issued keep-write proof.</param>
    /// <returns>The email-only presentation.</returns>
    public static EmailNotice Create(RecipientReport report, int limit, string? fullListUrl, bool keepRequestsEnabled = false)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 100);
        var total = report.Requested.Length + report.Other.Length;
        if ((total > limit || keepRequestsEnabled && total > 0) && (fullListUrl is null || !Uri.TryCreate(fullListUrl, UriKind.Absolute, out var link) ||
            link.Scheme is not ("http" or "https") || link.UserInfo.Length > 0 || link.Query.Length > 0))
        {
            throw new ArgumentException("A valid private full-list URL is required for an overflow email.", nameof(fullListUrl));
        }
        var ordered = Ordered(report).ToArray();
        var relatedBudget = Math.Min(report.Requested.Length, (limit + 1) / 2);
        var otherBudget = Math.Min(report.Other.Length, limit - relatedBudget);
        relatedBudget = Math.Min(report.Requested.Length, limit - otherBudget);
        otherBudget = Math.Min(report.Other.Length, limit - relatedBudget);
        var selected = ordered.Where(entry => entry.Requested).Take(relatedBudget)
            .Concat(ordered.Where(entry => !entry.Requested).Take(otherBudget)).ToArray();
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
        var relatedLink = fullListUrl is not null && shown.Requested.Length < report.Requested.Length ? SectionLink(fullListUrl, "related") : null;
        var otherLink = fullListUrl is not null && shown.Other.Length < report.Other.Length ? SectionLink(fullListUrl, "other") : null;
        AppendSection(text, "Related to your requests", shown.Requested, report.Requested.Length, relatedLink);
        AppendSection(text, "Other planned items", shown.Other, report.Other.Length, otherLink);
        if (fullListUrl is not null)
        {
            if (total > selected.Length)
            {
                text.AppendLine().AppendLine("View all " + total + " planned items: " + fullListUrl);
            }
            if (keepRequestsEnabled)
            {
                text.AppendLine().AppendLine("View your notice and request to keep an item: " + fullListUrl)
                    .AppendLine("Anyone with this private recipient link can read the notice and request that its items be kept until the original waiting deadline or earlier revocation. Opening it does not submit a request.");
            }
            else
            {
                text.AppendLine("This private link is read-only.");
            }
        }
        foreach (var warning in report.Warnings)
        {
            text.AppendLine(warning);
        }
        return new EmailNotice(shown, selected.Length, total, fullListUrl, text.ToString(), report.Requested.Length, report.Other.Length)
        {
            KeepRequestsEnabled = keepRequestsEnabled,
            RelatedListUrl = relatedLink,
            OtherListUrl = otherLink
        };
    }

    private static string SectionLink(string fullListUrl, string filter) => new UriBuilder(fullListUrl) { Query = "filter=" + filter }.Uri.AbsoluteUri;

    private static void AppendSection(StringBuilder text, string heading, ReportItem[] items, int total, string? link)
    {
        text.AppendLine().AppendLine(heading).AppendLine($"Showing {items.Length} of {total} items in this section.");
        foreach (var item in items)
        {
            text.AppendLine(item.Title).AppendLine(item.Reason);
            if (item.RequestContext is not null)
            {
                text.AppendLine(item.RequestContext);
            }
            foreach (var label in item.EpisodeLabels)
            {
                text.AppendLine(label);
            }
        }
        if (link is not null)
        {
            text.AppendLine("View all items in this section: " + link);
        }
    }

}
