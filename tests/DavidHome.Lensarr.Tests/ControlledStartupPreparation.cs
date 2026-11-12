using DavidHome.Lensarr.Operations;

namespace DavidHome.Lensarr.Tests;

internal sealed class ControlledStartupPreparation(IStartupPreparation preparation, StartupPreparationControl control) : IStartupPreparation
{
    public IReadOnlyList<StartupStep> Steps => [.. preparation.Steps.Select(step => new StartupStep(step.Phase, ct => control.RunAsync(step, ct)))];
}
