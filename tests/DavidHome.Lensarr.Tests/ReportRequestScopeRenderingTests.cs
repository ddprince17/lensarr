using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class ReportRequestScopeRenderingTests
{
    [DataTestMethod]
    [DataRow(CleanupScopeKind.WholeTitle)]
    [DataRow(CleanupScopeKind.Season)]
    [DataRow(CleanupScopeKind.Episode)]
    public async Task TvAttributionRendersRelatedScopeWithoutClaimingExactRequestedEpisodes(CleanupScopeKind scope)
    {
        await using var fixture = new RazorRenderingFixture();
        var report = Build(scope, includeMovie: false);
        var item = report.Requested.Single();
        Assert.AreEqual(0, report.Other.Length);
        Assert.AreEqual(scope, item.ScopeKind);
        StringAssert.Contains(item.RequestContext!, "4K request");
        StringAssert.Contains(item.RequestContext!, "seasons 1, 2");
        if (scope != CleanupScopeKind.WholeTitle)
        {
            StringAssert.Contains(item.RequestContext!, "related series/season request; no episode-specific request is inferred");
        }

        var html = await fixture.Renderer.RenderAsync(report, "https://local.test", default);
        var csv = ReportService.RenderCsv(report);

        StringAssert.Contains(html, "<h2>Related to your requests</h2>");
        StringAssert.Contains(html, "These planned items relate to your recorded Seerr requests. Each item shows the retained request scope.");
        StringAssert.Contains(html, "4K request");
        StringAssert.Contains(html, "seasons 1, 2");
        foreach (var episode in item.EpisodeLabels)
        {
            StringAssert.Contains(html, episode);
        }
        StringAssert.Contains(csv, "\"Related to your requests\"");
        StringAssert.Contains(csv, item.RequestContext!);
        Assert.IsFalse(html.Contains("Items you requested", StringComparison.Ordinal));
        Assert.IsFalse(csv.Contains("Items you requested", StringComparison.Ordinal));
        Assert.IsFalse(html.Contains("Private movie", StringComparison.Ordinal));
        Assert.IsFalse(csv.Contains("Private movie", StringComparison.Ordinal));
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ExactMovieAttributionRemainsPersonalizedInMovieOnlyAndMixedNotices(bool includeTv)
    {
        await using var fixture = new RazorRenderingFixture();
        var report = Build(CleanupScopeKind.Episode, includeMovie: true, includeTv: includeTv);
        Assert.AreEqual(includeTv ? 2 : 1, report.Requested.Length, "The count remains planned entries related to retained requests.");
        var movie = report.Requested.Single(item => item.ItemKey == "movie");
        Assert.AreEqual("Requested movie", movie.Title);
        Assert.AreEqual("Request", movie.RequestContext);
        Assert.AreEqual(CleanupScopeKind.WholeTitle, movie.ScopeKind);
        Assert.AreEqual(0, movie.EpisodeLabels.Length);

        var html = await fixture.Renderer.RenderAsync(report, "https://local.test", default);
        var csv = ReportService.RenderCsv(report);

        StringAssert.Contains(html, "<h2>Related to your requests</h2>");
        StringAssert.Contains(html, "Requested movie");
        StringAssert.Contains(csv, "\"Related to your requests\",\"Requested movie\"");
        Assert.IsFalse(html.Contains("Private movie", StringComparison.Ordinal));
        Assert.IsFalse(csv.Contains("Private movie", StringComparison.Ordinal));
        Assert.AreEqual(2, System.Text.RegularExpressions.Regex.Matches(html, "<h2>").Count);
    }

    [TestMethod]
    public async Task UnrecordedTvRequestSeasonScopeRemainsOtherContextWithoutInventedEpisodeMatch()
    {
        await using var fixture = new RazorRenderingFixture();
        var report = Build(CleanupScopeKind.Episode, includeMovie: false, unknownSeason: true);
        Assert.AreEqual(0, report.Requested.Length);
        var item = report.Other.Single();
        StringAssert.Contains(item.RequestContext!, "season scope not recorded");
        StringAssert.Contains(item.RequestContext!, "no episode-specific request is inferred");

        var html = await fixture.Renderer.RenderAsync(report, "https://local.test", default);
        var csv = ReportService.RenderCsv(report);

        StringAssert.Contains(html, "<h2>Other planned items</h2>");
        StringAssert.Contains(html, "season scope not recorded");
        StringAssert.Contains(csv, "\"Other planned items\",\"Harbor");
        Assert.IsFalse(html.Contains("Items you requested", StringComparison.Ordinal));
    }

    private static RecipientReport Build(CleanupScopeKind scope, bool includeMovie, bool includeTv = true, bool unknownSeason = false)
    {
        var person = new Person { Id = "recipient", Name = "Alex", LibraryAccessConfirmed = true, AllowedLibraryIds = ["plex:movies", "plex:tv"] };
        var movie = new SourceItem { Id = "movie-source", ConnectionId = "plex", Kind = MediaKind.Movie, LibraryId = "movies", ProviderIds = new() { ["tmdb"] = "101" } };
        var series = new SourceItem { Id = "series-source", ConnectionId = "plex", Kind = MediaKind.Series, LibraryId = "tv", ProviderIds = new() { ["tvdb"] = "202" } };
        var privateMovie = new SourceItem { Id = "private-source", ConnectionId = "plex", Kind = MediaKind.Movie, LibraryId = "private", ProviderIds = new() { ["tmdb"] = "303" } };
        CatalogTitle[] titles =
        [
            new() { Key = "movie", Title = "Requested movie", Kind = MediaKind.Movie, Sources = [movie], LibraryIds = ["plex:movies"] },
            new() { Key = "series", Title = "Harbor", Kind = MediaKind.Series, Sources = [series], LibraryIds = ["plex:tv"] },
            new() { Key = "private", Title = "Private movie", Kind = MediaKind.Movie, Sources = [privateMovie], LibraryIds = ["plex:private"] }
        ];
        var snapshot = new LibrarySnapshot(
            [new() { Id = "plex", Kind = ProviderKind.Plex }, new() { Id = "seerr", Kind = ProviderKind.Seerr, Enabled = true }],
            [movie, series, privateMovie], titles,
            [new() { Id = "request-account", ConnectionId = "seerr", ExternalId = "7", PersonId = person.Id }], [person], [], [],
            [
                new() { ConnectionId = "seerr", ExternalUserId = "7", Kind = MediaKind.Movie, TmdbId = "101", Status = "2" },
                new() { ConnectionId = "seerr", ExternalUserId = "7", Kind = MediaKind.Movie, TmdbId = "303", Status = "2" },
                new() { ConnectionId = "seerr", ExternalUserId = "7", Kind = MediaKind.Series, TvdbId = "202", Seasons = unknownSeason ? [] : [1, 2], Is4K = true, Status = "2" }
            ], [], []);
        var targets = new List<CleanupTarget>
        {
            new() { ItemKey = "private", Title = "Private movie", LibraryIds = ["plex:private"], Reason = "Not played recently" }
        };
        if (includeMovie)
        {
            targets.Add(new() { ItemKey = "movie", Title = "Requested movie", LibraryIds = ["plex:movies"], Reason = "Not played recently" });
        }
        if (includeTv)
        {
            targets.Add(new()
            {
                ItemKey = scope == CleanupScopeKind.WholeTitle ? "series" : CleanupScopes.Key("series", 1, scope == CleanupScopeKind.Episode ? 1 : null),
                ParentTitleKey = scope == CleanupScopeKind.WholeTitle ? null : "series",
                ScopeKind = scope,
                SeasonNumber = scope == CleanupScopeKind.WholeTitle ? null : 1,
                EpisodeNumber = scope == CleanupScopeKind.Episode ? 1 : null,
                Title = scope == CleanupScopeKind.WholeTitle ? "Harbor" : scope == CleanupScopeKind.Season ? "Harbor — Season 1" : "Harbor — S01E01 Pilot",
                LibraryIds = ["plex:tv"],
                Reason = "Not played recently",
                EpisodeLabels = scope == CleanupScopeKind.WholeTitle ? [] : scope == CleanupScopeKind.Season ? ["S01E01 Pilot", "S01E02 Crossing"] : ["S01E01 Pilot"]
            });
        }
        return ReportService.Build(new() { Id = "plan", Name = "Planned cleanup", Targets = targets }, person, snapshot);
    }
}
