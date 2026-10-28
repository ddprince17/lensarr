using System.Text.Json.Serialization;

namespace DavidHome.Lensarr.Api;

/// <summary>A pasted AI reply associated with its original prompt and numbered context.</summary>
/// <param name="Prompt">The preservation request used to prepare the copied prompt.</param>
/// <param name="RequestId">The exported request and library fingerprint.</param>
/// <param name="Part">The one-based prompt part being imported.</param>
/// <param name="Response">The complete untrusted AI reply.</param>
public sealed record AiImportInput([property: JsonRequired] string Prompt, [property: JsonRequired] string RequestId,
    [property: JsonRequired] int Part, [property: JsonRequired] string Response);
