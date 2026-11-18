namespace DavidHome.Lensarr.Models;

/// <summary>Whitelisted administrator routing metadata, independent of a safe human-readable error.</summary>
/// <param name="Kind">Whether current recipient review, another recipient action or plan refresh is needed.</param>
/// <param name="Reason">The precise stable failure category.</param>
/// <param name="PersonId">The captured recipient identifier, when the conflict is recipient-local.</param>
/// <param name="Action">An existing supported administrator action.</param>
public sealed record NoticePreparationProblem(NoticePreparationKind Kind, NoticePreparationReason Reason, string? PersonId,
    NoticePreparationAction Action);
