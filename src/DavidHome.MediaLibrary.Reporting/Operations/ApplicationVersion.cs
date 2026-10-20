using System.Reflection;

namespace DavidHome.MediaLibrary.Reporting.Operations;

/// <summary>Build metadata derived from the web assembly&apos;s GitVersion-supplied information.</summary>
public static class ApplicationVersion
{
    /// <summary>The assembly&apos;s semantic version and build metadata supplied during publish.</summary>
    public static string InformationalVersion { get; } = typeof(ApplicationVersion).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0-local";

    /// <summary>The assembly&apos;s semantic version, without commit build metadata, returned by health checks.</summary>
    public static string SemanticVersion { get; } = InformationalVersion.Split('+', 2)[0];
}
