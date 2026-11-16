using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Presentation rules for imported profiles, independent of analytics storage.</summary>
public static class ImportedPerson
{
    internal static Person Enrich(Person person, ExternalUser? previous, ExternalUser current)
    {
        var updated = person with
        {
        };
        if (!person.NameOverridden && (string.IsNullOrWhiteSpace(person.Name) || person.Name == previous?.Name ||
            person.Name == "Account " + current.ExternalId || person.Name == "Plex account " + current.ExternalId))
        {
            updated.Name = current.Name;
        }
        if (!person.EmailOverridden && !string.IsNullOrWhiteSpace(current.Email) &&
            (string.IsNullOrWhiteSpace(person.Email) || person.Email == previous?.Email))
        {
            updated.Email = current.Email;
        }
        return updated;
    }

    /// <summary>Hides unused identity stubs while preserving reviewed profiles and playback evidence.</summary>
    public static bool IsVisible(Person person, ExternalUser[] accounts, bool hasEvidence)
    {
        if (person.IsSystemIdentity)
        {
            return false;
        }
        if (hasEvidence || person.NameOverridden || person.EmailOverridden || !string.IsNullOrWhiteSpace(person.Email) ||
            person.ReportEnabled || person.LibraryAccessConfirmed || accounts.Length == 0)
        {
            return true;
        }
        // Historical identity stubs remain stored, but empty unused Plex accounts do not become people cards.
        return accounts.Any(account => account.IdentityResolved && !IsPlaceholderName(account.Name, account.ExternalId)) ||
            !string.IsNullOrWhiteSpace(person.Name) && !accounts.Any(account => person.Name == account.Name ||
                IsPlaceholderName(person.Name, account.ExternalId));
    }

    /// <summary>Recognizes empty or generated account labels that cannot establish a person's username.</summary>
    /// <param name="name">The profile or imported account name being considered.</param>
    /// <param name="externalId">The provider identifier used to generate fallback account labels.</param>
    /// <returns>Whether the name is empty or one of the generated labels for this account.</returns>
    public static bool IsPlaceholderName(string? name, string externalId) => string.IsNullOrWhiteSpace(name) ||
        name == "Account " + externalId || name == "Plex account " + externalId;

    /// <summary>Chooses a usable profile name without exposing a blank identity.</summary>
    public static string DisplayName(Person person, ExternalUser[] accounts) => !string.IsNullOrWhiteSpace(person.Name) ? person.Name :
        accounts.FirstOrDefault(account => !string.IsNullOrWhiteSpace(account.Name))?.Name ??
        (accounts.FirstOrDefault() is { } account ? "Account " + account.ExternalId : "Unidentified account");
}
