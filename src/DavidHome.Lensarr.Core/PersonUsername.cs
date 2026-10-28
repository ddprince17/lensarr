namespace DavidHome.Lensarr.Core;

/// <summary>Conservative username comparisons used only to suggest profiles for review.</summary>
public static class PersonUsername
{
    /// <summary>Ignores case, spaces and common username separators without treating email addresses as names.</summary>
    /// <param name="name">A profile or provider account name.</param>
    /// <returns>A bounded comparison value, or null when no usable name exists.</returns>
    public static string? Normalize(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200 || name.Contains('@'))
        {
            return null;
        }
        var normalized = new string([.. name.Where(character => !char.IsWhiteSpace(character) && character is not '.' and not '_' and not '-')]);
        return normalized.Any(char.IsLetterOrDigit) ? normalized.ToLowerInvariant() : null;
    }

    /// <summary>Compares normalized names, allowing one typo from five characters or two from ten.</summary>
    /// <param name="first">The first normalized name.</param>
    /// <param name="second">The second normalized name.</param>
    /// <returns>Whether the names justify a suggestion, never an automatic identity change.</returns>
    public static bool Matches(string? first, string? second)
    {
        if (first is null || second is null)
        {
            return false;
        }
        if (first == second)
        {
            return true;
        }
        var shortest = Math.Min(first.Length, second.Length);
        var tolerance = shortest >= 10 ? 2 : shortest >= 5 ? 1 : 0;
        if (tolerance == 0 || Math.Abs(first.Length - second.Length) > tolerance)
        {
            return false;
        }
        var previousPrevious = new int[second.Length + 1];
        var previous = Enumerable.Range(0, second.Length + 1).ToArray();
        var current = new int[second.Length + 1];
        for (var row = 1; row <= first.Length; row++)
        {
            current[0] = row;
            var minimum = row;
            for (var column = 1; column <= second.Length; column++)
            {
                var cost = first[row - 1] == second[column - 1] ? 0 : 1;
                current[column] = Math.Min(Math.Min(previous[column] + 1, current[column - 1] + 1), previous[column - 1] + cost);
                if (row > 1 && column > 1 && first[row - 1] == second[column - 2] && first[row - 2] == second[column - 1])
                {
                    current[column] = Math.Min(current[column], previousPrevious[column - 2] + 1);
                }
                minimum = Math.Min(minimum, current[column]);
            }
            if (minimum > tolerance)
            {
                return false;
            }
            (previousPrevious, previous, current) = (previous, current, previousPrevious);
        }
        return previous[second.Length] <= tolerance;
    }
}
