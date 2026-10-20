using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Core;

internal static class ImportedPerson
{
    internal static Person Enrich(Person person, ExternalUser? previous, ExternalUser current)
    {
        var updated = person with { };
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

    internal static bool IsVisible(Person person, ExternalUser[] accounts, bool hasEvidence)
    {
        if (hasEvidence || person.NameOverridden || person.EmailOverridden || !string.IsNullOrWhiteSpace(person.Email) ||
            person.ReportEnabled || person.LibraryAccessConfirmed || accounts.Length == 0)
        {
            return true;
        }
        // Historical identity stubs remain stored, but empty unused Plex accounts do not become people cards.
        return accounts.Any(account => account.IdentityResolved && !string.IsNullOrWhiteSpace(account.Name) &&
                account.Name != "Account " + account.ExternalId && account.Name != "Plex account " + account.ExternalId) ||
            !string.IsNullOrWhiteSpace(person.Name) && !accounts.Any(account => person.Name == account.Name ||
                person.Name == "Account " + account.ExternalId || person.Name == "Plex account " + account.ExternalId);
    }

    internal static string DisplayName(Person person, ExternalUser[] accounts) => !string.IsNullOrWhiteSpace(person.Name) ? person.Name :
        accounts.FirstOrDefault(account => !string.IsNullOrWhiteSpace(account.Name))?.Name ??
        (accounts.FirstOrDefault() is { } account ? "Account " + account.ExternalId : "Unidentified account");
}
