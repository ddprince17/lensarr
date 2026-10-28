using System.Text.Json.Serialization;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Api;

/// <summary>Explicit typed acknowledgement for a reviewed administrator action.</summary>
/// <param name="Confirmation">The exact typed acknowledgement required by the reviewed administrator action.</param>
public record ConfirmationInput([property: JsonRequired] string Confirmation);
