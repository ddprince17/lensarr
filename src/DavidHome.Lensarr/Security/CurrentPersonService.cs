using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.AspNetCore.Identity;

namespace DavidHome.Lensarr.Security;

/// <summary>Resolves the media-person link belonging to the current Identity user.</summary>
/// <param name="store">Media-person documents and reviewed merge aliases.</param>
/// <param name="users">The framework Identity user manager.</param>
public sealed class CurrentPersonService(IReportingStore store, UserManager<ApplicationUser> users)
{
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly UserManager<ApplicationUser> _users = users ?? throw new ArgumentNullException(nameof(users));

    /// <summary>Follows reviewed person aliases for the signed-in Identity account.</summary>
    /// <param name="context">The current request's framework-authenticated principal.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>The canonical person identifier, or null for an unlinked account.</returns>
    public async Task<string?> PersonIdAsync(HttpContext context, CancellationToken ct)
    {
        if (_users.GetUserId(context.User) is null)
        {
            return null;
        }
        var user = await _users.GetUserAsync(context.User);
        if (user?.PersonId is not { } current)
        {
            return null;
        }
        var visited = new HashSet<string>();
        while (visited.Add(current) && await _store.ReadAsync<Person>(current, ct) is { MergedIntoId: { } next })
        {
            current = next;
        }
        var person = await _store.ReadAsync<Person>(current, ct);
        return person is { IsSystemIdentity: false } ? current : null;
    }
}
