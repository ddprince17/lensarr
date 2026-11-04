using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

internal sealed class ListingCursor
{
    internal DateTimeOffset AsOf { get; }
    private readonly string filter;
    private readonly JsonElement[]? values;
    private readonly ListingOrder[] order;

    internal ListingCursor(ListingRequest request, string scope, ListingOrder[] order, DateTimeOffset? asOf = null)
    {
        if (request.PageSize is < 1 or > 100 || request.Search?.Length > 300 || request.TitleKey?.Length > 300 || request.SourceItemId?.Length > 300 || request.Days is <= 0 or > 36500)
        {
            throw new ReportingException("Choose a valid listing window, search and page size.");
        }

        this.order = order;
        filter = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope + JsonSerializer.Serialize(request with
        {
            Cursor = null
        }, ModelJson.Options))));
        AsOf = asOf ?? DateTimeOffset.UtcNow;
        if (request.Cursor is null)
        {
            return;
        }

        try
        {
            if (request.Cursor.Length > 4096)
            {
                throw new FormatException();
            }

            var position = JsonSerializer.Deserialize<ListingPosition>(Convert.FromBase64String(request.Cursor), ModelJson.Options);
            if (position is null || position.Filter != filter || position.Values is null || position.Values.Length != order.Length ||
                position.AsOf > AsOf.AddMinutes(5) || position.AsOf < AsOf.AddDays(-7) ||
                position.Values.Any(value => value.ValueKind is not (JsonValueKind.Number or JsonValueKind.String)))
            {
                throw new FormatException();
            }

            AsOf = position.AsOf;
            values = position.Values;
        }
        catch (Exception exception) when (exception is FormatException or JsonException or ArgumentException)
        {
            throw new ReportingException("This page link is invalid or expired. Start again from the first page.", 400, exception);
        }
    }

    internal string OrderBy => string.Join(',', order.Select(column => column.Sql + (column.Descending ? " DESC" : " ASC")));

    internal string Predicate(SqliteCommand command)
    {
        if (values is null)
        {
            return "1=1";
        }

        var branches = new List<string>();
        for (var index = 0; index < order.Length; index++)
        {
            var parameter = "$seek" + index;
            command.Parameters.AddWithValue(parameter, values[index].ValueKind == JsonValueKind.String ? values[index].GetString()! : values[index].GetDouble());
            branches.Add("(" + string.Join(" AND ", Enumerable.Range(0, index).Select(prior => order[prior].Sql + "=$seek" + prior)
                .Append(order[index].Sql + (order[index].Descending ? "<" : ">") + parameter)) + ")");
        }
        return "(" + string.Join(" OR ", branches) + ")";
    }

    internal string Encode(object[] boundary) => Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new ListingPosition(AsOf, filter,
        [.. boundary.Select(value => JsonSerializer.SerializeToElement(value))]), ModelJson.Options));

    internal void AddPeriod(SqliteCommand command, ListingRequest request)
    {
        var since = request.Days is { } days ? AsOf.AddDays(-days) : DateTimeOffset.MinValue;
        command.Parameters.AddWithValue("$server", (object?)request.MediaServerId ?? DBNull.Value);
        command.Parameters.AddWithValue("$all", request.Days is null);
        command.Parameters.AddWithValue("$since", ReportingDb.Date(since));
        command.Parameters.AddWithValue("$day", since.UtcDateTime.Date.Ticks / TimeSpan.TicksPerDay);
        command.Parameters.AddWithValue("$limit", request.PageSize + 1);
    }

    internal object[] Boundary(SqliteDataReader reader) => [.. Enumerable.Range(0, order.Length).Select(index => reader["seek" + index])];
    internal string Columns => string.Join(',', order.Select((column, index) => column.Sql + " AS seek" + index));
}
