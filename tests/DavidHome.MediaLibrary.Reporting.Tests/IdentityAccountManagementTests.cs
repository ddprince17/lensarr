using DavidHome.MediaLibrary.Reporting.Models;
using DavidHome.MediaLibrary.Reporting.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class IdentityAccountManagementTests
{
    [TestMethod]
    public async Task LastAdministratorCannotBeDisabledOrDemotedAndAnotherAdminAllowsTheChange()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Authentication.InitializeAsync();
        var owner = await fixture.Authentication.Management.SetupAsync("owner", "a-strong-test-password", default);
        var disable = await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Authentication.Management.SaveAsync(owner.Id,
            new("owner", null, "admin", null, true), default));
        var demote = await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Authentication.Management.SaveAsync(owner.Id,
            new("owner", null, "viewer", null, false), default));
        StringAssert.Contains(disable.Message, "enabled administrator");
        StringAssert.Contains(demote.Message, "enabled administrator");
        await fixture.Authentication.CreateUserAsync("second-admin", role: ApplicationRoles.Administrator);
        var originalStamp = owner.SecurityStamp;

        await fixture.Authentication.Management.SaveAsync(owner.Id, new("owner", null, "viewer", null, false), default);

        Assert.IsFalse(await fixture.Authentication.Users.IsInRoleAsync(owner, ApplicationRoles.Administrator));
        Assert.IsTrue(await fixture.Authentication.Users.IsInRoleAsync(owner, ApplicationRoles.Viewer));
        Assert.AreNotEqual(originalStamp, owner.SecurityStamp);
    }

    [TestMethod]
    public async Task IdentityRejectsDuplicateUsernamesAndWeakPasswordChangesWithoutPartiallyUpdatingProfiles()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Authentication.InitializeAsync();
        var owner = await fixture.Authentication.Management.SetupAsync("owner", "a-strong-test-password", default);
        await fixture.Authentication.CreateUserAsync("viewer");
        await using (var scope = fixture.Authentication.Services.CreateAsyncScope())
        {
            var management = scope.ServiceProvider.GetRequiredService<AccountManagementService>();
            await Assert.ThrowsExceptionAsync<ReportingException>(() => management.SaveAsync(owner.Id,
                new("VIEWER", null, "admin", null, false), default));
        }
        await using (var scope = fixture.Authentication.Services.CreateAsyncScope())
        {
            var management = scope.ServiceProvider.GetRequiredService<AccountManagementService>();
            await Assert.ThrowsExceptionAsync<ReportingException>(() => management.SaveAsync(owner.Id,
                new("changed-owner", "short", "admin", null, false), default));
        }
        var saved = await fixture.Authentication.Database.Users.AsNoTracking().SingleAsync(user => user.Id == owner.Id);
        Assert.AreEqual("owner", saved.UserName);
        Assert.IsTrue(await fixture.Authentication.Users.CheckPasswordAsync(saved, "a-strong-test-password"));
        Assert.AreEqual(owner.SecurityStamp, saved.SecurityStamp);
    }

    [TestMethod]
    public async Task AccountDirectoryUsesBoundedPagesAndRejectsReusedOrMalformedCursors()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Authentication.InitializeAsync();
        await fixture.Authentication.Management.SetupAsync("owner", "a-strong-test-password", default);
        for (var index = 0; index < 5; index++)
        {
            await fixture.Authentication.CreateUserAsync("viewer-" + index);
        }
        var first = await fixture.Authentication.Listings.ReadAsync(new() { PageSize = 2 }, default);
        var second = await fixture.Authentication.Listings.ReadAsync(new() { PageSize = 2, Cursor = first.NextCursor }, default);
        var third = await fixture.Authentication.Listings.ReadAsync(new() { PageSize = 2, Cursor = second.NextCursor }, default);
        Assert.IsTrue(first.HasMore);
        Assert.IsTrue(second.HasMore);
        Assert.IsFalse(third.HasMore);
        Assert.IsNull(third.NextCursor);
        Assert.AreEqual(6, first.Items.Concat(second.Items).Concat(third.Items).Select(account => account.Id).Distinct().Count());
        Assert.AreEqual(1, (await fixture.Authentication.Listings.ReadAsync(new() { Search = "ADMIN" }, default)).Items.Length);
        Assert.AreEqual(5, (await fixture.Authentication.Listings.ReadAsync(new() { Search = "viewer" }, default)).Items.Length);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Authentication.Listings.ReadAsync(new() { Cursor = "invalid" }, default));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Authentication.Listings.ReadAsync(new() { PageSize = 101 }, default));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Authentication.Listings.ReadAsync(new()
        {
            PageSize = 2,
            Cursor = first.NextCursor,
            Search = "another-filter"
        }, default));
    }
}
