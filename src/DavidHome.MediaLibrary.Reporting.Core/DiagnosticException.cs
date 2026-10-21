namespace DavidHome.MediaLibrary.Reporting.Core;

/// <summary>A bounded, redacted diagnostic snapshot that never retains the original exception object.</summary>
internal sealed class DiagnosticException(string details) : Exception(details)
{
    public override string ToString() => Message;
}
