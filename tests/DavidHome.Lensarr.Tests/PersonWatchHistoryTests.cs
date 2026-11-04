using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class PersonWatchHistoryTests
{
    [DataTestMethod]
    [DataRow(null)]
    [DataRow(365)]
    public async Task NativeHistorySurvivesTautulliCoverageGapsAndPagesBackTo2023(int? days)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync([
            fixture.Connection("plex"),
            fixture.Connection("tautulli", ProviderKind.Tautulli) with
            {
                MediaServerConnectionId = "plex",
                DetailedHistoryFrom = DateTimeOffset.MinValue
            }
        ]);
        await fixture.SeedAsync(fixture.Movie("plex"));
        await fixture.Store.WriteManyAsync([
            new Person { Id = "viewer", Name = "Viewer" },
            new Person { Id = "other", Name = "Other viewer" }
        ]);
        await fixture.Store.WriteManyAsync([
            new ExternalUser { Id = "plex-user", ConnectionId = "plex", ExternalId = "1", PersonId = "viewer" },
            new ExternalUser { Id = "tautulli-user", ConnectionId = "tautulli", ExternalId = "42", PersonId = "viewer" },
            new ExternalUser { Id = "other-user", ConnectionId = "tautulli", ExternalId = "99", PersonId = "other" }
        ]);
        var native = new PlayEvent
        {
            ConnectionId = "plex",
            MediaServerConnectionId = "plex",
            ExternalItemId = "1",
            ExternalUserId = "1",
            Evidence = EvidenceKind.NativeHistory
        };
        var historical = Enumerable.Range(0, 130).Select(index => native with
        {
            Id = "native-" + index.ToString("D3"),
            ExternalEventId = "native-" + index,
            StartedAt = new DateTimeOffset(2023, 3, 1, 12, 0, 0, TimeSpan.Zero).AddDays(index / 2)
        }).ToArray();
        var gap = native with
        {
            Id = "native-gap",
            ExternalEventId = "gap",
            StartedAt = new DateTimeOffset(2025, 1, 1, 12, 0, 0, TimeSpan.Zero)
        };
        var recent = native with
        {
            Id = "native-recent",
            ExternalEventId = "recent",
            StartedAt = fixture.Now.AddDays(-2)
        };
        var measured = recent with
        {
            Id = "measured",
            ConnectionId = "tautulli",
            ExternalUserId = "42",
            ExternalEventId = "measured",
            Evidence = EvidenceKind.DetailedSession,
            ActiveSeconds = 1800,
            EndedAt = recent.StartedAt.AddMinutes(30)
        };
        await fixture.Store.WriteManyAsync(historical.Concat([
            gap, recent, measured,
            measured with
            {
                Id = "other-viewer",
                ExternalUserId = "99",
                ExternalEventId = "other-viewer",
                StartedAt = gap.StartedAt,
                EndedAt = gap.StartedAt.AddMinutes(30)
            }
        ]));
        var expected = historical.Concat([gap, measured])
            .Where(play => days is null || play.StartedAt >= fixture.Now.AddDays(-days.Value))
            .OrderByDescending(play => play.StartedAt).ThenBy(play => play.Id, StringComparer.Ordinal).ToArray();
        var snapshot = await fixture.Catalog.ReadAsync();
        var calculated = new PersonActivityService(fixture.Analytics).Calculate(snapshot, "viewer", new(), fixture.Now, days);
        Assert.AreEqual(expected.Length, calculated.Activity.Total);
        Assert.AreEqual(expected.Length, calculated.Person.RecordedPlays);
        var seen = new List<string>();
        string? cursor = null;
        do
        {
            var report = await fixture.Queries.PersonDetailsAsync("viewer", new()
            {
                Days = days,
                PageSize = 24,
                Cursor = cursor
            });
            Assert.AreEqual(expected.Length, report.Person.RecordedPlays);
            Assert.AreEqual(expected.Length, report.Sources.Single().RecordedPlays);
            Assert.AreEqual(0.5d, report.Person.WatchHours);
            Assert.IsTrue(report.Activity.Items.Length <= 24);
            Assert.AreEqual(report.Activity.HasMore, report.Activity.NextCursor is not null);
            seen.AddRange(report.Activity.Items.Select(play => play.Id));
            Assert.IsTrue(seen.Count <= expected.Length, "History paging must advance without repeating records.");
            cursor = report.Activity.NextCursor;
        }
        while (cursor is not null);
        CollectionAssert.AreEqual(expected.Select(play => play.Id).ToArray(), seen.ToArray());
    }
}
