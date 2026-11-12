using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Storage.Sqlite;

internal sealed record TvScopeRow(string Key, string Root, string? Parent, string Kind, string DisplayTitle,
    CatalogTitle Item, int EpisodeCount, int SourceCount, bool Known)
{
    internal TvScopeContext Context => new()
    {
        Key = Key,
        RootKey = Root,
        Kind = Kind,
        Title = Item.Title,
        SeasonNumber = Item.SeasonNumber,
        EpisodeNumber = Item.EpisodeNumber
    };
}
