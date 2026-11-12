using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class TvSearchParserTests
{
    [DataTestMethod]
    [DataRow("rick and morty season2", 2, null, "RICK MORTY")]
    [DataRow("season 1 Rick & Morty", 1, null, "RICK MORTY")]
    [DataRow("Season1", 1, null, "")]
    [DataRow("rick s1e3", 1, 3, "RICK")]
    [DataRow("S01E03 rick", 1, 3, "RICK")]
    [DataRow("season 0", 0, null, "")]
    [DataRow("Anatomy-Park!", null, null, "ANATOMY PARK")]
    public void ParsesOrderIndependentWordsAndExactCoordinates(string text, int? season, int? episode, string terms)
    {
        var query = TvSearchParser.Parse(text);
        Assert.AreEqual(season, query.SeasonNumber);
        Assert.AreEqual(episode, query.EpisodeNumber);
        Assert.AreEqual(terms, string.Join(' ', query.Terms));
    }

    [TestMethod]
    public void CompactConjunctionsAndPunctuationHaveDiscoveryAlternativesWithoutIdentityChanges()
    {
        var query = TvSearchParser.Parse("season1rickandmorty");
        Assert.AreEqual(1, query.SeasonNumber);
        Assert.AreEqual(TvSearchParser.Compact("Rick & Morty"), query.Compact);
        Assert.AreEqual(TvSearchParser.Normalize("Rick and Morty"), TvSearchParser.Normalize("RICK & MORTY"));
        Assert.ThrowsException<ReportingException>(() => TvSearchParser.Parse("s1e0"));
        Assert.ThrowsException<ReportingException>(() => TvSearchParser.Parse("season1 season2"));
    }

    [DataTestMethod]
    [DataRow("RIKC", "RICK", true)]
    [DataRow("RIK", "RICK", true)]
    [DataRow("MORTI", "MORTY", true)]
    [DataRow("RABBIT", "RICK", false)]
    public void FuzzyWordCandidatesHaveABoundedSingleEdit(string query, string candidate, bool expected)
    {
        Assert.AreEqual(expected, TvSearchParser.Near(query, candidate));
    }
}
