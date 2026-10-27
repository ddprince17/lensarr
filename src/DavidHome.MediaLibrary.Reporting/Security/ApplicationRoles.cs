namespace DavidHome.MediaLibrary.Reporting.Security;

/// <summary>The application roles persisted and issued by ASP.NET Core Identity.</summary>
public static class ApplicationRoles
{
    /// <summary>May configure connections, manage accounts and review library cleanup.</summary>
    public const string Administrator = "admin";

    /// <summary>May access the reporting available to a linked media person.</summary>
    public const string Viewer = "viewer";
}
