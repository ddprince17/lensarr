using System.Text.Json;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Integrations.Jellyfin;

/// <summary>Interprets whole-library grants only when the existing user policy is complete and unrestricted.</summary>
public static class JellyfinLibraryAccess
{
    /// <summary>Reads permission evidence without additional provider requests or item enumeration.</summary>
    /// <param name="connection">The source media server.</param>
    /// <param name="user">The existing Users response row.</param>
    /// <param name="probe">The same-snapshot verified library inventory.</param>
    /// <returns>Conservative structured account permission evidence.</returns>
    public static AccountLibraryAccess Read(Connection connection, JsonElement user, ProbeResult probe)
    {
        var id = user.GuidText("Id");
        var result = new AccountLibraryAccess
        {
            Id = PlatformConnector.Id(connection.Id, id),
            ConnectionId = connection.Id,
            ExternalId = id,
            ServerIdentity = probe.ServerIdentity
        };
        var policy = user.Get("Policy");
        bool? Flag(string name) => policy.Get(name).ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null
        };
        if (Flag("IsDisabled") == true || Flag("EnableMediaPlayback") == false)
        {
            return result with { Status = LibraryAccessStatus.Denied, Reason = LibraryAccessReason.AccountDisabled };
        }
        var arrays = new[] { "BlockedTags", "AllowedTags", "BlockUnratedItems", "AccessSchedules", "BlockedMediaFolders" };
        if (policy.Get("MaxParentalRating").ValueKind == JsonValueKind.Number ||
            policy.Get("MaxParentalSubRating").ValueKind == JsonValueKind.Number ||
            arrays.Any(name => policy.Get(name).ValueKind == JsonValueKind.Array && policy.Get(name).GetArrayLength() > 0) ||
            Flag("EnableAllDevices") == false || Flag("EnableRemoteAccess") == false)
        {
            return result with { Reason = LibraryAccessReason.ContentRestricted };
        }
        if (string.IsNullOrWhiteSpace(id) ||
            policy.Get("MaxParentalRating").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.Number) ||
            policy.Get("MaxParentalSubRating").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.Number) ||
            Flag("IsDisabled") != false || Flag("EnableMediaPlayback") != true || Flag("EnableAllFolders") is null ||
            Flag("EnableAllDevices") != true || Flag("EnableRemoteAccess") != true ||
            arrays.Any(name => policy.Get(name).ValueKind != JsonValueKind.Array))
        {
            return result;
        }
        string[] folders;
        if (Flag("EnableAllFolders") == true)
        {
            folders = probe.Libraries.Select(library => library.Id).ToArray();
        }
        else
        {
            if (policy.Get("EnabledFolders").ValueKind != JsonValueKind.Array ||
                policy.Get("EnabledFolders").EnumerateArray().Any(value => value.ValueKind != JsonValueKind.String))
            {
                return result;
            }
            var enabled = policy.Get("EnabledFolders").EnumerateArray().Select(value => value.GetString())
                .Select(value => Guid.TryParse(value, out var folder) ? folder.ToString("N") : value).ToHashSet(StringComparer.Ordinal);
            folders = probe.Libraries.Where(library => enabled.Contains(library.Id)).Select(library => library.Id).ToArray();
        }
        return result with
        {
            Status = folders.Length > 0 ? LibraryAccessStatus.Verified : LibraryAccessStatus.Denied,
            Reason = folders.Length > 0 ? LibraryAccessReason.None : LibraryAccessReason.NoLibraries,
            LibraryIds = folders
        };
    }
}
