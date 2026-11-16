using System.Xml.Linq;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Integrations.Plex;

/// <summary>Reads explicit server-scoped share evidence without treating account membership as access.</summary>
public static class PlexLibraryAccess
{
    /// <summary>Parses complete share fields, preserving unsupported restrictions as unknown.</summary>
    /// <param name="share">A SharedServer element from the existing bulk response.</param>
    /// <param name="user">The exact corresponding cloud directory user.</param>
    /// <param name="serverIdentity">The ownership-verified PMS identity.</param>
    /// <returns>Raw section keys, never cloud section identifiers or name matches.</returns>
    public static AccountLibraryAccess Read(XElement share, XElement? user, string serverIdentity)
    {
        var result = new AccountLibraryAccess { ServerIdentity = serverIdentity };
        var identity = share.Attribute("machineIdentifier")?.Value;
        if (identity is not null && identity != serverIdentity)
        {
            return result;
        }
        if (share.Attribute("pending")?.Value is "1" or "true")
        {
            return result with { Status = LibraryAccessStatus.Denied, Reason = LibraryAccessReason.NoLibraries };
        }
        var filterNames = new[] { "filterAll", "filterMovies", "filterTelevision", "filterMusic", "filterPhotos" };
        if (filterNames.Any(name => !string.IsNullOrEmpty(user?.Attribute(name)?.Value) ||
            !string.IsNullOrEmpty(share.Attribute(name)?.Value)))
        {
            return result with { Reason = LibraryAccessReason.ContentRestricted };
        }
        if (user is null || filterNames.Any(name => user.Attribute(name) is null) ||
            share.Attribute("pending")?.Value is not ("0" or "false"))
        {
            return result;
        }
        if (share.Attribute("allLibraries")?.Value is "1" or "true")
        {
            return result with { Status = LibraryAccessStatus.Verified, Reason = LibraryAccessReason.None, LibraryIds = ["*"] };
        }
        if (share.Attribute("allLibraries")?.Value is not ("0" or "false"))
        {
            return result;
        }
        var sections = share.Elements().Where(element => element.Name.LocalName == "Section").ToArray();
        if (sections.Length == 0 || sections.Any(section => section.Attribute("shared")?.Value is not ("1" or "0" or "true" or "false") ||
            string.IsNullOrWhiteSpace(section.Attribute("key")?.Value)))
        {
            return result;
        }
        var keys = sections.Where(section => section.Attribute("shared")?.Value is "1" or "true")
            .Select(section => section.Attribute("key")!.Value).Distinct(StringComparer.Ordinal).ToArray();
        return result with
        {
            Status = keys.Length > 0 ? LibraryAccessStatus.Verified : LibraryAccessStatus.Denied,
            Reason = keys.Length > 0 ? LibraryAccessReason.None : LibraryAccessReason.NoLibraries,
            LibraryIds = keys
        };
    }
}
