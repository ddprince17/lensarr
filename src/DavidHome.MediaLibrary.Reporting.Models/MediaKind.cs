namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>The catalog level of a movie, television series or episode.</summary>
public enum MediaKind
{
    /// <summary>A whole movie, including distinct source copies and editions.</summary>
    Movie,
    /// <summary>A whole television series whose episodes retain source-level evidence.</summary>
    Series,
    /// <summary>An episode source item aggregated into its logical television series.</summary>
    Episode
}
