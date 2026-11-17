using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Accepts only explicit, separately authorized requests for one unchanged frozen notice item.</summary>
public sealed class PublicNoticeKeepService(IReportingStore store, IPublicNoticeQueries queries, OperationGate gate,
    CleanupCoordinator coordinator, CleanupService cleanup, TimeProvider clock)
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
        reason = (reason ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (reason.Length is < 3 or > 1000 || reason.Any(character => char.IsControl(character) && character is not ('\n' or '\r' or '\t')))
        {
            throw new ReportingException("Explain why you would like to keep this item using 3 to 1,000 characters.");
        }
        var hash = NoticeTokens.Hash(token) ?? throw Invalid();
        using var lease = await gate.EnterAccountChangeAsync(ct).ConfigureAwait(false);
        var access = await queries.AccessAsync(hash, ct).ConfigureAwait(false) ?? throw Invalid();
        using var claim = await coordinator.EnterAsync(access.Grant.BatchId, ct).ConfigureAwait(false);
        var item = await RequiredAsync(token, proof, position, ct).ConfigureAwait(false);
        var batch = await store.ReadAsync<CleanupBatch>(item.Access.Grant.BatchId, ct).ConfigureAwait(false) ?? throw Invalid();
        await cleanup.ThrowIfCancelledAsync(batch, ct).ConfigureAwait(false);
        var id = Identity.For(item.Access.Grant.BatchId, item.Item.Item.ItemKey, item.Access.Grant.PersonId);
        var existing = await store.ReadAsync<KeepRequest>(id, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            return Result(existing, true);
        }
        var now = clock.GetUtcNow();
        if (!NoticeLinkLifetime.Active(item.Access, now) || !LibraryAccessRules.RequirementsAvailable(item.Access.Person, [item.Item.Item.AuthorizedLibraryIds], now))
        {
            throw Invalid();
        }
        var keep = new KeepRequest
        {
            Id = id,
            BatchId = item.Access.Grant.BatchId,
            PersonId = item.Access.Grant.PersonId,
            ItemKey = item.Item.Item.ItemKey,
            Reason = reason,
            CreatedAt = now
        };
        var audit = new AuditEntry
        {
            Id = Guid.NewGuid().ToString("N"),
            At = now,
            Actor = "notice-recipient",
            Action = "keep-request.created",
            Detail = JsonSerializer.Serialize(new
            {
                KeepRequestId = id,
                keep.BatchId,
                Revision = item.Access.Grant.Revision,
                keep.PersonId,
                keep.ItemKey,
                Position = position,
                Source = "private-notice"
            }, ModelJson.Options)
        };
        ct.ThrowIfCancellationRequested();
        await store.CommitAsync([ModelJson.Change(keep), ModelJson.Change(audit)], ct).ConfigureAwait(false);
        return Result(keep, false);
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
