using System.Text.Json.Serialization;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Api;

/// <summary>A locally evaluated metadata rule to preview before saving.</summary>
/// <param name="Rule">The metadata rule evaluated locally, or null for a manual title exception.</param>
public record RuleInput([property: JsonRequired] MetadataRule Rule);
