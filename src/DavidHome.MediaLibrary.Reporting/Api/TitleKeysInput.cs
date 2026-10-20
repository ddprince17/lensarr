using System.Text.Json.Serialization;

namespace DavidHome.MediaLibrary.Reporting.Api;

/// <summary>Explicit title keys whose current or retained display metadata is requested.</summary>
/// <param name="ItemKeys">Canonical or retained alias keys from the title picker or a saved exception.</param>
public sealed record TitleKeysInput([property: JsonRequired] string[] ItemKeys);
