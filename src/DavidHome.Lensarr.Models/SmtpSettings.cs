namespace DavidHome.Lensarr.Models;

/// <summary>TLS SMTP connection and sender configuration with an encrypted password.</summary>
public record SmtpSettings
{
    /// <summary>The SMTP server hostname.</summary>
    public string Host { get; set; } = "";
    /// <summary>The SMTP service port.</summary>
    public int Port { get; set; } = 587;
    /// <summary>The SMTP encryption mode, starttls or ssl.</summary>
    public string Security { get; set; } = "starttls";
    /// <summary>Whether to trust a self-signed SMTP certificate; hostname, validity dates and other errors remain checked. Defaults to false.</summary>
    public bool AllowSelfSignedCertificates { get; set; }
    /// <summary>The local login or configured SMTP authentication username.</summary>
    public string Username { get; set; } = "";
    /// <summary>The encrypted SMTP password; blank updates preserve the saved value.</summary>
    public string PasswordCiphertext { get; set; } = "";
    /// <summary>The validated sender email address.</summary>
    public string FromAddress { get; set; } = "";
    /// <summary>The sender display name shown in recipient notices.</summary>
    public string FromName { get; set; } = "Lensarr";
}
