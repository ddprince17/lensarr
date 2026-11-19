using System.Security.Cryptography;
using System.Text;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Path normalization and physical-file matching using administrator storage assertions.</summary>
public static class AssetIdentity
{
    /// <summary>Resolves a physical file identity using the longest matching reviewed storage root.</summary>
    /// <param name="connection">The configured source connection with its upstream identity and credentials.</param>
    /// <param name="file">The provider-reported physical file path and optional size.</param>
    /// <param name="mapped">Receives whether the path was covered by an administrator storage assertion.</param>
    /// <returns>A normalized storage-relative key, or a source-scoped key when no root assertion matches.</returns>
    public static string Key(Connection connection, MediaFile file, out bool mapped)
    {
        mapped = false;
        var path = Normalize(file.Path);
        if (path is null)
        {
            return "unknown:" + Identity.For(connection.Id, file.Path);
        }
        foreach (var root in connection.StorageRoots.OrderByDescending(x => x.Prefix.Length))
        {
            var normalized = Normalize(root.Prefix);
            if (normalized is null || string.IsNullOrWhiteSpace(root.StorageId))
            {
                continue;
            }
            var prefix = normalized.TrimEnd('/');
            var comparison = root.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            if (path.StartsWith(prefix + "/", comparison))
            {
                mapped = true;
                var relative = path[(prefix.Length + 1)..];
                return "storage:" + root.StorageId + ":" + (root.CaseSensitive ? relative : relative.ToLowerInvariant());
            }
        }
        return "source:" + connection.Id + ":" + path;
    }

    /// <summary>Returns the source-qualified fallback used alongside reviewed storage identities.</summary>
    /// <param name="connectionId">The exact source connection; unrelated servers never share this namespace.</param>
    /// <param name="path">The provider-reported path.</param>
    /// <returns>The existing canonical source reference, without inferring cross-server equivalence.</returns>
    public static string SourceReference(string connectionId, string path) => "source:" + connectionId + ":" + (Normalize(path) ?? path);

    /// <summary>Normalizes absolute filesystem paths and rejects traversal or non-filesystem URLs.</summary>
    /// <param name="input">The path to normalize; traversal and non-filesystem URLs are rejected.</param>
    /// <returns>The normalized absolute path, or null when it cannot safely identify a file.</returns>
    public static string? Normalize(string input)
    {
        var path = input.Replace('\\', '/');
        if (string.IsNullOrWhiteSpace(path) || path.Contains("://", StringComparison.Ordinal) ||
            !(path.StartsWith('/') || (path.Length > 2 && path[1] == ':')))
        {
            return null;
        }
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(x => x != ".").ToArray();
        if (parts.Any(x => x == ".."))
        {
            return null;
        }
        return (path.StartsWith('/') ? "/" : "") + string.Join('/', parts);
    }
}
