namespace DavidHome.Lensarr.Contracts;

/// <summary>Reports preparation stages without exposing catalog records or credentials.</summary>
public interface IReportingInitializationProgress
{
    /// <summary>Identifies the current database preparation stage.</summary>
    /// <param name="stage">An application-defined stage identifier, never user data.</param>
    void Report(string stage);
}
