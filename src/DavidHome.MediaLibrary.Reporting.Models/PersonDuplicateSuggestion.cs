namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>A shared email and two distinct profiles that an administrator may review.</summary>
/// <param name="Email">The normalized email shared by these profiles or their imported accounts.</param>
/// <param name="First">The first profile in the suggested pair.</param>
/// <param name="Second">The second profile in the suggested pair.</param>
public sealed record PersonDuplicateSuggestion(string Email, DuplicatePersonProfile First, DuplicatePersonProfile Second);
