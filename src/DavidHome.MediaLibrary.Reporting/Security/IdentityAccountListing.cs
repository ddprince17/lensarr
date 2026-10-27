using System.Security.Cryptography;
using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace DavidHome.MediaLibrary.Reporting.Security;

/// <summary>Bounded Identity account queries with protected cursors and no upfront total count.</summary>
/// <param name="database">The standard scoped EF Core Identity store.</param>
/// <param name="protection">Framework protection for page boundaries.</param>
public sealed class IdentityAccountListing(ApplicationIdentityDbContext database, IDataProtectionProvider protection)
{
    private readonly ApplicationIdentityDbContext _database = database ?? throw new ArgumentNullException(nameof(database));
    private readonly ITimeLimitedDataProtector _cursor = (protection ?? throw new ArgumentNullException(nameof(protection)))
        .CreateProtector("LibraryLens.IdentityAccountListing.v1").ToTimeLimitedDataProtector();

    /// <summary>Reads only one page of safe account fields from Identity's indexed user and role tables.</summary>
    /// <param name="request">The bounded page size, search and preceding page boundary.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A page of accounts without credential, token or security-stamp fields.</returns>
    public async Task<CursorPage<AccountSummary>> ReadAsync(ListingRequest request, CancellationToken ct)
    {
        if (request.PageSize is < 1 or > 100 || request.Search?.Length > 300 || request.Days is <= 0 or > 36500)
        {
            throw new ReportingException("Choose a valid listing window, search and page size.");
        }
        var search = request.Search?.Trim().ToUpperInvariant() ?? "";
        AccountPagePosition? after = null;
        if (request.Cursor is not null)
        {
            try
            {
                if (request.Cursor.Length > 4096)
                {
                    throw new FormatException();
                }
                after = JsonSerializer.Deserialize<AccountPagePosition>(_cursor.Unprotect(request.Cursor), ModelJson.Options);
                if (after is null || after.Search != search || after.PageSize != request.PageSize ||
                    string.IsNullOrEmpty(after.Name) || string.IsNullOrEmpty(after.Id))
                {
                    throw new FormatException();
                }
            }
            catch (Exception exception) when (exception is CryptographicException or JsonException or FormatException or ArgumentException)
            {
                throw new ReportingException("This page link is invalid or expired. Start again from the first page.", 400, exception);
            }
        }
        var query = _database.Users.AsNoTracking();
        if (search.Length > 0)
        {
            query = query.Where(user => user.NormalizedUserName!.Contains(search) ||
                _database.UserRoles.Any(link => link.UserId == user.Id &&
                    _database.Roles.Any(role => role.Id == link.RoleId && role.NormalizedName!.Contains(search))));
        }
        if (after is not null)
        {
            query = query.Where(user => user.NormalizedUserName!.CompareTo(after.Name) > 0 ||
                user.NormalizedUserName == after.Name && user.Id.CompareTo(after.Id) > 0);
        }
        var rows = await query.OrderBy(user => user.NormalizedUserName).ThenBy(user => user.Id).Take(request.PageSize + 1)
            .Select(user => new AccountSummary(user.Id, user.UserName!,
                _database.UserRoles.Where(link => link.UserId == user.Id)
                    .Join(_database.Roles, link => link.RoleId, role => role.Id, (link, role) => role.Name!)
                    .FirstOrDefault() ?? ApplicationRoles.Viewer,
                user.PersonId, user.LockoutEnd == DateTimeOffset.MaxValue, null)).ToArrayAsync(ct);
        var more = rows.Length > request.PageSize;
        var items = rows.Take(request.PageSize).ToArray();
        var last = items.LastOrDefault();
        var next = more && last is not null ? _cursor.Protect(JsonSerializer.Serialize(new AccountPagePosition(
            last.Username.ToUpperInvariant(), last.Id, search, request.PageSize), ModelJson.Options), TimeSpan.FromDays(7)) : null;
        return new(items, more, next, request.PageSize);
    }
}
