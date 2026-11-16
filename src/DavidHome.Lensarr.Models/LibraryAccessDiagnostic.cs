namespace DavidHome.Lensarr.Models;

/// <summary>Sanitized policy stage and fixed field names explaining an account permission decision.</summary>
/// <param name="Stage">The fixed provider parsing or catalog-validation stage.</param>
/// <param name="Code">The structured missing, conflicting or unsupported evidence.</param>
/// <param name="Fields">Policy field names only; never provider values, identifiers, tokens or response bodies.</param>
public sealed record LibraryAccessDiagnostic(string Stage, LibraryAccessDiagnosticCode Code, string[] Fields);
