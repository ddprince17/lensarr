using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class NoticeRelationshipTests
{
    [DataTestMethod]
    [DataRow(CleanupScopeKind.WholeTitle, 1, true, true, RequestRelationship.RelatedSeason)]
    [DataRow(CleanupScopeKind.Season, 1, true, true, RequestRelationship.RelatedSeason)]
    [DataRow(CleanupScopeKind.Episode, 1, true, true, RequestRelationship.RelatedSeason)]
    [DataRow(CleanupScopeKind.Episode, 2, true, false, RequestRelationship.NoMatchingRequest)]
    [DataRow(CleanupScopeKind.WholeTitle, 1, false, true, RequestRelationship.RelatedSeries)]
    [DataRow(CleanupScopeKind.Episode, 1, false, false, RequestRelationship.Unknown)]
    [DataRow(CleanupScopeKind.Episode, null, true, false, RequestRelationship.Unknown)]
    public void TvEvidenceDoesNotTurnASeasonOrUnrecordedScopeIntoAnEpisodeRequest(CleanupScopeKind scope, int? season, bool recordedSeason, bool relatedSection, RequestRelationship expected)
    {
        var person = new Person { Id = "person", LibraryAccessConfirmed = true, AllowedLibraryIds = ["plex:tv"] };
        var source = new SourceItem { Id = "source", ConnectionId = "plex", Kind = MediaKind.Series, LibraryId = "tv", ProviderIds = new() { ["tvdb"] = "100" } };
        var title = new CatalogTitle { Key = "series", Kind = MediaKind.Series, Sources = [source], LibraryIds = ["plex:tv"] };
        var request = new MediaRequest { Id = "request", ConnectionId = "seerr", ExternalUserId = "requester", Kind = MediaKind.Series, TvdbId = "100", Seasons = recordedSeason ? [1] : [] };
        var snapshot = new LibrarySnapshot([new Connection { Id = "seerr", Enabled = true, Kind = ProviderKind.Seerr }], [source], [title],
            [new ExternalUser { Id = "account", ConnectionId = "seerr", ExternalId = "requester", PersonId = person.Id }], [person], [], [], [request], [], []);
        var batch = new CleanupBatch { Targets = [new CleanupTarget { ItemKey = "series", ParentTitleKey = "series", ScopeKind = scope, SeasonNumber = season }] };
        var report = ReportService.Build(batch, person, snapshot, new HashSet<string>());
        var item = report.Requested.Concat(report.Other).Single();

        Assert.AreEqual(relatedSection, report.Requested.Length == 1);
        Assert.AreEqual(expected, item.Relationship);
        Assert.IsNotNull(item.RequestContext);
        if (scope == CleanupScopeKind.Episode)
        {
            Assert.IsTrue(item.RequestContext.Contains("no episode-specific request is inferred", StringComparison.Ordinal));
        }
    }
}
