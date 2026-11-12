namespace DavidHome.Lensarr.Operations;

/// <summary>One ordered, cancellable application preparation operation.</summary>
/// <param name="Phase">A fixed identifier used for public progress and diagnostic logs.</param>
/// <param name="Run">The owned operation, which must finish before its dependent steps begin.</param>
public sealed record StartupStep(string Phase, Func<CancellationToken, Task> Run);
