using DavidHome.MediaLibrary.Reporting.Models;
using DavidHome.MediaLibrary.Reporting.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class AccountSetupTests
{
    [TestMethod]
    public async Task ConcurrentSetupAttemptsCreateExactlyOneIdentityAdministrator()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Authentication.InitializeAsync();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = Enumerable.Range(0, 4).Select(index => Task.Run(async () =>
        {
            await start.Task;
            await using var scope = fixture.Authentication.Services.CreateAsyncScope();
            try
            {
                var user = await scope.ServiceProvider.GetRequiredService<AccountManagementService>()
                    .SetupAsync("admin" + index, "a-strong-test-password", default);
                return (User: user, Error: (ReportingException?)null);
            }
            catch (ReportingException exception) when (exception.StatusCode == 409)
            {
                return (User: (ApplicationUser?)null, Error: exception);
            }
        })).ToArray();
        start.SetResult();
        var results = await Task.WhenAll(attempts);

        Assert.AreEqual(1, results.Count(result => result.User is not null));
        Assert.IsTrue(results.Where(result => result.Error is not null).All(result => result.Error!.StatusCode == 409));
        var saved = await fixture.Authentication.Users.Users.SingleAsync();
        Assert.IsTrue(await fixture.Authentication.Users.IsInRoleAsync(saved, ApplicationRoles.Administrator));
        Assert.IsTrue(await fixture.Authentication.Users.CheckPasswordAsync(saved, "a-strong-test-password"));
    }

    [TestMethod]
    public async Task IdentityValidationFailureLeavesSetupAvailableAndExistingUsersCloseIt()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Authentication.InitializeAsync();
        await using (var scope = fixture.Authentication.Services.CreateAsyncScope())
        {
            var management = scope.ServiceProvider.GetRequiredService<AccountManagementService>();
            await Assert.ThrowsExceptionAsync<ReportingException>(() => management.SetupAsync("invalid name", "short", default));
        }
        Assert.AreEqual(0, await fixture.Authentication.Users.Users.CountAsync());
        var owner = await fixture.Authentication.Management.SetupAsync("owner", "a-strong-test-password", default);
        await using (var scope = fixture.Authentication.Services.CreateAsyncScope())
        {
            var management = scope.ServiceProvider.GetRequiredService<AccountManagementService>();
            var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => management.SetupAsync("another", "another-strong-password", default));
            Assert.AreEqual(409, error.StatusCode);
        }
        Assert.AreEqual(owner.Id, (await fixture.Authentication.Users.Users.SingleAsync()).Id);
    }
}
