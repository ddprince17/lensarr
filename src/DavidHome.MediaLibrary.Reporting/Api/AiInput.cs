using System.Text.Json.Serialization;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Api;

/// <summary>An exclusion prompt for the optional AI rule interpreter.</summary>
/// <param name="Prompt">The optional administrator exclusion prompt retained for rule review.</param>
public record AiInput([property: JsonRequired] string Prompt);
