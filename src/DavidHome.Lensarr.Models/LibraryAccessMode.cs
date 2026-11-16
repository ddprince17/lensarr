namespace DavidHome.Lensarr.Models;

/// <summary>The administrator's explicit source of notice-library permissions.</summary>
public enum LibraryAccessMode
{
    /// <summary>Use the union of verified current linked provider accounts.</summary>
    Automatic,
    /// <summary>Retain the administrator's explicit selection across provider imports.</summary>
    Manual
}
