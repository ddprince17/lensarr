using System.Text.Json.Serialization;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Api;

/// <summary>Explicit typed acknowledgement for a reviewed administrator action.</summary>
/// <param name="Confirmation">The exact typed acknowledgement required by the reviewed administrator action.</param>
public record ConfirmationInput([property: JsonRequired] string Confirmation);
