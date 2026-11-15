namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class CleanupLoadTestEnvironment
{
    [AssemblyCleanup]
    public static void Cleanup()
    {
        CleanupLoadFixture.DeleteDatabase();
    }
}
