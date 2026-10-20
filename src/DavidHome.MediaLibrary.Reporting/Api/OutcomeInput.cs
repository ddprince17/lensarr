using System.Text.Json.Serialization;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Api;

/// <summary>Administrator confirmation of an independently verified uncertain deletion outcome.</summary>
/// <param name="Confirmation">The exact typed acknowledgement required by the reviewed administrator action.</param>
/// <param name="FilesDeleted">Whether independently inspected files were removed, resolving an uncertain outcome.</param>
public record OutcomeInput([property: JsonRequired] string Confirmation, bool FilesDeleted);
