namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>The provenance and level of detail of playback evidence.</summary>
public enum EvidenceKind
{
    /// <summary>Imported history with measured active duration.</summary>
    DetailedSession,
    /// <summary>Native history records without reliable active duration.</summary>
    NativeHistory,
    /// <summary>An all-time mutable provider counter, never summed into session plays.</summary>
    ProviderCounter,
    /// <summary>Conservative duration accumulated from live session sampling.</summary>
    ObservedSession
}
