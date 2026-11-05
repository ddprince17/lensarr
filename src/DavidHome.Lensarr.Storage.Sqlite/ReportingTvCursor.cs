using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Storage.Sqlite;

internal static class ReportingTvCursor
{
    internal static ListingCursor Create(ListingRequest request, string scope, ListingOrder[] order, string revision)
    {
        if (request.Cursor is { } token)
        {
            var separator = token.IndexOf('.');
            if (separator != revision.Length || token.Length > 4200)
            {
                throw new ReportingException("This page link is invalid. Reload this list.");
            }
            if (token[..separator] != revision)
            {
                throw new ReportingException("The library changed. Reload this list.", 409);
            }
            request = request with { Cursor = token[(separator + 1)..] };
        }
        return new ListingCursor(request, "tv-browse:" + revision + ":" + scope, order);
    }

    internal static string? Encode(string? cursor, string revision) => cursor is null ? null : revision + "." + cursor;
}
