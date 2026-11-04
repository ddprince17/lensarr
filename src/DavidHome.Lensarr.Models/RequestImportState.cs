namespace DavidHome.Lensarr.Models;

/// <summary>Freshness and availability of a source's retained request evidence.</summary>
public enum RequestImportState
{
    /// <summary>A recent successful import with no reported completeness warning.</summary>
    Current,
    /// <summary>The last import is older than twice the configured import interval.</summary>
    Stale,
    /// <summary>The last import reported a failure or connection configuration is incomplete.</summary>
    Unavailable,
    /// <summary>No successful import has been recorded.</summary>
    NotImported,
    /// <summary>The source is disabled; only retained evidence is available.</summary>
    Disabled,
    /// <summary>The source reported incomplete evidence in its latest import.</summary>
    Incomplete
}
