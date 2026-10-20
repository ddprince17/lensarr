namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>One proposed title and the reason presented for administrator review.</summary>
/// <param name="ItemKey">A canonical key validated against the supplied catalog.</param>
/// <param name="Reason">A brief explanation of why the title was proposed.</param>
public sealed record TitleSelection(string ItemKey, string Reason);
