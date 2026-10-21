namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>The lifecycle state of a reviewed deletion plan.</summary>
public enum BatchStatus
{
    /// <summary>An unapproved exact title selection and captured inventory.</summary>
    Draft,
    /// <summary>A reviewed plan waiting for notice completion, its waiting period or execution.</summary>
    Approved,
    /// <summary>A plan currently evaluating and attempting individual target deletions.</summary>
    Executing,
    /// <summary>A finished plan whose targets retain their individual outcomes.</summary>
    Completed,
    /// <summary>An unexecuted plan cancelled by an administrator.</summary>
    Cancelled
}
