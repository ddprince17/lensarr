using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Accepts only explicit, separately authorized requests for one unchanged frozen notice item.</summary>
public sealed class PublicNoticeKeepService(IReportingStore store, IPublicNoticeQueries queries, OperationGate gate,
    CleanupCoordinator coordinator, TimeProvider clock, IKeepRequestStore requests)
{
    /// <summary>Validates a separate purpose-bound proof without treating a read bearer as write authority.</summary>
    /// <param name="grant">The issued immutable read grant.</param>
    /// <param name="proof">The untrusted independent write proof.</param>
    /// <returns>Whether this exact grant permits the narrowly scoped write.</returns>
    public static bool Authorized(PublicNoticeGrant grant, string? proof) => proof is not null && grant.KeepProofHash.Length == 64 &&
        NoticeTokens.KeepHash(grant, proof) is { } hash && NoticeTokens.Equal(grant.KeepProofHash, hash);

    /// <summary>Reads only this frozen recipient's existing request; never creates state on GET.</summary>
    public async Task<PublicKeepRequestResult?> StateAsync(string token, string proof, int position, CancellationToken ct)
    {
        using var lease = await gate.EnterAccountChangeAsync(ct).ConfigureAwait(false);
        var item = await RequiredAsync(token, proof, position, ct).ConfigureAwait(false);
        var keep = await store.ReadAsync<KeepRequest>(Identity.For(item.Access.Grant.BatchId, item.Item.Item.ItemKey, item.Access.Grant.PersonId), ct).ConfigureAwait(false);
        return keep is null ? null : Result(keep, true);
    }

    /// <summary>Creates one durable pending request without changing an existing decision, plan, delivery or deadline.</summary>
    public async Task<PublicKeepRequestResult> CreateAsync(string token, string proof, int position, string reason, CancellationToken ct)
    {
        var result = await SubmitAsync(token, proof, [position], KeepReasons.Normalize(reason, true), false, ct).ConfigureAwait(false);
        var item = result.Items.Single();
        return new(item.Status, item.CreatedAt, item.AlreadySubmitted);
    }

    /// <summary>Atomically requests a bounded explicit frozen subset, preserving every existing request and terminal answer.</summary>
    /// <param name="token">The read capability from the original email.</param>
    /// <param name="proof">The independent memory-held keep proof.</param>
    /// <param name="positions">Between one and one hundred explicit frozen ordinals.</param>
    /// <param name="reason">An optional common explanation.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <returns>Every deduplicated per-item result or a generic failure without partial writes.</returns>
    public Task<PublicKeepBulkResult> CreateBulkAsync(string token, string proof, int[] positions, string? reason, CancellationToken ct) =>
        SubmitAsync(token, proof, positions, KeepReasons.Normalize(reason, false), true, ct);

    private async Task<PublicKeepBulkResult> SubmitAsync(string token, string proof, int[] positions, string reason, bool bulk, CancellationToken ct)
    {
        if (positions is null || positions.Length is < 1 or > 100)
        {
            throw new ReportingException("Select between one and 100 exact notice items.");
        }
        var hash = NoticeTokens.Hash(token) ?? throw Invalid();
        using var lease = await gate.EnterAccountChangeAsync(ct).ConfigureAwait(false);
        var access = await queries.AccessAsync(hash, ct).ConfigureAwait(false);
        if (access is null || !Authorized(access.Grant, proof) || !NoticeLinkLifetime.Active(access, clock.GetUtcNow()))
        {
            throw Invalid();
        }
        using var claim = await coordinator.EnterAsync(access.Grant.BatchId, ct).ConfigureAwait(false);
        return await requests.SubmitAsync(hash, proof, positions, reason, bulk, ct).ConfigureAwait(false);
    }

    private async Task<PublicNoticeKeepItem> RequiredAsync(string token, string proof, int position, CancellationToken ct)
    {
        var hash = NoticeTokens.Hash(token) ?? throw Invalid();
        var binding = await queries.AccessAsync(hash, ct).ConfigureAwait(false);
        if (binding is null || !Authorized(binding.Grant, proof) || !NoticeLinkLifetime.Active(binding, clock.GetUtcNow()))
        {
            throw Invalid();
        }
        var item = await queries.KeepItemAsync(hash, position, ct).ConfigureAwait(false);
        if (item is null || !item.Verified || !Authorized(item.Access.Grant, proof) || !NoticeLinkLifetime.Active(item.Access, clock.GetUtcNow()) ||
            !LibraryAccessRules.RequirementsAvailable(item.Access.Person, [item.Item.Item.AuthorizedLibraryIds], clock.GetUtcNow()))
        {
            throw Invalid();
        }
        return item;
    }

    private static PublicKeepRequestResult Result(KeepRequest keep, bool repeated) =>
        new(keep.Status is "pending" or "accepted" or "declined" ? keep.Status : "reviewRequired", keep.CreatedAt, repeated);

    private static ReportingException Invalid() => new("This keep-request link is invalid, unavailable or has expired. Reopen the original notice email to check access.", 404);
}
