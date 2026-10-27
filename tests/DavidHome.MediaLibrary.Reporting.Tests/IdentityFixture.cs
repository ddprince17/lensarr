using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace DavidHome.MediaLibrary.Reporting.Tests;

internal sealed class IdentityFixture : IAsyncDisposable
{
    private readonly ServiceProvider services;
    private readonly AsyncServiceScope scope;
    private bool initialized;
    public IServiceProvider Services => services;
    public UserManager<ApplicationUser> Users => scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
    public AccountManagementService Management => scope.ServiceProvider.GetRequiredService<AccountManagementService>();
    public ApplicationIdentityDbContext Database => scope.ServiceProvider.GetRequiredService<ApplicationIdentityDbContext>();
    public IdentityAccountListing Listings => scope.ServiceProvider.GetRequiredService<IdentityAccountListing>();
    public HttpContext Context { get; }
    public SignInManager<ApplicationUser> SignIn { get; }

    public IdentityFixture(string path, IReportingStore store)
    {
        var registrations = new ServiceCollection();
        registrations.AddLogging();
        registrations.AddDataProtection().UseEphemeralDataProtectionProvider();
        registrations.AddSingleton(store);
        registrations.AddApplicationIdentity(path, secureCookies: false);
        services = registrations.BuildServiceProvider(validateScopes: true);
        scope = services.CreateAsyncScope();
        Context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        SignIn = scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();
        SignIn.Context = Context;
    }

    public async Task InitializeAsync()
    {
        if (!initialized)
        {
            await services.InitializeApplicationIdentityAsync();
            initialized = true;
        }
    }

    public async Task<ApplicationUser> CreateUserAsync(string id, string? username = null, string? personId = null,
        string role = ApplicationRoles.Viewer, string password = "a-strong-test-password")
    {
        await InitializeAsync();
        var user = new ApplicationUser { Id = id, UserName = username ?? id, PersonId = personId };
        (await Users.CreateAsync(user, password)).RequireSuccess();
        (await Users.AddToRoleAsync(user, role)).RequireSuccess();
        return user;
    }

    public async ValueTask DisposeAsync()
    {
        await scope.DisposeAsync();
        await services.DisposeAsync();
    }
}
