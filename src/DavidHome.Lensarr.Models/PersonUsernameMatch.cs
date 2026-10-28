using System.ComponentModel.DataAnnotations;

namespace DavidHome.Lensarr.Models;

/// <summary>The account or profile names that explain a suggested identity match.</summary>
/// <param name="First">The name found on the first profile or one of its accounts.</param>
/// <param name="Second">The name found on the second profile or one of its accounts.</param>
/// <param name="Exact">Whether the names are equal after ignoring case and separators.</param>
public sealed record PersonUsernameMatch([Required, MaxLength(200)] string First, [Required, MaxLength(200)] string Second, bool Exact);
