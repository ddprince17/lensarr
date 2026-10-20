using System.ComponentModel.DataAnnotations;
using DavidHome.MediaLibrary.Reporting.AI.OpenAI;
using DavidHome.MediaLibrary.Reporting.Configuration;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Integrations;
using DavidHome.MediaLibrary.Reporting.Security;
using DavidHome.MediaLibrary.Reporting.Storage.Sqlite;
using Microsoft.Extensions.Configuration;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class ServiceStandardsTests
{
    [TestMethod]
    public async Task ConcurrentLeaseDisposalReleasesExactlyOneAcquisition()
    {
        using var gate = new OperationGate();
        var first = await gate.EnterAsync();

        await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(first.Dispose)));
        using var second = await gate.EnterAsync();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => gate.EnterAsync(cancellation.Token));
        first.Dispose();
    }

    [TestMethod]
    public void MissingDependenciesFailAtConstruction()
    {
        using var gate = new OperationGate();
        Assert.ThrowsException<ArgumentNullException>(() => new CatalogService(null!));
        Assert.ThrowsException<ArgumentNullException>(() => new PersonAccountService(null!, gate));
        Assert.ThrowsException<ArgumentNullException>(() => new PersonAccountService(new FaultingReportingStore(null!), null!));
        Assert.ThrowsException<ArgumentNullException>(() => new PlatformHttp(null!, new PlainSecrets()));
        Assert.ThrowsException<ArgumentNullException>(() => new OpenAiRuleInterpreter(null!, new PlainSecrets()));
        Assert.ThrowsException<ArgumentNullException>(() => new SecretProtector(null!));
        Assert.ThrowsException<ArgumentException>(() => new SqliteReportingStore(" "));
    }

    [TestMethod]
    public void HostConfigurationRejectsAnEmptyDataDirectory()
    {
        var options = new ReportingOptions { DataPath = " " };
        var errors = new List<ValidationResult>();

        var valid = Validator.TryValidateObject(options, new ValidationContext(options), errors, true);

        Assert.IsFalse(valid);
        Assert.IsTrue(errors.Any(e => e.MemberNames.Contains(nameof(ReportingOptions.DataPath))));
    }

    [TestMethod]
    public void HostSettingsPreserveTheOperatingSystemDataDirectoryAndAllowExplicitOverrides()
    {
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(repository.FullName, "DavidHome.MediaLibrary.Reporting.sln")))
        {
            repository = repository.Parent ?? throw new InvalidOperationException("Repository root not found.");
        }
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(repository.FullName, "src", "DavidHome.MediaLibrary.Reporting", "appsettings.json"))
            .Build();

        var options = configuration.GetSection(ReportingOptions.SectionName).Get<ReportingOptions>()!;

        Assert.IsTrue(Path.IsPathFullyQualified(options.DataPath));
        Assert.AreEqual(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), Path.GetDirectoryName(options.DataPath));
        Assert.AreEqual("LibraryLens", Path.GetFileName(options.DataPath));
        Assert.IsFalse(options.DataPath.StartsWith(repository.FullName + Path.DirectorySeparatorChar, StringComparison.Ordinal));

        var overridePath = Path.Combine(Path.GetTempPath(), "library-data-override");
        configuration["Reporting:DataPath"] = overridePath;
        Assert.AreEqual(overridePath, configuration.GetSection(ReportingOptions.SectionName).Get<ReportingOptions>()!.DataPath);
    }

    [TestMethod]
    [DoNotParallelize]
    public void LinuxDataDirectoryHonorsANonexistentXdgDataHome()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Inconclusive("XDG data directory behavior is specific to Linux.");
        }
        var previous = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        var directory = Path.Combine(Path.GetTempPath(), "library-xdg-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", directory);

            var options = new ReportingOptions();

            Assert.AreEqual(Path.Combine(directory, "LibraryLens"), options.DataPath);
            Assert.IsFalse(Directory.Exists(directory), "Configuration must resolve a not-yet-created application data directory.");
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", previous);
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }
}
