using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Contracts;

/// <summary>Dedicated durable cleanup preparation coordination with short indexed transactions.</summary>
public interface ICleanupReviewStore
{
    /// <summary>Requests or deduplicates one explicit preparation; never performs provider or catalog work.</summary>
    /// <param name="batchId">The exact plan.</param>
    /// <param name="expectedRevision">The administrator's displayed revision.</param>
    /// <param name="lastSeenGeneration">The displayed generation, if any.</param>
    /// <param name="refresh">False reuses stored work/results (including stale evidence); true explicitly refreshes only when no job is queued or running.</param>
    /// <param name="now">The authoritative clock.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <returns>The authoritative current status.</returns>
    Task<CleanupReviewStatus> RequestAsync(string batchId, int expectedRevision, long? lastSeenGeneration, bool refresh, DateTimeOffset now, CancellationToken ct);

    /// <summary>Reads only current plan and result metadata; never reads result rows or files.</summary>
    /// <param name="batchId">The exact plan.</param>
    /// <param name="now">The authoritative clock.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <returns>The current status, including stale previous display metadata.</returns>
    Task<CleanupReviewStatus> StatusAsync(string batchId, DateTimeOffset now, CancellationToken ct);

    /// <summary>Atomically claims one due generation or expired worker lease.</summary>
    /// <param name="owner">The unique worker claim.</param>
    /// <param name="now">The authoritative clock.</param>
    /// <param name="leaseUntil">The bounded exclusive lease expiry.</param>
    /// <param name="ct">Worker cancellation.</param>
    /// <returns>One durable claim, or null when no eligible work remains.</returns>
    Task<CleanupReviewJob?> TryClaimAsync(string owner, DateTimeOffset now, DateTimeOffset leaseUntil, CancellationToken ct);

    /// <summary>Renews only the unchanged live generation and owner.</summary>
    /// <param name="job">The exact claim.</param>
    /// <param name="now">The authoritative clock.</param>
    /// <param name="leaseUntil">The new bounded exclusive lease expiry.</param>
    /// <param name="ct">Worker cancellation.</param>
    /// <returns>False when cancellation, revision, replacement or expiry removed ownership.</returns>
    Task<bool> RenewAsync(CleanupReviewJob job, DateTimeOffset now, DateTimeOffset leaseUntil, CancellationToken ct);
    /// <summary>Captures exact current scope, canonical recipient bindings and safety generation in one read snapshot.</summary>
    /// <param name="job">The unchanged live worker claim.</param>
    /// <param name="now">The authoritative snapshot clock.</param>
    /// <param name="ct">Worker cancellation.</param>
    /// <returns>Coherent worker-only evidence, or null if ownership or plan binding was lost.</returns>
    Task<CleanupReviewEvidence?> CaptureAsync(CleanupReviewJob job, DateTimeOffset now, CancellationToken ct);

    /// <summary>Uses the draft writer's indexed evidence for an explicit selection without changing plan state.</summary>
    /// <param name="selection">The selected keys and policy, optionally from an existing plan.</param>
    /// <param name="now">The authoritative policy clock.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The current policy and inventory evidence for the selected keys.</returns>
    Task<CleanupCandidate[]> PreviewAsync(CleanupBatch selection, DateTimeOffset now, CancellationToken ct);

    /// <summary>Rechecks one executing scope against current indexed safety facts and its complete source family.</summary>
    /// <param name="batch">The full plan whose existing claims must still match.</param>
    /// <param name="target">The selected target in that plan.</param>
    /// <param name="now">The authoritative policy clock.</param>
    /// <param name="ct">Execution cancellation.</param>
    /// <returns>Current evidence for this target only, or null when its scope disappeared.</returns>
    Task<CleanupTargetEvidence?> ReadTargetAsync(CleanupBatch batch, CleanupTarget target, DateTimeOffset now, CancellationToken ct);
    /// <summary>Resumes one bounded page of one-time indexed eligible-header catch-up; lifecycle triggers cover concurrent changes.</summary>
    /// <param name="limit">Between one and one hundred headers.</param>
    /// <param name="now">The authoritative scheduling clock.</param>
    /// <param name="ct">Worker cancellation.</param>
    /// <returns>The processed header count; an empty phase or durable completion returns zero.</returns>
    Task<int> CatchUpAsync(int limit, DateTimeOffset now, CancellationToken ct);
    /// <summary>Atomically publishes a complete immutable generation only while its owner, evidence and clock bounds remain current.</summary>
    /// <param name="job">The exact live claim.</param>
    /// <param name="evidence">The coherent captured evidence.</param>
    /// <param name="review">Server-built rows for every frozen target.</param>
    /// <param name="now">The authoritative completion clock.</param>
    /// <param name="ct">Worker cancellation.</param>
    /// <returns>False when ownership, facts or freshness changed; no partial result is published.</returns>
    Task<bool> CompleteAsync(CleanupReviewJob job, CleanupReviewEvidence evidence, CleanupExecutionReview review, DateTimeOffset now, CancellationToken ct);

    /// <summary>Records a safe failure code only for the still-owned generation, retaining previous display data.</summary>
    /// <param name="job">The exact claim.</param>
    /// <param name="now">The authoritative clock.</param>
    /// <param name="ct">Worker cancellation.</param>
    /// <returns>False when a newer request or cancellation already replaced this claim.</returns>
    Task<bool> FailAsync(CleanupReviewJob job, DateTimeOffset now, CancellationToken ct);
    /// <summary>Reads one generation-bound page for the complete frozen selection; never materializes unrelated rows or child arrays.</summary>
    /// <param name="batchId">The exact plan.</param>
    /// <param name="revision">The exact canonical revision.</param>
    /// <param name="generation">The immutable generation displayed.</param>
    /// <param name="request">Bounded size and revision-bound continuation.</param>
    /// <param name="now">The authoritative display clock.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <returns>One immutable page with authoritative snapshot counts and current staleness.</returns>
    Task<CleanupReviewPage<CleanupReviewItem>> ItemsAsync(string batchId, int revision, long generation, ListingRequest request, DateTimeOffset now, CancellationToken ct);

    /// <summary>Reads one generation-bound page for one captured item; never materializes unrelated rows or child arrays.</summary>
    /// <param name="batchId">The exact plan.</param>
    /// <param name="revision">The exact canonical revision.</param>
    /// <param name="generation">The immutable generation displayed.</param>
    /// <param name="itemPosition">The stable captured item position.</param>
    /// <param name="request">Bounded size and revision-bound continuation.</param>
    /// <param name="now">The authoritative display clock.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <returns>One immutable page with authoritative snapshot counts and current staleness.</returns>
    Task<CleanupReviewPage<CleanupAction>> ActionsAsync(string batchId, int revision, long generation, int itemPosition, ListingRequest request, DateTimeOffset now, CancellationToken ct);

    /// <summary>Reads one generation-bound page for one captured operation; never materializes unrelated rows or child arrays.</summary>
    /// <param name="batchId">The exact plan.</param>
    /// <param name="revision">The exact canonical revision.</param>
    /// <param name="generation">The immutable generation displayed.</param>
    /// <param name="itemPosition">The stable captured item position.</param>
    /// <param name="actionPosition">The stable captured operation position.</param>
    /// <param name="request">Bounded size and revision-bound continuation.</param>
    /// <param name="now">The authoritative display clock.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <returns>One immutable page with authoritative snapshot counts and current staleness.</returns>
    Task<CleanupReviewPage<MediaFile>> FilesAsync(string batchId, int revision, long generation, int itemPosition, int actionPosition, ListingRequest request, DateTimeOffset now, CancellationToken ct);

    /// <summary>Reads one generation-bound page for one captured item's frozen labels; never materializes unrelated rows or child arrays.</summary>
    /// <param name="batchId">The exact plan.</param>
    /// <param name="revision">The exact canonical revision.</param>
    /// <param name="generation">The immutable generation displayed.</param>
    /// <param name="itemPosition">The stable captured item position.</param>
    /// <param name="request">Bounded size and revision-bound continuation.</param>
    /// <param name="now">The authoritative display clock.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <returns>One immutable page with authoritative snapshot counts and current staleness.</returns>
    Task<CleanupReviewPage<string>> EpisodesAsync(string batchId, int revision, long generation, int itemPosition, ListingRequest request, DateTimeOffset now, CancellationToken ct);

    /// <summary>Reconstructs and verifies a complete immutable manifest only for background preparation or execution.</summary>
    /// <param name="batchId">The exact plan.</param>
    /// <param name="reviewId">The immutable snapshot identifier.</param>
    /// <param name="revision">The exact captured revision.</param>
    /// <param name="requireConsumed">Execution requires the one-use confirmation marker.</param>
    /// <param name="ct">Worker cancellation.</param>
    /// <returns>The captured manifest; never call this method from an HTTP handler.</returns>
    Task<CleanupExecutionReview> ManifestAsync(string batchId, string reviewId, int revision, bool requireConsumed, CancellationToken ct);
    /// <summary>Atomically consumes current review metadata and queues the canonical plan; never loads result rows or takes the import gate.</summary>
    /// <param name="batchId">The exact plan.</param>
    /// <param name="reviewId">The unconsumed immutable review.</param>
    /// <param name="actor">The authenticated administrator identity.</param>
    /// <param name="now">The authoritative confirmation clock.</param>
    /// <param name="ct">Caller cancellation.</param>
    Task ConsumeAsync(string batchId, string reviewId, string actor, DateTimeOffset now, CancellationToken ct);

    /// <summary>Releases only the matching queued attempt after queue-full rejection; the old review remains permanently consumed.</summary>
    /// <param name="batchId">The exact plan.</param>
    /// <param name="reviewId">The exact rejected queue attempt.</param>
    /// <param name="now">The authoritative clock.</param>
    /// <param name="ct">Caller cancellation.</param>
    Task ReleaseAsync(string batchId, string reviewId, DateTimeOffset now, CancellationToken ct);

    /// <summary>Updates only a live owned generation's safe, bounded phase name.</summary>
    /// <param name="job">The exact claim.</param>
    /// <param name="phase">One known preparation phase.</param>
    /// <param name="now">The authoritative clock.</param>
    /// <param name="ct">Worker cancellation.</param>
    /// <returns>False after ownership or freshness of the claim was lost.</returns>
    Task<bool> PhaseAsync(CleanupReviewJob job, string phase, DateTimeOffset now, CancellationToken ct);
}
