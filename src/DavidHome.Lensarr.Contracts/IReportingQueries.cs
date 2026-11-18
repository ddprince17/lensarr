using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Contracts;

/// <summary>Database-selected reporting pages, independent of full document snapshots.</summary>
public interface IReportingQueries
{
    /// <summary>Pages captured recipient dispositions and authorized detail in one coherent bounded read.</summary>
    Task<NoticeRecipientPage> NoticeRecipientStatusesAsync(string batchId, ListingRequest request, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>Reads compact preparation counts without rendering mail or returning recipient records.</summary>
    Task<NoticePreparationSummary> NoticePreparationAsync(string batchId, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>Reads one recipient's current canonical/alias account classification without the whole directory.</summary>
    /// <param name="personId">The captured recipient identifier.</param>
    /// <param name="cancellationToken">Caller cancellation.</param>
    /// <returns>Scoped current identity evidence without connection credentials.</returns>
    Task<NoticeRecipientFacts> NoticeRecipientFactsAsync(string personId, CancellationToken cancellationToken = default);

    /// <summary>Captures one coherent bounded notice preparation snapshot without playback history.</summary>
    /// <param name="batchId">The captured plan identifier.</param>
    /// <param name="cancellationToken">Caller cancellation.</param>
    /// <returns>Exact plan/configuration/delivery baselines plus scoped recipient and target facts.</returns>
    Task<NoticeQueueCapture> CaptureNoticeQueueAsync(string batchId, CancellationToken cancellationToken = default);

    /// <summary>Reads only the indexed outbox evidence for one captured notice revision.</summary>
    /// <param name="batchId">The exact captured plan.</param>
    /// <param name="revision">The exact captured notice revision.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller.</param>
    /// <returns>Current-revision deliveries including durable attempt evidence.</returns>
    Task<ReportDelivery[]> NoticeDeliveriesAsync(string batchId, int revision, CancellationToken cancellationToken = default);
    /// <summary>Builds current reports for the existing captured set with one shared bounded inventory read.</summary>
    /// <param name="batchId">The unchanged plan.</param>
    /// <param name="cancellationToken">Caller cancellation.</param>
    /// <param name="personIds">Optional exact subset of at most one hundred captured people; null retains the recipient-review workflow's complete set.</param>
    /// <returns>Reports for retained captured profiles only.</returns>
    Task<RecipientReport[]> CapturedNoticeReportsAsync(string batchId, CancellationToken cancellationToken = default, string[]? personIds = null);
    /// <summary>Checks the complete frozen selection proof before explicit recipient recapture.</summary>
    /// <param name="batchId">The unchanged plan.</param>
    /// <param name="cancellationToken">Caller cancellation.</param>
    /// <returns>Whether current physical/source inventory exactly matches the captured selection.</returns>
    Task<bool> NoticeReviewSelectionVerifiedAsync(string batchId, CancellationToken cancellationToken = default);
    /// <summary>Checks all revisions, including revoked capabilities, before an explicit notice recapture.</summary>
    /// <param name="batchId">The unchanged captured plan.</param>
    /// <param name="cancellationToken">Caller cancellation.</param>
    /// <returns>Whether any delivery or capability has ever been recorded for the plan.</returns>
    Task<bool> HasNoticeHistoryAsync(string batchId, CancellationToken cancellationToken = default);
    /// <summary>Returns overview aggregates and bounded details without materializing playback history.</summary>
    /// <param name="days">The rolling reporting window, or null for all retained history.</param>
    /// <param name="personId">The caller's linked person identifier, or null when unlinked.</param>
    /// <param name="administrator">Whether administrator viewer and cleanup summaries are entitled.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller.</param>
    /// <returns>Overview totals, a bounded timeline and entitled details.</returns>
    Task<DashboardMetrics> DashboardAsync(int? days, string? personId, bool administrator, CancellationToken cancellationToken = default);

    /// <summary>Returns one filtered title page with source-aware metrics.</summary>
    /// <param name="request">The bounded search, ordering, reporting window and cursor controls.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller.</param>
    /// <returns>One title page with source-aware playback summaries.</returns>
    Task<CursorPage<TitleMetrics>> TitlesAsync(ListingRequest request, CancellationToken cancellationToken = default);
    /// <summary>Returns one authorized people page ordered by their combined metrics.</summary>
    /// <param name="request">The bounded search, ordering, reporting window and cursor controls.</param>
    /// <param name="authorizedPersonId">The only visible person, or null for an administrator directory.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller.</param>
    /// <returns>One authorized profile page with combined metrics.</returns>
    Task<CursorPage<PersonMetrics>> PeopleAsync(ListingRequest request, string? authorizedPersonId = null, CancellationToken cancellationToken = default);
    /// <summary>Returns one title's linked viewers without loading unrelated playback history.</summary>
    /// <param name="titleKey">The canonical catalog title key.</param>
    /// <param name="request">The bounded search, ordering, reporting window and cursor controls.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller.</param>
    /// <returns>One page of linked viewers for the title.</returns>
    Task<CursorPage<TitleViewerMetrics>> ViewersAsync(string titleKey, ListingRequest request, CancellationToken cancellationToken = default);
    /// <summary>Returns a bounded file inventory page for one title and source connection.</summary>
    /// <param name="titleKey">The canonical catalog title key.</param>
    /// <param name="connectionId">The source connection identifier.</param>
    /// <param name="request">The bounded search, ordering, reporting window and cursor controls.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller.</param>
    /// <returns>One page of files belonging to the title and source connection.</returns>
    Task<CursorPage<MediaFile>> FilesAsync(string titleKey, string connectionId, ListingRequest request, CancellationToken cancellationToken = default);
    /// <summary>Returns one person’s selected playback evidence, newest first.</summary>
    /// <param name="personId">The canonical person identifier.</param>
    /// <param name="request">The bounded search, ordering, reporting window and cursor controls.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller.</param>
    /// <returns>One page of selected playback evidence for the person.</returns>
    Task<CursorPage<PersonWatchActivity>> ActivityAsync(string personId, ListingRequest request, CancellationToken cancellationToken = default);
    /// <summary>Returns one authorized profile, its bounded history and source contributions.</summary>
    /// <param name="personId">The canonical person identifier.</param>
    /// <param name="request">The bounded search, ordering, reporting window and cursor controls.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller.</param>
    /// <returns>The authorized profile, bounded activity and source explanations.</returns>
    Task<CursorPersonActivityReport> PersonDetailsAsync(string personId, ListingRequest request, CancellationToken cancellationToken = default);
    /// <summary>Returns bounded import diagnostics within the configured retention window.</summary>
    /// <param name="connectionId">The source connection identifier, or null when no connection filter applies.</param>
    /// <param name="status">An optional import outcome filter.</param>
    /// <param name="request">The bounded search, ordering, reporting window and cursor controls.</param>
    /// <param name="notBefore">The earliest retained diagnostic timestamp.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller.</param>
    /// <returns>One page of retained import attempts.</returns>
    Task<CursorPage<SyncRun>> SyncHistoryAsync(string? connectionId, SyncRunStatus? status, ListingRequest request, DateTimeOffset notBefore, CancellationToken cancellationToken = default);
    /// <summary>Builds one bounded page of entitled recipient reports without playback-history snapshots.</summary>
    /// <param name="batchId">The cleanup plan whose personalized notices are requested.</param>
    /// <param name="request">The bounded search, ordering, reporting window and cursor controls.</param>
    /// <param name="personId">The canonical person identifier; null removes the optional person restriction.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller.</param>
    /// <returns>One page of entitled, personalized recipient reports.</returns>
    Task<CursorPage<RecipientReport>> ReportsAsync(string batchId, ListingRequest request, string? personId = null, CancellationToken cancellationToken = default);
    /// <summary>Builds an administrator-only report page with scoped cached poster identities.</summary>
    /// <param name="batchId">The cleanup plan identifier.</param>
    /// <param name="request">The bounded recipient page request.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller.</param>
    /// <returns>Authorized reports and local poster identities, without provider references.</returns>
    Task<CursorPage<AdminReportPreview>> AdminReportPreviewsAsync(string batchId, ListingRequest request, CancellationToken cancellationToken = default);
    /// <summary>Verifies every pending notice target against bounded current inventory, independently of recipient availability.</summary>
    /// <param name="batchId">The captured cleanup plan identifier.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller.</param>
    /// <returns>True when all planned identities can be verified.</returns>
    Task<bool> ReportIdentitiesVerifiedAsync(string batchId, CancellationToken cancellationToken = default);
    /// <summary>Searches basic profile labels without calculating playback metrics.</summary>
    /// <param name="request">The bounded search, ordering, reporting window and cursor controls.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller.</param>
    /// <returns>One page of basic canonical profile choices.</returns>
    Task<CursorPage<Person>> PersonChoicesAsync(ListingRequest request, CancellationToken cancellationToken = default);
    /// <summary>Searches provider accounts and canonical destinations without loading the account directory.</summary>
    /// <param name="request">The bounded search, ordering, reporting window and cursor controls.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller.</param>
    /// <returns>One page of credential-free account choices.</returns>
    Task<CursorPage<LinkedAccountChoice>> AccountChoicesAsync(ListingRequest request, CancellationToken cancellationToken = default);
    /// <summary>Resolves a bounded explicit selection, retaining aliases and unavailable labels.</summary>
    /// <param name="keys">The explicitly selected, bounded set of title keys and retained aliases.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller.</param>
    /// <returns>Resolved choices in selection order, including unavailable labels.</returns>
    Task<PreservationTitle[]> ResolveTitlesAsync(string[] keys, CancellationToken cancellationToken = default);
    /// <summary>Checks poster/avatar access with indexed identities and current connection state.</summary>
    /// <param name="key">The cached image key to authorize.</param>
    /// <param name="personId">The caller’s canonical person identifier, or null for an unlinked account.</param>
    /// <param name="administrator">Whether the caller can view administrator artwork.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller.</param>
    /// <returns>True when the current identity may read the cached image.</returns>
    Task<bool> CanReadArtworkAsync(string key, string? personId, bool administrator, CancellationToken cancellationToken = default);
    /// <summary>Reads distinct preservation metadata without loading source files or history.</summary>
    /// <param name="cancellationToken">Cancellation requested by the caller.</param>
    /// <returns>Distinct imported preservation metadata values.</returns>
    Task<RuleVocabulary> VocabularyAsync(CancellationToken cancellationToken = default);
    /// <summary>Searches title metadata without loading playback history.</summary>
    /// <param name="request">The bounded search, ordering, reporting window and cursor controls.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller.</param>
    /// <returns>One page of searchable title labels.</returns>
    Task<CursorPage<PreservationTitle>> SearchTitlesAsync(ListingRequest request, CancellationToken cancellationToken = default);
    /// <summary>Returns one cleanup preview page without approving deletion.</summary>
    /// <param name="policy">The cleanup conditions to assess without authorizing deletion.</param>
    /// <param name="request">The bounded search, ordering, reporting window and cursor controls.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller.</param>
    /// <returns>One advisory page of eligibility decisions and blocking reasons.</returns>
    Task<CursorPage<CleanupCandidate>> CleanupAsync(CleanupPolicy policy, ListingRequest request, CancellationToken cancellationToken = default);
}
