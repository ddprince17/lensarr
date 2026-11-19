using System.Text.Json.Serialization;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Api;

/// <summary>Captured criteria and explicit canonical scope keys for read-only authoritative review.</summary>
/// <param name="Policy">The exact cleanup criteria to evaluate.</param>
/// <param name="ItemKeys">Every explicitly selected movie, series or finite child scope key.</param>
public sealed record CleanupSelectionInput([property: JsonRequired] CleanupPolicy Policy, [property: JsonRequired] string[] ItemKeys);
