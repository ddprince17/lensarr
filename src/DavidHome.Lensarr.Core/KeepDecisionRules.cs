using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Versioned answer policy and exact owned-protection bindings, without granting public or cleanup authority.</summary>
public static class KeepDecisionRules
{
    /// <summary>Fingerprints the complete original selected scope without exposing its private asset keys.</summary>
    public static string TargetFingerprint(CleanupTarget target) => CleanupActions.Hash(new
    {
        Domain = "lensarr.keep.selection.v1",
        target.ItemKey,
        target.ParentTitleKey,
        target.ScopeKind,
        target.SeasonNumber,
        target.EpisodeNumber,
        target.Fingerprint,
        target.SourceItemIds,
        target.LibraryIds,
        target.EpisodeSourceItemIds,
        target.AssetKeys
    });

    /// <summary>Proves the exact rule created by one answer; any independent edit makes automatic undo unavailable.</summary>
    public static string ProtectionFingerprint(Protection protection) => CleanupActions.Hash(new
    {
        Domain = "lensarr.keep.owned-protection.v1",
        protection.Id,
        protection.KeepRequestId,
        protection.ItemKey,
        protection.ItemKeys,
        protection.Rule,
        protection.ExpiresAt,
        protection.Name,
        protection.Prompt,
        protection.CreatedBy
    });

    /// <summary>Returns a stable policy blocker; current physical/source proof is additionally required on mutation.</summary>
    public static string? Blocker(KeepRequest keep, CleanupBatch? batch, Protection? owned, DateTimeOffset now, bool executionRecorded = false)
    {
        if (batch is null || batch.Status == BatchStatus.Draft || batch.NoticesStartedAt is null)
        {
            return "planUnavailable";
        }
        if (batch.CancellationRequestedAt is not null || batch.Status == BatchStatus.Cancelled)
        {
            return "cancelled";
        }
        if (executionRecorded || batch.ExecutionConfirmedAt is not null || batch.ExecutionReviewId is not null ||
            batch.Status is BatchStatus.Queued or BatchStatus.Executing or BatchStatus.Completed || batch.Targets.Any(target => target.Status != TargetStatus.Pending))
        {
            return "executionStarted";
        }
        var targets = batch.Targets.Where(target => target.ItemKey == keep.ItemKey).ToArray();
        if (targets.Length != 1)
        {
            return "targetUnavailable";
        }
        if (keep.TargetFingerprint is { Length: > 0 } original && !NoticeTokens.Equal(original, TargetFingerprint(targets[0])))
        {
            return "selectionChanged";
        }
        if (keep.Status is not ("pending" or "accepted" or "declined") || keep.DecisionVersion < 0)
        {
            return "unsupportedStatus";
        }
        if (batch.Status is BatchStatus.Waiting or BatchStatus.Ready &&
            (batch.NoticesCompletedAt is null || batch.DeleteAfter is null || batch.NoticeDays is < 0 or > 3650 ||
                batch.NoticesCompletedAt > DateTimeOffset.MaxValue.AddDays(-batch.NoticeDays) || batch.DeleteAfter != batch.NoticesCompletedAt.Value.AddDays(batch.NoticeDays)))
        {
            return "planUnavailable";
        }
        if (keep.Status == "pending")
        {
            if (keep.DecisionVersion != 0 || keep.DecidedAt is not null || keep.DecisionPlanRevision is not null || keep.DecisionProtectionId is not null)
            {
                return "unsupportedStatus";
            }
            return batch.Status is BatchStatus.Notices or BatchStatus.Waiting or BatchStatus.Ready ? null : "planUnavailable";
        }
        if (batch.Status is not (BatchStatus.Notices or BatchStatus.Waiting) || batch.DeleteAfter <= now)
        {
            return "waitingExpired";
        }
        if (keep.DecisionPlanRevision is { } revision && revision != batch.Revision)
        {
            return "planRevisionChanged";
        }
        if (keep.Status == "accepted")
        {
            if (keep.DecisionProtectionId is null || string.IsNullOrEmpty(keep.DecisionProtectionFingerprint))
            {
                return "legacyProtectionOwnership";
            }
            if (owned is not null && (owned.Id != keep.DecisionProtectionId || owned.KeepRequestId != keep.Id ||
                owned.ItemKey != keep.ItemKey || !NoticeTokens.Equal(keep.DecisionProtectionFingerprint, ProtectionFingerprint(owned))))
            {
                return "protectionChanged";
            }
        }
        return null;
    }

    /// <summary>Explains one known blocker without implying that a preservation decision authorizes deletion.</summary>
    public static string Message(string blocker) => blocker switch
    {
        "cancelled" => "This plan was cancelled. Its keep decisions cannot be changed.",
        "executionStarted" => "Execution has already been confirmed or recorded. Review the plan history; keep decisions cannot change its outcome.",
        "targetUnavailable" => "The exact captured item is no longer present in this plan. Review the plan before deciding.",
        "selectionChanged" => "The captured selected sources changed. Review the exact planned scope before deciding.",
        "waitingExpired" => "The original waiting period has ended. Terminal answers cannot be changed here; review preservation rules separately.",
        "planRevisionChanged" => "This answer belongs to another plan revision. Refresh and review the plan history.",
        "legacyProtectionOwnership" => "This older accepted answer has no structured preservation-rule ownership record. Review preservation rules separately; it cannot be automatically undone.",
        "protectionChanged" => "The preservation rule was edited independently. Review preservation rules separately; this action will not remove it.",
        "unsupportedStatus" => "This request needs manual history review before a decision can be recorded.",
        _ => "This plan is not available for keep decisions. Refresh and review its current phase."
    };

    /// <summary>Creates the bounded admin/viewer row without exposing internal ownership hashes or private link secrets.</summary>
    public static KeepRequestRow Row(KeepRequest keep, CleanupBatch? batch, Person? person, Protection? owned, DateTimeOffset now, bool administrator, bool executionRecorded = false)
    {
        var blocker = Blocker(keep, batch, owned, now, executionRecorded);
        var target = batch?.Targets.FirstOrDefault(target => target.ItemKey == keep.ItemKey);
        var name = person?.MergedIntoId is null && !string.IsNullOrWhiteSpace(person?.Name) ? person.Name : keep.CapturedPersonName;
        return new()
        {
            Id = keep.Id,
            BatchId = keep.BatchId,
            ItemKey = keep.ItemKey,
            PersonId = keep.PersonId,
            PersonName = !string.IsNullOrWhiteSpace(name) ? name : person?.Name ?? "Former recipient",
            ItemTitle = administrator ? target?.Title ?? (keep.CapturedItemTitle.Length > 0 ? keep.CapturedItemTitle : "Planned item unavailable") : "",
            ScopeLabel = !administrator ? "" : target?.ScopeKind switch
            {
                CleanupScopeKind.Season => target.SeasonNumber is { } season ? "Season " + season : "Selected season",
                CleanupScopeKind.Episode => "Season " + target.SeasonNumber + ", episode " + target.EpisodeNumber,
                _ => "Whole title"
            },
            Reason = keep.Reason,
            Status = keep.Status,
            CreatedAt = keep.CreatedAt,
            DecisionVersion = keep.DecisionVersion,
            PlanRevision = batch?.Revision ?? 0,
            CanDecide = administrator && blocker is null && keep.Status == "pending",
            CanChangeDecision = administrator && blocker is null && keep.Status is "accepted" or "declined",
            DecisionBlocker = administrator ? blocker : null,
            DecisionMessage = administrator && blocker is not null ? Message(blocker) : null,
            DecidedAt = keep.DecidedAt,
            DecidedBy = administrator ? keep.DecidedBy : null,
            DecisionReason = administrator ? keep.DecisionReason : null,
            ProtectionReviewUrl = administrator && blocker is "legacyProtectionOwnership" or "protectionChanged" or "waitingExpired" ? "#exceptions" : null
        };
    }
}
