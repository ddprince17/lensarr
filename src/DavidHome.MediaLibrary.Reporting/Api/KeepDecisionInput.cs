using System.Text.Json.Serialization;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Api;

/// <summary>An administrator&apos;s accept or decline decision on a preservation request.</summary>
/// <param name="Decision">The administrator&apos;s accept or decline decision.</param>
public record KeepDecisionInput([property: JsonRequired] string Decision);
