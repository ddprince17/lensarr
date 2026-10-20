using System.Text.Json.Serialization;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Api;

/// <summary>A signed-in recipient&apos;s request to preserve a planned title.</summary>
/// <param name="BatchId">The stable cleanup plan identifier.</param>
/// <param name="ItemKey">The stable logical-title identifier, resolved through retained aliases.</param>
/// <param name="Reason">The reviewed removal or preservation justification.</param>
public record KeepInput(
    [property: JsonRequired] string BatchId,
    [property: JsonRequired] string ItemKey,
    [property: JsonRequired] string Reason);
