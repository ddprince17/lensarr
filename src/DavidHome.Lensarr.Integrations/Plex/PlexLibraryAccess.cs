using System.Xml.Linq;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Integrations.Plex;

/// <summary>Reads explicit server-scoped share evidence without treating account membership as access.</summary>
public static class PlexLibraryAccess
{
    /// <summary>Parses complete share fields, preserving unsupported restrictions as unknown.</summary>
    /// <param name="share">A SharedServer element from the existing bulk response.</param>
    /// <param name="user">The exact corresponding cloud directory user.</param>
    /// <param name="additionalPolicies">Additional current views of the same user; restrictive facts at any level remain authoritative.</param>
    /// <param name="serverIdentity">The ownership-verified PMS identity.</param>
    /// <returns>Raw section keys, never cloud section identifiers or name matches.</returns>
    public static AccountLibraryAccess Read(XElement share, XElement? user, string serverIdentity, IEnumerable<XElement>? additionalPolicies = null)
    {
        var result = new AccountLibraryAccess { ServerIdentity = serverIdentity };
        AccountLibraryAccess Reject(LibraryAccessDiagnosticCode code, params string[] fields) => result with
        {
            Diagnostic = new("plexShare", code, fields)
        };
        var userPolicies = new[] { user }.OfType<XElement>().Concat(additionalPolicies ?? []).ToArray();
        var serverPolicies = userPolicies.SelectMany(policy => policy.Elements().Where(element => element.Name.LocalName == "Server" &&
            element.Attribute("machineIdentifier")?.Value == serverIdentity));
        var policies = new[] { share }.Concat(userPolicies).Concat(serverPolicies).ToArray();
        bool True(string? value) => value is "1" or "true";
        bool False(string? value) => value is "0" or "false";
        if (policies.Any(policy => policy.Attribute("machineIdentifier") is { } identity && identity.Value != serverIdentity))
        {
            return Reject(LibraryAccessDiagnosticCode.ServerMismatch, "machineIdentifier");
        }
        if (policies.Any(policy => True(policy.Attribute("pending")?.Value)))
        {
            return Reject(LibraryAccessDiagnosticCode.PendingInvitation, "pending") with { Status = LibraryAccessStatus.Denied, Reason = LibraryAccessReason.NoLibraries };
        }
        if (policies.Any(policy => policy.Attribute("pending") is { } pending && !False(pending.Value)))
        {
            return Reject(LibraryAccessDiagnosticCode.InvalidValue, "pending");
        }
        var filterNames = new[] { "filterAll", "filterMovies", "filterTelevision", "filterMusic", "filterPhotos" };
        if (policies.Any(policy => filterNames.Any(name => !string.IsNullOrEmpty(policy.Attribute(name)?.Value)) ||
            !string.IsNullOrEmpty(policy.Attribute("restrictionProfile")?.Value)))
        {
            return Reject(LibraryAccessDiagnosticCode.ContentRestriction, [.. filterNames.Append("restrictionProfile")
                .Where(name => policies.Any(policy => !string.IsNullOrEmpty(policy.Attribute(name)?.Value)))]) with
            { Reason = LibraryAccessReason.ContentRestricted };
        }
        // The normal sharing response can carry the complete policy on SharedServer and omit pending.
        // Absence alone never establishes access: explicit ACL facts and every restriction field are still required.
        if (user is null)
        {
            return Reject(LibraryAccessDiagnosticCode.MissingPolicy, "User");
        }
        var missing = filterNames.Where(name => policies.All(policy => policy.Attribute(name) is null)).ToArray();
        if (missing.Length > 0)
        {
            return Reject(LibraryAccessDiagnosticCode.MissingFields, missing);
        }
        if (userPolicies.Any(policy => True(policy.Attribute("restricted")?.Value) && filterNames.Any(name => policy.Attribute(name) is null)))
        {
            return Reject(LibraryAccessDiagnosticCode.UnsupportedManagedPolicy, "restricted");
        }
        if (userPolicies.Any(policy => policy.Attribute("restricted") is { } managed && !True(managed.Value) && !False(managed.Value)))
        {
            return Reject(LibraryAccessDiagnosticCode.InvalidValue, "restricted");
        }
        var all = share.Attribute("allLibraries")?.Value;
        if (!True(all) && !False(all))
        {
            return Reject(all is null ? LibraryAccessDiagnosticCode.MissingFields : LibraryAccessDiagnosticCode.InvalidValue, "allLibraries");
        }
        if (policies.Any(policy => policy.Attribute("allLibraries") is { } otherAll &&
            (!True(otherAll.Value) && !False(otherAll.Value) || True(otherAll.Value) != True(all))))
        {
            return Reject(LibraryAccessDiagnosticCode.ConflictingValue, "allLibraries");
        }
        var sections = share.Elements().Where(element => element.Name.LocalName == "Section").ToArray();
        if (sections.Any(section => !True(section.Attribute("shared")?.Value) && !False(section.Attribute("shared")?.Value) ||
            string.IsNullOrWhiteSpace(section.Attribute("key")?.Value)))
        {
            return Reject(LibraryAccessDiagnosticCode.InvalidSection, [.. new[] { "key", "shared" }.Where(name => sections.Any(section =>
                name == "key" ? string.IsNullOrWhiteSpace(section.Attribute(name)?.Value) : !True(section.Attribute(name)?.Value) && !False(section.Attribute(name)?.Value)))
                .Select(name => "Section." + name)]);
        }
        if (True(all))
        {
            if (sections.Any(section => False(section.Attribute("shared")?.Value)))
            {
                return Reject(LibraryAccessDiagnosticCode.ConflictingValue, "allLibraries", "Section.shared");
            }
            return result with { Status = LibraryAccessStatus.Verified, Reason = LibraryAccessReason.None, LibraryIds = ["*"] };
        }
        if (sections.Length == 0)
        {
            return Reject(LibraryAccessDiagnosticCode.MissingSections, "Section");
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
