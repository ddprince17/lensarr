using System.Data;
using DavidHome.Lensarr.Api;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace DavidHome.Lensarr.Security;

/// <summary>Application setup and administrator workflows backed entirely by Identity managers.</summary>
/// <param name="database">The scoped standard Identity database context.</param>
/// <param name="users">Framework validation, credentials, lockout, roles and security-stamp operations.</param>
/// <param name="roles">The framework role manager.</param>
/// <param name="store">Reviewed media-person links.</param>
public sealed class AccountManagementService(ApplicationIdentityDbContext database, UserManager<ApplicationUser> users,
    RoleManager<IdentityRole> roles, IReportingStore store)
{
    private readonly ApplicationIdentityDbContext _database = database ?? throw new ArgumentNullException(nameof(database));
    private readonly UserManager<ApplicationUser> _users = users ?? throw new ArgumentNullException(nameof(users));
    private readonly RoleManager<IdentityRole> _roles = roles ?? throw new ArgumentNullException(nameof(roles));
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <summary>Creates exactly one first administrator using Identity's validation and role store.</summary>
    /// <param name="username">The first administrator's local username.</param>
    /// <param name="password">The password passed to Identity without storing or logging plaintext.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>The created Identity user, ready for framework sign-in.</returns>
    public async Task<ApplicationUser> SetupAsync(string username, string password, CancellationToken ct)
    {
        await using var transaction = await _database.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (await _users.Users.AnyAsync(ct))
        {
            throw new ReportingException("Setup has already been completed.", 409);
        }
        var user = new ApplicationUser { UserName = username.Trim() };
        (await _users.CreateAsync(user, password)).RequireSuccess();
        (await _users.AddToRoleAsync(user, ApplicationRoles.Administrator)).RequireSuccess();
        await transaction.CommitAsync(ct);
        return user;
    }

    /// <summary>Manages an account through Identity while preserving at least one enabled administrator.</summary>
    /// <param name="id">The Identity user identifier selected by the administrator.</param>
    /// <param name="input">The requested local account, role and reviewed person link.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>The updated Identity user.</returns>
    public async Task<ApplicationUser> SaveAsync(string id, AccountInput input, CancellationToken ct)
    {
        if (input.Role is not (ApplicationRoles.Viewer or ApplicationRoles.Administrator))
        {
            throw new ReportingException("Select viewer or admin.");
        }
        if (input.PersonId is not null)
        {
            var current = input.PersonId;
            var visited = new HashSet<string>();
            Person? person = null;
            while (visited.Add(current))
            {
                person = await _store.ReadAsync<Person>(current, ct);
                if (person?.MergedIntoId is not { } next)
                {
                    break;
                }
                current = next;
            }
            if (person is null || person.IsSystemIdentity || person.MergedIntoId is not null)
            {
                throw new ReportingException("Select an existing person to link this account.");
            }
        }
        await using var transaction = await _database.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var user = await _users.FindByIdAsync(id);
        var isNew = user is null;
        user ??= new ApplicationUser { Id = id };
        var wasDisabled = user.LockoutEnd == DateTimeOffset.MaxValue;
        if (!isNew && await _users.IsInRoleAsync(user, ApplicationRoles.Administrator) &&
            (input.Role != ApplicationRoles.Administrator || input.Disabled))
        {
            var role = await _roles.FindByNameAsync(ApplicationRoles.Administrator);
            var anotherAdministrator = await _database.UserRoles.AnyAsync(link => link.RoleId == role!.Id && link.UserId != id &&
                _database.Users.Any(other => other.Id == link.UserId && other.LockoutEnd != DateTimeOffset.MaxValue), ct);
            if (!anotherAdministrator)
            {
                throw new ReportingException("Keep at least one enabled administrator.");
            }
        }
        user.UserName = input.Username.Trim();
        user.PersonId = input.PersonId;
        if (isNew)
        {
            if (string.IsNullOrEmpty(input.Password))
            {
                throw new ReportingException("A new account requires a password.");
            }
            (await _users.CreateAsync(user, input.Password)).RequireSuccess();
        }
        else
        {
            (await _users.UpdateAsync(user)).RequireSuccess();
            if (!string.IsNullOrEmpty(input.Password))
            {
                var token = await _users.GeneratePasswordResetTokenAsync(user);
                (await _users.ResetPasswordAsync(user, token, input.Password)).RequireSuccess();
            }
        }
        var previousRoles = await _users.GetRolesAsync(user);
        var removedRoles = previousRoles.Where(role => role != input.Role).ToArray();
        if (removedRoles.Length > 0)
        {
            (await _users.RemoveFromRolesAsync(user, removedRoles)).RequireSuccess();
        }
        if (!previousRoles.Contains(input.Role))
        {
            (await _users.AddToRoleAsync(user, input.Role)).RequireSuccess();
        }
        if (input.Disabled)
        {
            (await _users.SetLockoutEnabledAsync(user, true)).RequireSuccess();
            (await _users.SetLockoutEndDateAsync(user, DateTimeOffset.MaxValue)).RequireSuccess();
        }
        else if (wasDisabled || !string.IsNullOrEmpty(input.Password))
        {
            (await _users.SetLockoutEndDateAsync(user, null)).RequireSuccess();
            (await _users.ResetAccessFailedCountAsync(user)).RequireSuccess();
        }
        (await _users.UpdateSecurityStampAsync(user)).RequireSuccess();
        await transaction.CommitAsync(ct);
        return user;
    }
}
