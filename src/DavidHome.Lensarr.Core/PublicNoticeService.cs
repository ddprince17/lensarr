using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Issues read-only frozen notices and authorizes every public read against canonical state.</summary>
/// <param name="queries">Bounded reporting-only reads.</param>
/// <param name="protection">Purpose-separated mail and paging protection.</param>
/// <param name="clock">The authoritative expiry clock.</param>
public sealed class PublicNoticeService(IPublicNoticeQueries queries, INoticeProtection protection, TimeProvider clock)
{
    private readonly IPublicNoticeQueries _queries = queries ?? throw new ArgumentNullException(nameof(queries));
    private readonly INoticeProtection _protection = protection ?? throw new ArgumentNullException(nameof(protection));
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));

    /// <summary>Prepares a unique capability and full immutable item snapshot without any store writes.</summary>
    /// <param name="batch">The captured active notice revision.</param>
    /// <param name="person">The captured canonical recipient.</param>
    /// <param name="report">The full verified entitled report.</param>
    /// <param name="allowKeepRequests">Explicit new-mail issuance of a separate keep proof; read-only callers remain read-only.</param>
    /// <param name="applicationUrl">The trusted configured root, required only for explicit keep issuance.</param>
    /// <param name="acknowledgement">An explicit new-recipient approval, revalidated by the canonical queue writer.</param>
    /// <param name="currentCapture">A separate current-scope binding for this newly prepared envelope, never an approval replacement.</param>
    /// <returns>Atomic queue inputs, including the ephemeral bearer.</returns>
    public PublicNoticeIssue Issue(CleanupBatch batch, Person person, RecipientReport report, bool allowKeepRequests = false, string? applicationUrl = null,
        NoticeRecipientAcknowledgement? acknowledgement = null, CurrentNoticeScopeCapture? currentCapture = null)
    {
        if (batch.Status != BatchStatus.Notices || batch.NoticesStartedAt is null || batch.CancellationRequestedAt is not null ||
            !batch.NoticeRecipientIds.Contains(person.Id) || batch.NoticeExclusions.Any(exclusion => exclusion.PersonId == person.Id) || person.IsSystemIdentity || person.MergedIntoId is not null || !person.ReportEnabled ||
            !person.LibraryAccessConfirmed || !LibraryAccessRules.Available(person, _clock.GetUtcNow()) || report.IdentityVerificationFailed || report.PersonId != person.Id ||
            report.BatchId != batch.Id || report.BatchRevision != batch.Revision)
        {
            throw new ReportingException("Review the active notice plan and recipient before preparing a private link.", 409);
        }
        var token = NoticeTokens.Create();
        var hash = NoticeTokens.Hash(token)!;
        var keepProof = allowKeepRequests && report.Requested.Length + report.Other.Length > 0 ? NoticeTokens.Create() : null;
        var grant = new PublicNoticeGrant
        {
            Id = hash,
            RecipientAcknowledgementId = acknowledgement?.Id,
            RecipientAcknowledgementScope = acknowledgement?.ScopeHash,
            CurrentNoticeScopeCapture = currentCapture,
            KeepOrigin = keepProof is null ? "" : new Uri(ApplicationRoot(applicationUrl ?? "")).GetLeftPart(UriPartial.Authority),
            BatchId = batch.Id,
            Revision = batch.Revision,
            NoticesStartedAt = batch.NoticesStartedAt.Value,
            NoticeDays = batch.NoticeDays,
            PersonId = person.Id,
            PreferenceFingerprint = NoticeTokens.Preferences(person),
            PlanName = report.BatchName,
            TotalItems = report.Requested.Length + report.Other.Length,
            LibraryAccessRequirements = report.Requested.Concat(report.Other).Select(item => item.AuthorizedLibraryIds).Where(ids => ids.Length > 0).ToArray(),
            Warnings = [.. report.Warnings]
        };
        var targets = batch.Targets.ToDictionary(target => target.ItemKey, StringComparer.Ordinal);
        var items = NoticeEmail.Ordered(report).Select((entry, position) => new PublicNoticeItem
        {
            Id = hash + ":" + position.ToString("D10", System.Globalization.CultureInfo.InvariantCulture),
            GrantId = hash,
            Position = position,
            Requested = entry.Requested,
            Item = entry.Item,
            Target = targets[entry.Item.ItemKey] with
            {
                Actions = [],
                NoticeAssetFingerprint = targets[entry.Item.ItemKey].AssetKeys.Length > 0
                    ? NoticeAssetImpact.Fingerprint(targets[entry.Item.ItemKey].AssetKeys) : "",
                AssetKeys = [],
                DeletedSourceItemIds = []
            }
        }).ToArray();
        if (keepProof is not null)
        {
            grant = grant with { KeepItemProofs = items.Select(NoticeTokens.KeepItemHash).ToArray() };
            grant = grant with { KeepProofHash = NoticeTokens.KeepHash(grant, keepProof)! };
        }
        return new PublicNoticeIssue(grant, items, token, keepProof);
    }

    /// <summary>Builds a trusted absolute fragment link without consulting request headers.</summary>
    /// <param name="applicationUrl">The configured public root, including any proxy prefix.</param>
    /// <param name="token">The freshly created opaque bearer.</param>
    /// <param name="keepProof">The optional independent new-mail write proof.</param>
    /// <returns>The private recipient link.</returns>
    public static string Link(string applicationUrl, string token, string? keepProof = null)
    {
        if (NoticeTokens.Hash(token) is null)
        {
            throw new ArgumentException("The private link could not be prepared.", nameof(token));
        }
        if (keepProof is not null && NoticeTokens.KeepHash(NoticeTokens.Hash(token)!, keepProof) is null)
        {
            throw new ArgumentException("The keep request link could not be prepared.", nameof(keepProof));
        }
        return ApplicationRoot(applicationUrl) + "/notice/#" + token + (keepProof is null ? "" : "." + keepProof);
    }

    /// <summary>Validates the configured public root without consulting any request header.</summary>
    /// <param name="applicationUrl">The configured public application URL.</param>
    /// <returns>The normalized trusted root including its path prefix.</returns>
    public static string ApplicationRoot(string applicationUrl)
    {
        if (string.IsNullOrWhiteSpace(applicationUrl) || applicationUrl.Length > 2000 || applicationUrl.Any(char.IsControl) ||
            !Uri.TryCreate(applicationUrl.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            throw new ReportingException("Configure a valid public application URL that recipients can reach before sending notices. No notice was queued.");
        }
        return uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
    }

    /// <summary>Protects prepared mail for durable queued delivery.</summary>
    /// <param name="content">The prepared private mail.</param>
    /// <returns>The authenticated encrypted envelope.</returns>
    public string ProtectMail(NoticeMailContent content) => _protection.ProtectMail(content);

    /// <summary>Reads previously prepared mail for an explicitly authorized retry.</summary>
    /// <param name="ciphertext">The protected persisted envelope.</param>
    /// <returns>The original private mail content.</returns>
    public NoticeMailContent ReadMail(string ciphertext) => _protection.ReadMail(ciphertext);

    /// <summary>Checks current canonical authorization without issuing or changing any state.</summary>
    /// <param name="token">The untrusted opaque bearer.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>Current access evidence when authorized, otherwise null.</returns>
    public async Task<PublicNoticeAccess?> AccessAsync(string token, CancellationToken ct)
    {
        var hash = NoticeTokens.Hash(token);
        if (hash is null)
        {
            return null;
        }
        var access = await _queries.AccessAsync(hash, ct).ConfigureAwait(false);
        return access is not null && NoticeTokens.Equal(hash, access.Grant.Id) && NoticeLinkLifetime.Active(access, _clock.GetUtcNow()) ? access : null;
    }

    /// <summary>Returns one authorized bounded page and truthful full/search counts.</summary>
    /// <param name="token">The untrusted bearer, never a recipient or plan identifier.</param>
    /// <param name="search">The single global word-prefix search.</param>
    /// <param name="cursor">The optional protected continuation.</param>
    /// <param name="pageSize">The bounded page size, default ten and maximum fifty.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <param name="filter">The validated frozen-section filter; it never changes the capability’s authority.</param>
    /// <param name="keepProof">The optional independent memory-only write proof.</param>
    /// <returns>The public-safe page.</returns>
    public async Task<PublicNoticePage> PageAsync(string token, string? search, string? cursor, int pageSize, CancellationToken ct, NoticeItemFilter filter = NoticeItemFilter.All, string? keepProof = null)
    {
        var hash = NoticeTokens.Hash(token) ?? throw InvalidLink();
        if (pageSize is < 1 or > 50)
        {
            throw new ReportingException("Choose a page size between 1 and 50.");
        }
        if (!Enum.IsDefined(filter))
        {
            throw new ReportingException("Choose All, Related to my requests, or Other planned items.");
        }
        var normalized = NoticeTokens.Search(search);
        var state = cursor is null ? new PublicNoticeCursor(hash, normalized, -1, 0) { Filter = filter } : _protection.ReadCursor(cursor);
        if (state is null || !NoticeTokens.Equal(state.GrantId, hash) || state.Search != normalized || state.Filter != filter || state.After < -1 || state.Seen < 0)
        {
            throw new ReportingException("The paging request is invalid. Start again from the first page.");
        }
        var keepAccess = string.IsNullOrEmpty(keepProof) ? null : await _queries.AccessAsync(hash, ct).ConfigureAwait(false);
        var keepHash = keepAccess is null || keepProof is null ? null : NoticeTokens.KeepHash(keepAccess.Grant, keepProof);
        var read = await _queries.PageAsync(hash, normalized, state.After, pageSize, ct, filter, keepHash).ConfigureAwait(false);
        if (read is null || !NoticeTokens.Equal(hash, read.Access.Grant.Id) || !NoticeLinkLifetime.Active(read.Access, _clock.GetUtcNow()) || !read.InventoryVerified)
        {
            throw InvalidLink();
        }
        if (state.Seen > read.Matches)
        {
            throw new ReportingException("The paging request is invalid. Start again from the first page.");
        }
        var next = read.HasMore && read.Items.Length > 0 ? _protection.ProtectCursor(new PublicNoticeCursor(hash, normalized,
            read.Items[^1].Position, state.Seen + read.Items.Length)
        { Filter = filter }) : null;
        return new PublicNoticePage(read.Access.Grant.PlanName, read.Access.Grant.TotalItems, read.Matches,
            read.Items.Length > 0 ? state.Seen + 1 : 0,
            [.. read.Items.Select(row => new PublicNoticeEntry(row.Item.Title, row.Item.Reason, row.Requested, row.Item.RequestContext, row.Item.EpisodeLabels)
            {
                Relationship = row.Item.Relationship,
                Position = PublicNoticeKeepService.Authorized(read.Access.Grant, keepProof) ? row.Position : null,
                KeepStatus = read.KeepStates.GetValueOrDefault(row.Position)
            })], next, read.Access.CapturedDeadline, _clock.GetUtcNow())
        {
            FilterTotal = read.FilterTotal,
            KeepRequestsSupported = read.Access.Grant.KeepProofHash.Length == 64,
            CanRequestKeep = PublicNoticeKeepService.Authorized(read.Access.Grant, keepProof)
        };
    }

    private static ReportingException InvalidLink() => new("This private notice link is invalid or has expired.", 404);
}
