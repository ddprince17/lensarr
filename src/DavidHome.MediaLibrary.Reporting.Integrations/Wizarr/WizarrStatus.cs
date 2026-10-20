namespace DavidHome.MediaLibrary.Reporting.Integrations.Wizarr;

/// <summary>Required membership/invitation totals and optional invitation-state counts from Wizarr.</summary>
internal sealed record WizarrStatus(
    int Users,
    int Invites,
    int Pending = 0,
    int Expired = 0);
