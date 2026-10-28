using System.Text.Json.Serialization;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Api;

/// <summary>An administrator&apos;s accept or decline decision on a preservation request.</summary>
/// <param name="Decision">The administrator&apos;s accept or decline decision.</param>
public record KeepDecisionInput([property: JsonRequired] string Decision);
