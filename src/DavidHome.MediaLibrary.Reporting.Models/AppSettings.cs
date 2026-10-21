namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>Editable application settings stored separately from host startup configuration.</summary>
public record AppSettings : Entity
{
    /// <summary>Creates editable application defaults with the singleton settings document identifier.</summary>
    public AppSettings()
    {
        Id = "settings";
    }
    /// <summary>The interval between complete provider synchronization attempts.</summary>
    public int SyncMinutes { get; set; } = 60;
    /// <summary>The active viewing threshold for a qualified session play.</summary>
    public int MinimumPlaySeconds { get; set; } = 120;
    /// <summary>The required notice duration in days, captured at approval for a batch.</summary>
    public int NoticeDays { get; set; } = 7;
    /// <summary>The saved public application root for authenticated report links, used when no host override is configured.</summary>
    public string ApplicationUrl { get; set; } = "";
    /// <summary>Whether configured recipients must be informed before the approved notice period begins.</summary>
    public bool RequireNotices { get; set; } = true;
    /// <summary>Whether administrators may request optional AI rule proposals.</summary>
    public bool AiEnabled { get; set; }
    /// <summary>The configured OpenAI model identifier that supports structured Responses output.</summary>
    public string AiModel { get; set; } = "";
    /// <summary>The encrypted OpenAI API credential; never include it in settings responses.</summary>
    public string AiKeyCiphertext { get; set; } = "";
    /// <summary>The editable SMTP sender and encrypted authentication settings.</summary>
    public SmtpSettings Smtp { get; set; } = new();
}
