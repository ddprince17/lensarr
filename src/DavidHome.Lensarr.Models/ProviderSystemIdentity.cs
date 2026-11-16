namespace DavidHome.Lensarr.Models;

/// <summary>Recognizes documented provider placeholders without inferring identity from a display name.</summary>
public static class ProviderSystemIdentity
{
    /// <summary>Recognizes Tautulli's reserved fallback for an unidentified local viewer.</summary>
    /// <param name="kind">The actual configured provider.</param>
    /// <param name="externalId">The connection-scoped provider account identifier.</param>
    /// <returns>Whether the account cannot establish a person's identity.</returns>
    public static bool IsKnown(ProviderKind kind, string externalId) => kind == ProviderKind.Tautulli && externalId == "0";
}
