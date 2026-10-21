using System.Text.Json;

namespace DavidHome.MediaLibrary.Reporting.Storage.Sqlite;

internal sealed record ListingPosition(DateTimeOffset AsOf, string Filter, JsonElement[] Values);
