using System.Text;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.Extensions.Logging;

namespace DavidHome.MediaLibrary.Reporting.Core;

/// <summary>Builds entitled recipient reports and manages persistent notice delivery without unsafe retries.</summary>
/// <param name="store">Transactional application document persistence.</param>
/// <param name="catalog">Logical catalog reconciliation and snapshot access.</param>
/// <param name="gate">The shared gate that serializes operations affecting cleanup decisions.</param>
/// <param name="sender">The notice sender that reports SMTP acceptance or failure.</param>
/// <param name="cleanup">Reviewed cleanup state, captured notice rules and audit operations.</param>
/// <param name="renderer">The host's HTML notice renderer, shared by exports and queued email.</param>
/// <param name="runtime">Validated public URL override used consistently by exported and queued reports.</param>
/// <param name="logger">Reports handled operation failures with their original diagnostic evidence.</param>
/// <param name="diagnostics">Removes saved credentials before logging.</param>
public sealed class ReportService(IReportingStore store, CatalogService catalog, OperationGate gate,
    IReportSender sender, CleanupService cleanup, IReportRenderer renderer, ReportingRuntime runtime, ILogger<ReportService> logger, IExceptionDiagnostics diagnostics)
{
    private readonly ILogger<ReportService> _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly IExceptionDiagnostics _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly CatalogService _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    private readonly OperationGate _gate = gate ?? throw new ArgumentNullException(nameof(gate));
    private readonly IReportSender _sender = sender ?? throw new ArgumentNullException(nameof(sender));
    private readonly CleanupService _cleanup = cleanup ?? throw new ArgumentNullException(nameof(cleanup));
    private readonly IReportRenderer _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
    private readonly ReportingRuntime _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
    /// <summary>Separates an entitled recipient&apos;s requested and other planned titles using typed Seerr identities.</summary>
    /// <param name="batch">The approved or previewed cleanup plan.</param>
    /// <param name="person">The reviewed canonical recipient and confirmed library entitlements.</param>
    /// <param name="snapshot">The coherent imported catalog and evidence snapshot.</param>
    /// <returns>Exactly two title sections with request context and missing-evidence warnings.</returns>
    public static RecipientReport Build(CleanupBatch batch, Person person, LibrarySnapshot snapshot)
    {
        var userMap = AnalyticsService.UserPersonMap(snapshot);
        var enabledSeerr = snapshot.Connections.Where(x => x.Enabled && x.Kind == ProviderKind.Seerr).Select(x => x.Id).ToHashSet();
        var requests = snapshot.Requests.Where(x => enabledSeerr.Contains(x.ConnectionId) &&
            userMap.GetValueOrDefault(Identity.For(x.ConnectionId, x.ExternalUserId)) == person.Id).ToArray();
        var requested = new List<ReportItem>();
        var other = new List<ReportItem>();
        var warnings = new List<string>();
        if (enabledSeerr.Count == 0)
        {
            warnings.Add("No enabled Seerr connection; explicit requests could not be matched.");
        }
        foreach (var target in batch.Targets.Where(x => x.Status == TargetStatus.Pending))
        {
            var item = snapshot.Titles.FirstOrDefault(x => x.Key == target.ItemKey);
            if (item is null || !person.LibraryAccessConfirmed || !person.AllowedLibraryIds.Contains("*") &&
                !item.LibraryIds.Intersect(person.AllowedLibraryIds).Any())
            {
                continue;
            }
            var matches = requests.Where(x => x.Kind == item.Kind && item.Sources.Any(s =>
                x.TmdbId is not null && s.ProviderIds.GetValueOrDefault("tmdb") == x.TmdbId ||
                x.TvdbId is not null && s.ProviderIds.GetValueOrDefault("tvdb") == x.TvdbId)).ToArray();
            var context = matches.Length == 0 ? null : string.Join("; ", matches.Select(x =>
                (x.Is4K ? "4K request" : "Request") + (x.Seasons.Length > 0 ? " · seasons " + string.Join(", ", x.Seasons.Order()) : "")));
            var report = new ReportItem(item.Key, item.Title, target.Reason, target.EstimatedBytes, context);
            (matches.Length > 0 ? requested : other).Add(report);
        }
        if (!person.LibraryAccessConfirmed)
        {
            warnings.Add("An administrator must confirm this person's library access before exporting or sending their report.");
        }
        if (enabledSeerr.Count > 0 && !snapshot.Users.Any(x => enabledSeerr.Contains(x.ConnectionId) &&
            userMap.GetValueOrDefault(Identity.For(x.ConnectionId, x.ExternalId)) == person.Id))
        {
            warnings.Add("No linked Seerr account. Review account matching before sending this report.");
        }
        return new RecipientReport(batch.Id, person.Id, person.Name, person.Email, batch.DeleteAfter,
            [.. requested], [.. other], [.. warnings]);
    }

    /// <summary>Builds current entitled recipient previews without sending or queuing notices.</summary>
    /// <param name="id">The stable identifier of the document or cleanup plan.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>Personalized report previews for the plan&apos;s configured recipients.</returns>
    public async Task<RecipientReport[]> PreviewAsync(string id, CancellationToken ct)
    {
        var batch = await _cleanup.RequiredAsync(id, ct).ConfigureAwait(false);
        var snapshot = await _catalog.ReadAsync(ct).ConfigureAwait(false);
        return
        [
            .. snapshot.People.Where(x => x.MergedIntoId is null && x.ReportEnabled)
                .Select(x => Build(batch, x, snapshot))
        ];
    }

    /// <summary>Queues one stable delivery per approved plan revision and captured recipient.</summary>
    /// <param name="id">The stable identifier of the document or cleanup plan.</param>
    /// <param name="actor">The authenticated administrator name or background operation actor.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    public async Task QueueAsync(string id, string actor, CancellationToken ct)
    {
        using var lease = await _gate.EnterAsync(ct).ConfigureAwait(false);
        var batch = await _cleanup.RequiredAsync(id, ct).ConfigureAwait(false);
        if (batch.Status != BatchStatus.Approved)
        {
            throw new ReportingException("Approve the exact deletion plan before sending notices.", 409);
        }
        var settings = await _store.ReadAsync<AppSettings>("settings", ct).ConfigureAwait(false) ?? new();
        if (string.IsNullOrWhiteSpace(settings.Smtp.Host))
        {
            throw new ReportingException("Configure SMTP before sending notices. HTML and CSV exports are also available.");
        }
        var reports = await PreviewAsync(id, ct).ConfigureAwait(false);
        if (batch.NoticeRecipientIds.Length == 0)
        {
            throw new ReportingException("No recipients were confirmed at approval. Configure recipients and create a new batch, or confirm external notices manually.");
        }
        var deliveries = new List<ReportDelivery>();
        foreach (var recipient in batch.NoticeRecipientIds)
        {
            var report = reports.FirstOrDefault(x => x.PersonId == recipient) ??
                throw new ReportingException("An approved recipient was changed. Review recipients and confirm notices manually or create a new batch.", 409);
            if (string.IsNullOrWhiteSpace(report.Email) || report.Warnings.Any(x => x.Contains("library access")))
            {
                throw new ReportingException("Every approved recipient needs an email and confirmed library access.");
            }
            var deliveryId = Identity.For(batch.Id, batch.Revision.ToString(), recipient);
            if (await _store.ReadAsync<ReportDelivery>(deliveryId, ct).ConfigureAwait(false) is not null)
            {
                continue;
            }
            deliveries.Add(new ReportDelivery
            {
                Id = deliveryId,
                BatchId = batch.Id,
                BatchRevision = batch.Revision,
                PersonId = recipient,
                Recipient = report.Email,
                Subject = "Planned library cleanup · " + batch.Name,
                Html = await RenderHtmlAsync(report, settings.ApplicationUrl, ct).ConfigureAwait(false),
                CreatedAt = DateTimeOffset.UtcNow,
                Status = DeliveryStatus.Queued
            });
        }
        await _store.WriteManyAsync(deliveries, ct).ConfigureAwait(false);
        await _cleanup.AuditAsync(actor, "reports.queued", id + ": " + deliveries.Count, ct).ConfigureAwait(false);
    }

    /// <summary>Submits explicitly queued notices once and retains uncertain outcomes without automatic retries.</summary>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    public async Task SendQueuedAsync(CancellationToken ct)
    {
        using var lease = await _gate.EnterAsync(ct).ConfigureAwait(false);
        var settings = await _store.ReadAsync<AppSettings>("settings", ct).ConfigureAwait(false) ?? new();
        foreach (var delivery in (await _store.ReadAllAsync<ReportDelivery>(ct).ConfigureAwait(false)).Where(x => x.Status == DeliveryStatus.Queued))
        {
            var batch = await _store.ReadAsync<CleanupBatch>(delivery.BatchId, ct).ConfigureAwait(false);
            if (batch?.Status != BatchStatus.Approved || batch.Revision != delivery.BatchRevision)
            {
                delivery.Status = DeliveryStatus.Failed;
                delivery.Error = "The batch is no longer approved for this report revision.";
                await _store.WriteAsync(delivery, ct).ConfigureAwait(false);
                continue;
            }
            delivery.Status = DeliveryStatus.Sending;
            await _store.WriteAsync(delivery, ct).ConfigureAwait(false);
            try
            {
                await _sender.SendAsync(delivery, settings.Smtp, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // A send may have reached SMTP even when the caller is cancelled or a defect escapes.
                var expectedFailure = ex is ReportingException or IOException ||
                    ex is OperationCanceledException && !ct.IsCancellationRequested;
                if (expectedFailure)
                {
                    _logger.LogWarning(await _diagnostics.SanitizeAsync(ex, ct).ConfigureAwait(false),
                        "SMTP did not confirm report delivery {DeliveryId} for batch {BatchId}; automatic retries are disabled.", delivery.Id, delivery.BatchId);
                }
                delivery.Status = DeliveryStatus.Uncertain;
                delivery.Error = "SMTP did not confirm acceptance. Verify delivery before sending again; automatic retries are disabled.";
                await _store.WriteAsync(delivery, CancellationToken.None).ConfigureAwait(false);
                if (!expectedFailure)
                {
                    throw;
                }
                continue;
            }
            delivery.Status = DeliveryStatus.Accepted;
            delivery.SentAt = DateTimeOffset.UtcNow;
            await _store.WriteAsync(delivery, CancellationToken.None).ConfigureAwait(false);
        }
        var accepted = (await _store.ReadAllAsync<ReportDelivery>(ct).ConfigureAwait(false)).Where(x => x.Status == DeliveryStatus.Accepted).ToArray();
        foreach (var batch in (await _store.ReadAllAsync<CleanupBatch>(ct).ConfigureAwait(false)).Where(x => x.Status == BatchStatus.Approved && x.NoticesCompletedAt is null && x.NoticeRecipientIds.Length > 0))
        {
            if (batch.NoticeRecipientIds.All(p => accepted.Any(d => d.BatchId == batch.Id && d.BatchRevision == batch.Revision && d.PersonId == p)))
            {
                batch.NoticesCompletedAt = accepted.Where(x => x.BatchId == batch.Id).Max(x => x.SentAt);
                batch.DeleteAfter = batch.NoticesCompletedAt!.Value.AddDays(batch.NoticeDays);
                await _store.WriteAsync(batch, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Marks interrupted sends uncertain so a restart cannot silently send the notice twice.</summary>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    public async Task RecoverAsync(CancellationToken ct)
    {
        foreach (var delivery in (await _store.ReadAllAsync<ReportDelivery>(ct).ConfigureAwait(false)).Where(x => x.Status == DeliveryStatus.Sending))
        {
            delivery.Status = DeliveryStatus.Uncertain;
            delivery.Error = "The application stopped during sending. Verify delivery before resending.";
            await _store.WriteAsync(delivery, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Renders an entitled HTML notice through the host's view engine.</summary>
    /// <param name="report">The recipient-specific, entitled removal notice.</param>
    /// <param name="applicationUrl">The public application root for authenticated preservation links.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>Standalone HTML produced by the configured MVC report renderer.</returns>
    public Task<string> RenderHtmlAsync(RecipientReport report, string applicationUrl, CancellationToken ct) =>
        _renderer.RenderAsync(report, _runtime.ResolveApplicationUrl(applicationUrl), ct);

    /// <summary>Renders a recipient CSV export with formula-safe cell values.</summary>
    /// <param name="report">The recipient-specific, entitled removal notice.</param>
    /// <returns>CSV text separating requested and other planned items.</returns>
    public static string RenderCsv(RecipientReport report)
    {
        var result = new StringBuilder("Section,Title,Reason,Estimated bytes,Request context\r\n");
        foreach (var item in report.Requested.Select(x => (Section: "Items you requested", Item: x))
            .Concat(report.Other.Select(x => (Section: "Other planned items", Item: x))))
        {
            result.AppendJoin(',', new[] { item.Section, item.Item.Title, item.Item.Reason,
                item.Item.EstimatedBytes?.ToString() ?? "", item.Item.RequestContext ?? "" }.Select(CsvCell)).Append("\r\n");
        }
        return result.ToString();
    }

    /// <summary>Escapes CSV text and neutralizes spreadsheet formula prefixes.</summary>
    /// <param name="text">Cell text that must be escaped and neutralized for spreadsheet formula safety.</param>
    /// <returns>A quoted, formula-safe CSV cell.</returns>
    public static string CsvCell(string text)
    {
        if (text.Length > 0 && "=+-@\t\r\n".Contains(text[0]))
        {
            text = "'" + text;
        }
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }
}
