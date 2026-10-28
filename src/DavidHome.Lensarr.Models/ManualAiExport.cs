namespace DavidHome.Lensarr.Models;

/// <summary>Complete portable prompts bound to one preservation request and library context.</summary>
/// <param name="RequestId">A fingerprint of the prompt, response contract and relevant catalog identities.</param>
/// <param name="Prompts">Self-contained numbered prompts, with no omitted catalog slices.</param>
/// <param name="CatalogCount">The number of available titles covered by title-selection prompts.</param>
public sealed record ManualAiExport(string RequestId, string[] Prompts, int CatalogCount);
