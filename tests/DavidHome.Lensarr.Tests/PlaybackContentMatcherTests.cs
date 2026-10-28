using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class PlaybackContentMatcherTests
{
    [DataTestMethod]
    [DataRow("plex://movie/original", "plex://movie/original", true)]
    [DataRow("plex://movie/original?lang=en", "plex://movie/original", true)]
    [DataRow("plex://movie/original", "plex://movie/replacement", false)]
    public void ComparableGuidsTakePrecedenceOverDisplayMetadata(string historicalGuid, string currentGuid, bool expected)
    {
        var source = Movie() with { ContentGuid = currentGuid };
        var history = MovieIdentity() with { Guid = historicalGuid };

        Assert.AreEqual(expected, PlaybackContentMatcher.Matches(history, source));
        if (expected)
        {
            Assert.IsTrue(PlaybackContentMatcher.Matches(history with { Title = "An older translated title", Year = 2019 }, source));
        }
    }

    [DataTestMethod]
    [DataRow("com.plexapp.agents.themoviedb://123?lang=en", true)]
    [DataRow("tmdb://123", true)]
    [DataRow("tmdb://456", false)]
    public void LegacyAgentGuidsCompareWithExternalProviderIdentity(string guid, bool expected)
    {
        Assert.AreEqual(expected, PlaybackContentMatcher.Matches(MovieIdentity() with { Guid = guid }, Movie()));
    }

    [DataTestMethod]
    [DataRow("A film", 2020, true)]
    [DataRow(" a FILM ", 2020, true)]
    [DataRow("A film", 1984, false)]
    [DataRow("Another film", 2020, false)]
    public void MovieMetadataMustMatchTitleAndYear(string title, int year, bool expected)
    {
        Assert.AreEqual(expected, PlaybackContentMatcher.Matches(MovieIdentity() with { Title = title, Year = year }, Movie()));
    }

    [DataTestMethod]
    [DataRow("Nobody Wants This", "When Noah Met Joanne", 2, 10, true)]
    [DataRow("Survivor", "My Messy, Sweet Little Friend", 46, 12, false)]
    [DataRow("Another series", "When Noah Met Joanne", 2, 10, false)]
    [DataRow("Nobody Wants This", "When Noah Met Joanne", 1, 10, false)]
    [DataRow("Nobody Wants This", "When Noah Met Joanne", 2, 9, false)]
    [DataRow("Nobody Wants This", "Another episode", 2, 10, false)]
    public void ReusedEpisodeIdsNeedMatchingSeriesAndEpisodeMetadata(string series, string title, int season, int episode, bool expected)
    {
        var history = EpisodeIdentity() with { SeriesTitle = series, Title = title, SeasonNumber = season, EpisodeNumber = episode };

        Assert.AreEqual(expected, PlaybackContentMatcher.Matches(history, Episode()));
    }

    [TestMethod]
    public void MovieHistoryCannotMatchAnEpisodeEvenWithTheSameGuid()
    {
        var history = MovieIdentity() with { Guid = "plex://episode/same", Title = "Ghostbusters: Frozen Empire" };

        Assert.IsFalse(PlaybackContentMatcher.Matches(history, Episode() with { ContentGuid = history.Guid }));
    }

    [TestMethod]
    public void LegacyEpisodeGuidIsNotComparedWithAStandaloneEpisodeProviderId()
    {
        var source = Episode() with { ContentGuid = "plex://episode/current", ProviderIds = new() { ["tvdb"] = "11162583" } };
        var history = EpisodeIdentity() with { Guid = "com.plexapp.agents.thetvdb://450093/2/10?lang=en" };

        Assert.IsTrue(PlaybackContentMatcher.Matches(history, source));
        Assert.IsFalse(PlaybackContentMatcher.Matches(history with { SeriesTitle = "Survivor" }, source));
    }

    [TestMethod]
    public void MissingIdentityAndIncompleteMetadataCannotValidateAReusableItemId()
    {
        Assert.IsFalse(PlaybackContentMatcher.Matches(null, Movie()));
        Assert.IsFalse(PlaybackContentMatcher.Matches(MovieIdentity(), null));
        Assert.IsFalse(PlaybackContentMatcher.Matches(MovieIdentity() with { Year = null }, Movie()));
        Assert.IsFalse(PlaybackContentMatcher.Matches(MovieIdentity(), Movie() with { Year = null }));
        Assert.IsFalse(PlaybackContentMatcher.Matches(MovieIdentity() with { Year = 0 }, Movie() with { Year = 0 }));
        Assert.IsFalse(PlaybackContentMatcher.Matches(EpisodeIdentity() with { SeriesTitle = null }, Episode()));
        Assert.IsFalse(PlaybackContentMatcher.Matches(EpisodeIdentity() with { SeasonNumber = null }, Episode()));
        Assert.IsFalse(PlaybackContentMatcher.Matches(EpisodeIdentity() with { EpisodeNumber = null }, Episode()));
        Assert.IsFalse(PlaybackContentMatcher.Matches(EpisodeIdentity() with { Year = 2024 }, Episode() with { Year = 2025 }));
        Assert.IsFalse(PlaybackContentMatcher.Matches(MovieIdentity() with { Guid = "local://51502", Year = null }, Movie() with { ContentGuid = "local://51502" }));
    }

    private static SourceItem Movie() => new()
    {
        ExternalId = "51502",
        Kind = MediaKind.Movie,
        Title = "A film",
        Year = 2020,
        ProviderIds = new() { ["tmdb"] = "123" }
    };

    private static PlaybackContentIdentity MovieIdentity() => new()
    {
        Kind = MediaKind.Movie,
        Title = "A film",
        Year = 2020
    };

    private static SourceItem Episode() => new()
    {
        ExternalId = "51502",
        Kind = MediaKind.Episode,
        Title = "When Noah Met Joanne",
        SeriesTitle = "Nobody Wants This",
        SeasonNumber = 2,
        EpisodeNumber = 10
    };

    private static PlaybackContentIdentity EpisodeIdentity() => new()
    {
        Kind = MediaKind.Episode,
        Title = "When Noah Met Joanne",
        SeriesTitle = "Nobody Wants This",
        SeasonNumber = 2,
        EpisodeNumber = 10
    };
}
