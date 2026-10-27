using System.Diagnostics;
using System.Security.Claims;
using DavidHome.MediaLibrary.Reporting.Api;
using DavidHome.MediaLibrary.Reporting.Controllers;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using DavidHome.MediaLibrary.Reporting.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class AccountLoginTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task LoginCompletesWhileAProviderImportIsStillWaiting()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var hasher = new PasswordHasher<LocalAccount>(Options.Create(new PasswordHasherOptions { IterationCount = 310000 }));
        var accounts = new AccountService(fixture.Store, hasher, fixture.AccountGate);
        const string password = "a-strong-test-password";
        var owner = await accounts.SetupAsync("owner", password, default);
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
        Task<LocalAccount>? login = null;
        Task<IActionResult>? edit = null;
        try
        {
            await providerStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            edit = Editor(fixture, hasher).SaveAccountAsync(owner.Id, new("owner", null, "admin", null, false), default);
            Assert.IsFalse(edit.IsCompleted);
            var elapsed = Stopwatch.StartNew();
            login = accounts.LoginAsync("owner", password, default);
            var signedIn = await login.WaitAsync(TimeSpan.FromSeconds(2));

            TestContext.WriteLine($"Login completed in {elapsed.Elapsed.TotalMilliseconds:F0} ms while the provider import was still waiting.");
            Assert.AreEqual(owner.Id, signedIn.Id);
            Assert.IsTrue(fixture.SyncStatus.Running);
            Assert.IsFalse(import.IsCompleted);
        }
        finally
        {
            releaseProvider.TrySetResult();
            await import;
            if (login is not null)
            {
                await login;
            }
            if (edit is not null)
            {
                await edit;
            }
        }
    }

    [TestMethod]
    public async Task ConcurrentFailuresPersistTheLockoutWithoutLosingAttempts()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var accounts = new AccountService(fixture.Store, new PasswordHasher<LocalAccount>(), fixture.AccountGate);
        var owner = await accounts.SetupAsync("owner", "a-strong-test-password", default);

        var failures = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
            Assert.ThrowsExceptionAsync<ReportingException>(() => accounts.LoginAsync("owner", "incorrect-password", default)))));

        Assert.IsTrue(failures.All(failure => failure.StatusCode == 401));
        var locked = (await fixture.Store.ReadAsync<LocalAccount>(owner.Id))!;
        Assert.AreEqual(5, locked.FailedAttempts);
        Assert.IsTrue(locked.LockedUntil > DateTimeOffset.UtcNow);
        var rejected = await Assert.ThrowsExceptionAsync<ReportingException>(() => accounts.LoginAsync("owner", "a-strong-test-password", default));
        Assert.AreEqual(401, rejected.StatusCode);
    }

    [TestMethod]
    public async Task SuccessfulLoginResetsExpiredLockoutAndUpgradesThePasswordHash()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        const string password = "a-strong-test-password";
        var owner = new LocalAccount { Username = "owner", Role = "admin", FailedAttempts = 4, LockedUntil = DateTimeOffset.UtcNow.AddMinutes(-1) };
        owner.PasswordHash = new PasswordHasher<LocalAccount>().HashPassword(owner, password);
        await fixture.Store.WriteAsync(owner);
        var hasher = new PasswordHasher<LocalAccount>(Options.Create(new PasswordHasherOptions { IterationCount = 310000 }));
        var accounts = new AccountService(fixture.Store, hasher, fixture.AccountGate);

        var signedIn = await accounts.LoginAsync("OWNER", password, default);

        var saved = (await fixture.Store.ReadAsync<LocalAccount>(owner.Id))!;
        Assert.AreEqual(owner.Id, signedIn.Id);
        Assert.AreEqual(0, saved.FailedAttempts);
        Assert.IsNull(saved.LockedUntil);
        Assert.AreNotEqual(owner.PasswordHash, saved.PasswordHash);
        Assert.AreEqual(PasswordVerificationResult.Success, hasher.VerifyHashedPassword(saved, saved.PasswordHash, password));
        Assert.AreEqual(owner.SecurityStamp, saved.SecurityStamp);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task LoginWaitingForAnAccountChangeUsesTheCurrentAccessState(bool disabled)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var hasher = new PasswordHasher<LocalAccount>();
        var accounts = new AccountService(fixture.Store, hasher, fixture.AccountGate);
        var owner = await accounts.SetupAsync("owner", "a-strong-test-password", default);
        var changedHash = hasher.HashPassword(owner, "a-different-test-password");
        var lease = await fixture.AccountGate.EnterAsync();
        var login = accounts.LoginAsync("owner", "a-strong-test-password", default);
        var rejection = Assert.ThrowsExceptionAsync<ReportingException>(() => login);
        try
        {
            Assert.IsFalse(login.IsCompleted);
            await fixture.Store.WriteAsync(owner with { Disabled = disabled, PasswordHash = changedHash, SecurityStamp = "changed-stamp" });
        }
        finally
        {
            lease.Dispose();
            await rejection;
        }

        Assert.AreEqual(401, (await rejection).StatusCode);
        var saved = (await fixture.Store.ReadAsync<LocalAccount>(owner.Id))!;
        Assert.AreEqual(disabled, saved.Disabled);
        Assert.AreEqual(changedHash, saved.PasswordHash);
        Assert.AreEqual("changed-stamp", saved.SecurityStamp);
    }

    [TestMethod]
    public async Task AccountEditorReadsTheStateAfterTheCurrentAuthenticationMutationFinishes()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var hasher = new PasswordHasher<LocalAccount>();
        var accounts = new AccountService(fixture.Store, hasher, fixture.AccountGate);
        var owner = await accounts.SetupAsync("owner", "a-strong-test-password", default);
        var lease = await fixture.AccountGate.EnterAsync();
        var edit = Editor(fixture, hasher).SaveAccountAsync(owner.Id, new("renamed-owner", null, "admin", null, false), default);
        try
        {
            Assert.IsFalse(edit.IsCompleted);
            await fixture.Store.WriteAsync(owner with { FailedAttempts = 2 });
        }
        finally
        {
            lease.Dispose();
            await edit;
        }

        var saved = (await fixture.Store.ReadAsync<LocalAccount>(owner.Id))!;
        Assert.AreEqual("renamed-owner", saved.Username);
        Assert.AreEqual(2, saved.FailedAttempts);
        Assert.AreEqual(owner.PasswordHash, saved.PasswordHash);
    }

    private static AccountsController Editor(TestFixture fixture, PasswordHasher<LocalAccount> hasher) =>
        new(fixture.Gate, fixture.Store, fixture.Cleanup, hasher, fixture.Listings, fixture.AccountGate)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "owner"), new Claim(ClaimTypes.Role, "admin")], "test"))
                }
            }
        };
}
