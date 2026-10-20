using System.Text.Json.Serialization;

namespace DavidHome.MediaLibrary.Reporting.Api;

/// <summary>Credentials chosen for the first local administrator.</summary>
/// <param name="Username">The requested local login name.</param>
/// <param name="Password">The administrator password, hashed before persistence.</param>
public record SetupInput(
    [property: JsonRequired] string Username,
    [property: JsonRequired] string Password);
