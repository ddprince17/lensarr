using System.Text.Json;

namespace DavidHome.Lensarr.Storage.Sqlite;

internal sealed record ListingPosition(DateTimeOffset AsOf, string Filter, JsonElement[] Values);
