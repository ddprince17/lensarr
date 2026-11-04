using System.Text.Json.Serialization;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Api;

/// <summary>The named policy and exact title selection used to create a cleanup draft.</summary>
/// <param name="Name">The display name shown to the administrator or recipient.</param>
/// <param name="Policy">The administrator criteria captured when this cleanup draft was created.</param>
/// <param name="ScopeFingerprints">Observed finite inventories; changed membership returns to selection review.</param>
/// <param name="ItemKeys">The exact logical-title identifiers selected for this draft.</param>
public record BatchInput(
    [property: JsonRequired] string Name,
    [property: JsonRequired] CleanupPolicy Policy,
    [property: JsonRequired] string[] ItemKeys,
    Dictionary<string, string>? ScopeFingerprints = null);
