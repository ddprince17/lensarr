namespace DavidHome.Lensarr.Models;

/// <summary>Safe structured SMTP failure categories, independent of arbitrary server response text.</summary>
public enum SmtpFailureReason
{
    /// <summary>The configured sender, port or security mode needs correction.</summary>
    Configuration,
    /// <summary>The connection failed before message submission.</summary>
    Connection,
    /// <summary>Authentication was rejected before submission.</summary>
    Authentication,
    /// <summary>The server refused the configured sender.</summary>
    Sender,
    /// <summary>The server refused this recipient address.</summary>
    Recipient,
    /// <summary>The server explicitly rejected this message.</summary>
    Message
}
