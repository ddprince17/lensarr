namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>A persisted document with a stable application identifier.</summary>
public abstract record Entity
{
    /// <summary>The stable application document identifier.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
}
