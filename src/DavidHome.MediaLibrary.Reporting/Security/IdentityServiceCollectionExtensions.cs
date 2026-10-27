using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace DavidHome.MediaLibrary.Reporting.Security;

/// <summary>Registers Microsoft's Identity managers, EF Core stores and application cookie.</summary>
public static class IdentityServiceCollectionExtensions
{
    /// <summary>Configures local identity storage without sharing media-import synchronization.</summary>
    /// <param name="services">The application dependency registrations.</param>
    /// <param name="path">The persistent SQLite identity database path.</param>
    /// <param name="secureCookies">Whether the deployment requires HTTPS-only cookies.</param>
    /// <returns>The service registrations for further application configuration.</returns>
    public static IServiceCollection AddApplicationIdentity(this IServiceCollection services, string path, bool secureCookies)
    {
        var connectionString = new SqliteConnectionStringBuilder { DataSource = path, DefaultTimeout = 30 }.ToString();
        services.AddDbContext<ApplicationIdentityDbContext>(options => options.UseSqlite(connectionString));
        services.AddIdentity<ApplicationUser, IdentityRole>(options =>
        {
            options.Password.RequiredLength = 12;
            options.Password.RequireDigit = false;
            options.Password.RequireLowercase = false;
            options.Password.RequireUppercase = false;
            options.Password.RequireNonAlphanumeric = false;
            options.Lockout.AllowedForNewUsers = true;
            options.Lockout.MaxFailedAccessAttempts = 5;
            options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        }).AddEntityFrameworkStores<ApplicationIdentityDbContext>().AddDefaultTokenProviders();
        services.Configure<PasswordHasherOptions>(options => options.IterationCount = 310000);
        services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.Zero);
        services.ConfigureApplicationCookie(options =>
        {
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = secureCookies ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
            options.ExpireTimeSpan = TimeSpan.FromHours(12);
            options.SlidingExpiration = false;
        });
        services.AddScoped<AccountManagementService>();
        services.AddScoped<CurrentPersonService>();
        services.AddScoped<IdentityAccountListing>();
        return services;
    }

    /// <summary>Creates the fresh Identity schema and the application's framework-managed roles.</summary>
    /// <param name="services">The root application service provider.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A task completing after local authentication can accept requests.</returns>
    public static async Task InitializeApplicationIdentityAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ApplicationIdentityDbContext>().Database.EnsureCreatedAsync(ct);
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var name in new[] { ApplicationRoles.Administrator, ApplicationRoles.Viewer })
        {
            if (!await roles.RoleExistsAsync(name))
            {
                (await roles.CreateAsync(new IdentityRole(name))).RequireSuccess();
            }
        }
    }
}
