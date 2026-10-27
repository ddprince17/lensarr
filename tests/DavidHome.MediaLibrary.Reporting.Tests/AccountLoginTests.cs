using System.Diagnostics;
using DavidHome.MediaLibrary.Reporting.Security;
using Microsoft.AspNetCore.Identity;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class AccountLoginTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task IdentityLoginCompletesWhileAProviderImportIsStillWaiting()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Authentication.InitializeAsync();
        var owner = await fixture.Authentication.Management.SetupAsync("owner", "a-strong-test-password", default);
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        var providerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseProvider = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Plex.Read = async ct =>
        {
            providerStarted.TrySetResult();
            await releaseProvider.Task.WaitAsync(ct);
            return fixture.Plex.Snapshot;
        };
        var import = fixture.Sync.RefreshAsync();
        Task<SignInResult>? login = null;
        try
        {
            await providerStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var elapsed = Stopwatch.StartNew();
            login = fixture.Authentication.SignIn.PasswordSignInAsync("owner", "a-strong-test-password", false, true);
            Assert.IsTrue((await login.WaitAsync(TimeSpan.FromSeconds(2))).Succeeded);
            TestContext.WriteLine($"Identity login completed in {elapsed.Elapsed.TotalMilliseconds:F0} ms while the provider import was still waiting.");
            Assert.IsTrue(fixture.SyncStatus.Running);
            Assert.IsFalse(import.IsCompleted);
            Assert.AreEqual(owner.Id, fixture.Authentication.Users.GetUserId(fixture.Authentication.Context.User));
            Assert.IsTrue(fixture.Authentication.Context.User.IsInRole(ApplicationRoles.Administrator));
            StringAssert.Contains(fixture.Authentication.Context.Response.Headers.SetCookie.ToString(), ".AspNetCore.Identity.Application=");
        }
        finally
        {
            releaseProvider.TrySetResult();
            await import;
            if (login is not null)
            {
                await login;
            }
        }
    }

    [TestMethod]
    public async Task IdentityEnforcesFiveFailureLockoutAndRejectsCorrectCredentialsUntilItExpires()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var user = await fixture.Authentication.CreateUserAsync("viewer");
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var result = await fixture.Authentication.SignIn.PasswordSignInAsync("viewer", "incorrect-password", false, true);
            Assert.IsFalse(result.Succeeded);
        }
        Assert.IsTrue(await fixture.Authentication.Users.IsLockedOutAsync(user));
        var rejected = await fixture.Authentication.SignIn.PasswordSignInAsync("viewer", "a-strong-test-password", false, true);
        Assert.IsTrue(rejected.IsLockedOut);
        (await fixture.Authentication.Users.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddMinutes(-1))).RequireSuccess();
        Assert.IsTrue((await fixture.Authentication.SignIn.PasswordSignInAsync("viewer", "a-strong-test-password", false, true)).Succeeded);
        Assert.AreEqual(0, await fixture.Authentication.Users.GetAccessFailedCountAsync(user));
    }

    [TestMethod]
    public async Task IdentityPasswordResetRejectsTheOldPasswordAndChangesTheSecurityStamp()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Authentication.InitializeAsync();
        await fixture.Authentication.Management.SetupAsync("owner", "a-strong-test-password", default);
        var viewer = await fixture.Authentication.CreateUserAsync("viewer");
        var originalStamp = await fixture.Authentication.Users.GetSecurityStampAsync(viewer);
        await fixture.Authentication.Management.SaveAsync(viewer.Id, new("viewer", "another-strong-password", "viewer", null, false), default);

        Assert.IsFalse((await fixture.Authentication.SignIn.PasswordSignInAsync("viewer", "a-strong-test-password", false, true)).Succeeded);
        Assert.IsTrue((await fixture.Authentication.SignIn.PasswordSignInAsync("VIEWER", "another-strong-password", false, true)).Succeeded);
        Assert.AreNotEqual(originalStamp, await fixture.Authentication.Users.GetSecurityStampAsync(viewer));
    }

    [TestMethod]
    public async Task IdentityLockoutDisablesAccountsAndAdministrationCanEnableThemAgain()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Authentication.InitializeAsync();
        await fixture.Authentication.Management.SetupAsync("owner", "a-strong-test-password", default);
        var viewer = await fixture.Authentication.CreateUserAsync("viewer");
        await fixture.Authentication.Management.SaveAsync(viewer.Id, new("viewer", null, "viewer", null, true), default);
        Assert.IsTrue((await fixture.Authentication.SignIn.PasswordSignInAsync("viewer", "a-strong-test-password", false, true)).IsLockedOut);
        await fixture.Authentication.Management.SaveAsync(viewer.Id, new("viewer", null, "viewer", null, false), default);
        Assert.IsTrue((await fixture.Authentication.SignIn.PasswordSignInAsync("viewer", "a-strong-test-password", false, true)).Succeeded);
    }
}
