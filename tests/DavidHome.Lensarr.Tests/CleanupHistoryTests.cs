using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class CleanupHistoryTests
{
    [DataTestMethod]
    [DataRow(ProviderKind.Plex, false)]
    [DataRow(ProviderKind.Plex, true)]
    [DataRow(ProviderKind.Jellyfin, false)]
    public async Task AHealthyMediaServerCanQualifyWithoutTautulliOrConfirmedCoverage(ProviderKind kind, bool estimates)
    {
        await using var fixture = new TestFixture();
        await InitializeAsync(fixture, kind, estimates);

        var candidate = (await fixture.Cleanup.PreviewAsync(new())).Single();

        Assert.IsTrue(candidate.Eligible, string.Join("; ", candidate.Reasons));
        Assert.AreEqual(0, candidate.Reasons.Length);
        Assert.IsTrue(candidate.Warnings.Any(warning => warning.Contains("History coverage is unconfirmed")));
        Assert.IsFalse(candidate.Metrics.HistoryReliable, "Unknown coverage stays explicit without blocking cleanup.");
        Assert.AreEqual(fixture.Now.AddDays(-400), candidate.Metrics.LastPlayedAt);
        Assert.AreEqual(estimates ? 2d : null, candidate.Metrics.WatchHours);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<Connection>()).Length);
    }

    [TestMethod]
    public async Task NeverPlayedInclusionRemainsExplicitAndDoesNotRequireConfirmedCoverage()
    {
        await using var fixture = new TestFixture();
        await InitializeAsync(fixture, played: false);
        var excluded = (await fixture.Cleanup.PreviewAsync(new())).Single();
        Assert.IsFalse(excluded.Eligible);
        Assert.IsTrue(excluded.Reasons.Contains("Never-played items are excluded by this policy"));

        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        var included = (await fixture.Cleanup.PreviewAsync(policy)).Single();
        Assert.IsTrue(included.Eligible);
        Assert.IsTrue(included.Warnings.Length > 0);
        var batch = await fixture.Cleanup.CreateAsync("Never played in imported history", policy, [included.Metrics.Item.Key], "admin", default);
        Assert.AreEqual("No recorded plays in imported history", batch.Targets.Single().Reason);
    }

    [TestMethod]
    public async Task AShortConfirmedWindowAddsAReviewNoteInsteadOfBlockingOlderRecordedActivity()
    {
        await using var fixture = new TestFixture();
        await InitializeAsync(fixture);
        var connection = (await fixture.Store.ReadAsync<Connection>("media"))!;
        await fixture.Store.WriteAsync(connection with
        {
            HistoryReliableSince = fixture.Now.AddDays(-30)
        });

        var candidate = (await fixture.Cleanup.PreviewAsync(new())).Single();

        Assert.IsTrue(candidate.Eligible);
        Assert.IsTrue(candidate.Warnings.Any(warning => warning.Contains("History coverage is unconfirmed")));
    }

    [DataTestMethod]
    [DataRow("failure")]
    [DataRow("never-synced")]
    [DataRow("stale")]
    public async Task RequiredMediaServerFailuresRemainSpecificBlockingReasons(string issue)
    {
        await using var fixture = new TestFixture();
        await InitializeAsync(fixture);
        var connection = (await fixture.Store.ReadAsync<Connection>("media"))!;
        connection.Error = issue == "failure" ? "Authentication failed" : null;
        connection.LastSuccessfulSync = issue == "never-synced" ? null : issue == "stale" ? fixture.Now.AddHours(-3) : fixture.Now;
        await fixture.Store.WriteAsync(connection);

        var candidate = (await fixture.Cleanup.PreviewAsync(new())).Single();

        Assert.IsFalse(candidate.Eligible);
        Assert.IsTrue(candidate.Reasons.Any(reason => reason.StartsWith("Media server media")));
        Assert.IsFalse(candidate.Reasons.Any(reason => reason.Contains("History coverage or connection health")));
    }

    [DataTestMethod]
    [DataRow("failure")]
    [DataRow("never-synced")]
    [DataRow("stale")]
    [DataRow("disabled")]
    public async Task OptionalTautulliProblemsDoNotBlockHealthyPlex(string issue)
    {
        await using var fixture = new TestFixture();
        await InitializeAsync(fixture);
        await fixture.Store.WriteAsync(fixture.Connection("tautulli", ProviderKind.Tautulli) with
        {
            MediaServerConnectionId = "media",
            Enabled = issue != "disabled",
            Error = issue == "failure" ? "Authentication failed" : null,
            LastSuccessfulSync = issue == "never-synced" ? null : issue == "stale" ? fixture.Now.AddHours(-3) : fixture.Now
        });

        var candidate = (await fixture.Cleanup.PreviewAsync(new())).Single();

        Assert.IsTrue(candidate.Eligible, string.Join("; ", candidate.Reasons));
        Assert.IsTrue(candidate.Warnings.Any(warning => warning.Contains("History coverage is unconfirmed")));
        Assert.AreEqual(issue != "disabled", candidate.Warnings.Any(warning => warning.Contains("Optional history connection tautulli")));
    }

    [TestMethod]
    public async Task HealthyTautulliHistoryStillSuppliesCoverageAndRecentPlayback()
    {
        await using var fixture = new TestFixture();
        await InitializeAsync(fixture, estimates: true);
        await fixture.Store.WriteAsync(fixture.Connection("tautulli", ProviderKind.Tautulli) with
        {
            MediaServerConnectionId = "media",
            DetailedHistoryFrom = fixture.Now.AddYears(-3)
        });
        var detailed = new PlayEvent
        {
            Id = "detailed",
            ConnectionId = "tautulli",
            MediaServerConnectionId = "media",
            ExternalItemId = "1",
            ExternalUserId = "1",
            ExternalEventId = "detailed",
            StartedAt = fixture.Now.AddDays(-2),
            ActiveSeconds = 3600,
            Evidence = EvidenceKind.DetailedSession
        };
        await fixture.Store.WriteAsync(detailed);

        var recent = (await fixture.Cleanup.PreviewAsync(new())).Single();
        Assert.IsFalse(recent.Eligible);
        Assert.IsTrue(recent.Reasons.Contains("Played within the inactivity window"));
        Assert.AreEqual(0, recent.Warnings.Length);
        Assert.AreEqual(1, recent.Metrics.Plays);
        Assert.AreEqual(1, recent.Metrics.NativeHistoryPlays, "An unmatched older native record remains visible within Tautulli's queried window.");
        Assert.AreEqual(1, recent.Metrics.WatchTime.EstimatedPlays);

        await fixture.Store.WriteAsync(detailed with
        {
            StartedAt = fixture.Now.AddDays(-400)
        });
        var inactive = (await fixture.Cleanup.PreviewAsync(new())).Single();
        Assert.IsTrue(inactive.Eligible);
        Assert.AreEqual(0, inactive.Warnings.Length);
        Assert.AreEqual(0, inactive.Metrics.NativeHistoryPlays, "The detailed session replaces the native record when they actually overlap.");
        Assert.AreEqual(0, inactive.Metrics.WatchTime.EstimatedPlays);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PlexOnlyPlansReachDeletionWithUnknownCoverageButFreshPlaybackStillStopsThem(bool freshPlayback)
    {
        await using var fixture = new TestFixture();
        await InitializeAsync(fixture, estimates: true);
        var candidate = (await fixture.Cleanup.PreviewAsync(new())).Single();
        var batch = await fixture.Cleanup.CreateAsync("Plex-only cleanup", new(), [candidate.Metrics.Item.Key], "admin", default);
        await fixture.Workflow.StartNoticesAsync(batch.Id, "admin", default);
        await fixture.Workflow.ConfirmNoticesAsync(batch.Id, "admin", default);
        if (freshPlayback)
        {
            fixture.Plex.Usage = new ConnectorSnapshot
            {
                Events = [new() { Id = "fresh", ConnectionId = "media", MediaServerConnectionId = "media",
                ExternalItemId = "1", ExternalUserId = "1", ExternalEventId = "fresh", StartedAt = fixture.Now, Evidence = EvidenceKind.NativeHistory }]
            };
        }

        await fixture.ExecuteReviewedAsync(batch.Id, "admin", default);

        Assert.AreEqual(freshPlayback ? 0 : 1, fixture.Plex.Deletes);
        var finished = (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        Assert.AreEqual(freshPlayback ? TargetStatus.Skipped : TargetStatus.Deleted, finished.Targets.Single().Status);
    }

    private static async Task InitializeAsync(TestFixture fixture, ProviderKind kind = ProviderKind.Plex, bool estimates = false, bool played = true)
    {
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("media", kind) with
        {
            HistoryReliableSince = null,
            EstimateWatchTime = estimates
        });
        var item = fixture.Movie("media") with
        {
            RuntimeSeconds = 7200
        };
        await fixture.SeedAsync(item);
        if (played)
        {
            if (kind == ProviderKind.Plex)
            {
                await fixture.Store.WriteAsync(new PlayEvent
                {
                    Id = "old",
                    ConnectionId = "media",
                    MediaServerConnectionId = "media",
                    ExternalItemId = "1",
                    ExternalUserId = "1",
                    ExternalEventId = "old",
                    StartedAt = fixture.Now.AddDays(-400),
                    Evidence = EvidenceKind.NativeHistory
                });
            }
            else
            {
                await fixture.Store.WriteAsync(new UsageCounter
                {
                    Id = "counter",
                    ConnectionId = "media",
                    ExternalItemId = "1",
                    ExternalUserId = "1",
                    PlayCount = 1,
                    LastPlayedAt = fixture.Now.AddDays(-400)
                });
            }
        }
        var adapter = kind == ProviderKind.Plex ? fixture.Plex : fixture.Jellyfin;
        adapter.Snapshot = new ConnectorSnapshot { CatalogComplete = true, Items = [item] };
        adapter.Verified = [item];
    }
}
