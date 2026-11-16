using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Enforces the captured Notices-and-Waiting lifetime without depending on a background phase tick.</summary>
public static class NoticeLinkLifetime
{
    /// <summary>Authorizes only the captured recipient/revision through the actual captured waiting deadline.</summary>
    /// <param name="access">Same-transaction canonical state and durable revocation evidence.</param>
    /// <param name="now">The authoritative server clock.</param>
    /// <returns>Whether this read-only capability remains valid.</returns>
    public static bool Active(PublicNoticeAccess access, DateTimeOffset now)
    {
        var grant = access.Grant;
        if (access.Revoked || access.Cancelled || !access.RecipientCaptured ||
            access.Status is not (BatchStatus.Notices or BatchStatus.Waiting) || access.Revision != grant.Revision ||
            access.NoticesStartedAt != grant.NoticesStartedAt || access.NoticeDays != grant.NoticeDays ||
            access.Person.IsSystemIdentity ||
            access.Person.SystemIdentityInvalidatedAt >= grant.NoticesStartedAt || access.Person.MergedIntoId is not null || !access.Person.ReportEnabled || !access.Person.LibraryAccessConfirmed ||
            !NoticeTokens.Equal(grant.PreferenceFingerprint, NoticeTokens.Preferences(access.Person)))
        {
            return false;
        }
        if (!LibraryAccessRules.RequirementsAvailable(access.Person, grant.LibraryAccessRequirements, now))
        {
            return false;
        }
        if (access.NoticesCompletedAt is null)
        {
            return access.Status == BatchStatus.Notices && access.DeleteAfter is null && access.CapturedDeadline is null;
        }
        if (access.NoticeDays is < 0 or > 3650 || access.DeleteAfter is null || access.CapturedDeadline is null ||
            access.NoticesCompletedAt.Value > DateTimeOffset.MaxValue.AddDays(-access.NoticeDays))
        {
            return false;
        }
        var deadline = access.NoticesCompletedAt.Value.AddDays(access.NoticeDays);
        return access.DeleteAfter == deadline && access.CapturedDeadline == deadline && now < deadline;
    }
}
