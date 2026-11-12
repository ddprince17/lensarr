using System.Text.Json.Serialization;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Api;

/// <summary>Captured criteria and explicit canonical scope keys for read-only authoritative review.</summary>
/// <param name="Policy">The exact cleanup criteria to evaluate.</param>
/// <param name="ItemKeys">Between one and 200 explicit movie, series or finite child scope keys.</param>
public sealed record CleanupSelectionInput([property: JsonRequired] CleanupPolicy Policy, [property: JsonRequired] string[] ItemKeys);
