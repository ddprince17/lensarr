using System.Text.Json.Serialization;
using System.ComponentModel.DataAnnotations;

namespace DavidHome.MediaLibrary.Reporting.Api;

/// <summary>Credentials chosen for the first local administrator.</summary>
/// <param name="Username">The requested local login name.</param>
/// <param name="Password">The administrator password, hashed before persistence.</param>
public record SetupInput(
    [property: JsonRequired][Required, MinLength(3), MaxLength(64)] string Username,
    [property: JsonRequired][Required, MaxLength(128)] string Password);
