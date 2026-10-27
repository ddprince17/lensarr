using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace DavidHome.MediaLibrary.Reporting.Security;

/// <summary>The standard EF Core Identity store, independent of media-import transactions.</summary>
/// <param name="options">The SQLite identity database configuration.</param>
public sealed class ApplicationIdentityDbContext(DbContextOptions<ApplicationIdentityDbContext> options)
    : IdentityDbContext<ApplicationUser>(options);
