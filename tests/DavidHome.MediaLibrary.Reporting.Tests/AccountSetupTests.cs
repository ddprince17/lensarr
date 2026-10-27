using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using DavidHome.MediaLibrary.Reporting.Security;
using Microsoft.AspNetCore.Identity;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class AccountSetupTests
{
    [TestMethod]
    public async Task ConcurrentSetupAttemptsCreateExactlyOneAdministrator()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var hasher = new PasswordHasher<LocalAccount>();
        var accounts = new AccountService(fixture.Store, hasher, fixture.AccountGate);
        const string password = "a-strong-test-password";
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var attempts = Enumerable.Range(0, 4).Select(index => Task.Run(async () =>
        {
            await start.Task;
            try
            {
                return await accounts.SetupAsync("admin" + index, password, CancellationToken.None);
            }
            catch (ReportingException ex) when (ex.StatusCode == 409)
            {
                return null;
            }
        })).ToArray();
        start.SetResult();
        var results = await Task.WhenAll(attempts);

        Assert.AreEqual(1, results.Count(account => account is not null));
        var saved = await fixture.Store.ReadAllAsync<LocalAccount>();
        Assert.AreEqual(1, saved.Length);
        Assert.AreEqual("admin", saved[0].Role);
        Assert.AreNotEqual(password, saved[0].PasswordHash);
        Assert.AreNotEqual(PasswordVerificationResult.Failed, hasher.VerifyHashedPassword(saved[0], saved[0].PasswordHash, password));
    }

    [TestMethod]
    public async Task InvalidCredentialsLeaveSetupAvailableAndExistingAccountsPreventAnotherSetup()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var accounts = new AccountService(fixture.Store, new PasswordHasher<LocalAccount>(), fixture.AccountGate);

        await Assert.ThrowsExceptionAsync<ReportingException>(() => accounts.SetupAsync("invalid name", "short", CancellationToken.None));
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<LocalAccount>()).Length);

        var owner = await accounts.SetupAsync("owner", "a-strong-test-password", CancellationToken.None);
        var rejected = await Assert.ThrowsExceptionAsync<ReportingException>(() => accounts.SetupAsync("another", "another-strong-password", CancellationToken.None));
        Assert.AreEqual(409, rejected.StatusCode);

        var saved = await fixture.Store.ReadAllAsync<LocalAccount>();
        Assert.AreEqual(1, saved.Length);
        Assert.AreEqual(owner.Id, saved[0].Id);
    }
}
