namespace DavidHome.Lensarr.Models;

/// <summary>Two distinct profiles with a shared email or similar usernames for an administrator to review.</summary>
/// <param name="Email">The normalized email shared by these profiles or their imported accounts.</param>
/// <param name="First">The first profile in the suggested pair.</param>
/// <param name="Second">The second profile in the suggested pair.</param>
/// <param name="Username">The matching names when the suggestion is based on usernames.</param>
public sealed record PersonDuplicateSuggestion(string? Email, DuplicatePersonProfile First, DuplicatePersonProfile Second, PersonUsernameMatch? Username = null);
