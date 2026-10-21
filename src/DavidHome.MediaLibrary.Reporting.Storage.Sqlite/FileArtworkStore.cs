using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Storage.Sqlite;

/// <summary>Stores bounded image bytes and validation metadata beneath the application's data directory.</summary>
/// <param name="path">The private artwork-cache directory inside persistent application data.</param>
public sealed class FileArtworkStore(string path) : IArtworkFiles
{
    private readonly string _path = Path.GetFullPath(path ?? throw new ArgumentNullException(nameof(path)));

    /// <inheritdoc />
    public async Task<ArtworkCacheEntry?> ReadAsync(string key, CancellationToken ct)
    {
        if (!ValidKey(key) || !File.Exists(Location(key, "image")) || !File.Exists(Location(key, "json")))
        {
            return null;
        }

        try
        {
            await using var input = new FileStream(Location(key, "json"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return await JsonSerializer.DeserializeAsync<ArtworkCacheEntry>(input, ModelJson.Options, ct).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task SaveAsync(ArtworkCacheEntry entry, byte[]? bytes, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!ValidKey(entry.Image.Key))
        {
            throw new ArgumentException("Invalid artwork cache key.", nameof(entry));
        }

        Directory.CreateDirectory(_path);
        if (bytes is not null)
        {
            await ReplaceAsync(Location(entry.Image.Key, "image"), bytes, ct).ConfigureAwait(false);
        }

        await ReplaceAsync(Location(entry.Image.Key, "json"), JsonSerializer.SerializeToUtf8Bytes(entry, ModelJson.Options), ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<(ArtworkCacheEntry Entry, Stream Content)?> OpenAsync(string key, CancellationToken ct)
    {
        var entry = await ReadAsync(key, ct).ConfigureAwait(false);
        if (entry is null)
        {
            return null;
        }

        try
        {
            return (entry, new FileStream(Location(key, "image"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan));
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    private static bool ValidKey(string key) => key.Length == 64 && key.All(character => char.IsAsciiHexDigit(character));
    private string Location(string key, string extension) => Path.Combine(_path, key + "." + extension);
    private static async Task ReplaceAsync(string destination, byte[] bytes, CancellationToken ct)
    {
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, bytes, ct).ConfigureAwait(false);
            File.Move(temporary, destination, true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }
}
