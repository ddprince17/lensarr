using System.Text.Json.Serialization;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Api;

/// <summary>The canonical destination for a reviewed person merge.</summary>
/// <param name="TargetPersonId">The reviewed canonical destination for a person merge.</param>
public record MergeInput([property: JsonRequired] string TargetPersonId);
