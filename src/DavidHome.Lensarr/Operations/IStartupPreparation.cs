namespace DavidHome.Lensarr.Operations;

/// <summary>Defines the ordered preparation work supervised by the host.</summary>
public interface IStartupPreparation
{
    /// <summary>Identity, reporting and recovery operations in dependency order.</summary>
    IReadOnlyList<StartupStep> Steps { get; }
}
