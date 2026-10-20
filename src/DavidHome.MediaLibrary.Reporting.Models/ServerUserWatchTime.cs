namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>Server-reported all-time duration for one account, separate from item/session evidence.</summary>
public sealed record ServerUserWatchTime
{
    /// <summary>The provider account identifier, normalized through verified owner aliases.</summary>
    public string ExternalUserId { get; init; } = "";
    /// <summary>Total movie viewing seconds reported by the server, without runtime estimates.</summary>
    public long MovieSeconds { get; init; }
    /// <summary>Total episode viewing seconds reported by the server, without runtime estimates.</summary>
    public long SeriesSeconds { get; init; }
}
