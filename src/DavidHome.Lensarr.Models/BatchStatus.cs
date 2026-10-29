namespace DavidHome.Lensarr.Models;

/// <summary>The lifecycle state of a reviewed deletion plan.</summary>
public enum BatchStatus
{
    /// <summary>An unapproved exact title selection and captured inventory.</summary>
    Draft,
    /// <summary>A plan preparing or delivering notices without authorizing any media changes.</summary>
    Notices,
    /// <summary>Notices are complete and the selected waiting period is running.</summary>
    Waiting,
    /// <summary>The waiting period has ended and a fresh administrator review is required.</summary>
    Ready,
    /// <summary>A fresh final review was confirmed and execution is queued.</summary>
    Queued,
    /// <summary>A plan currently evaluating and attempting individual target deletions.</summary>
    Executing,
    /// <summary>A finished plan whose targets retain their individual outcomes.</summary>
    Completed,
    /// <summary>An unexecuted plan cancelled by an administrator.</summary>
    Cancelled
}
