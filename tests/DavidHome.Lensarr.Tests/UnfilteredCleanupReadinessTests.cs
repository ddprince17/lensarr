using System.Text.Json;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class UnfilteredCleanupReadinessTests
{
    public TestContext TestContext { get; set; } = null!;

    [DataTestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task PreparedRowsMatchOriginalWithLessUnfilteredWorkAndCannotOverrideBoundLibraries(bool filtered, bool edgeCases)
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 3, 35, mirrors: true);
        if (edgeCases)
        {
            var sources = await fixture.Store.ReadAllAsync<SourceItem>();
            await fixture.Store.WriteManyAsync(sources.Where(s => s.ConnectionId == "jf").Select(s => s with { LibraryId = "private" }));
            await fixture.Store.WriteAsync(seed.Episodes[0] with { Files = [new("/movies/show-0/0.mkv", null)] });
            await fixture.Store.WriteAsync(seed.Episodes[1] with { Files = [new("/movies/show-0/1.mkv", 0)] });
            await fixture.Store.WriteAsync(seed.Episodes[2] with { Files = seed.Episodes[3].Files });
            var privateCopy = seed.Episodes.First(s => s.ConnectionId == "jf");
            await fixture.Store.WriteAsync(privateCopy with { LibraryId = "private", Files = [new("/movies/private/copy.mkv", 3000)] });
            await fixture.Store.WriteManyAsync(new[]
            {
                new UsageCounter { Id = "unknown-date", ConnectionId = "plex", ExternalItemId = seed.Episodes[4].ExternalId, PlayCount = 2, ObservedAt = fixture.Now },
                new UsageCounter { Id = "private-resume", ConnectionId = "jf", ExternalItemId = privateCopy.ExternalId, PlayCount = 9, HasResumePosition = true, ObservedAt = fixture.Now }
            });
            await fixture.Store.WriteAsync(new Protection { Id = "ancestor-protection", ItemKey = seed.Roots[1], Name = "Preserve" });
            await fixture.Store.WriteAsync(new KeepRequest { Id = "season-keep", ItemKey = seed.Roots[2] + "~tv~0", Status = "pending" });
            var connection = (await fixture.Store.ReadAsync<Connection>("jf"))!;
            await fixture.Store.WriteAsync(connection with { LastSuccessfulSync = fixture.Now.AddDays(-10) });
        }
        var policy = new CleanupPolicy
        {
            IncludeNeverPlayed = true,
            LibraryIds = filtered ? ["plex:tv"] : [],
            MinimumSizeBytes = edgeCases ? 1500 : null,
            MaximumPlays = edgeCases ? 3 : null
        };
        var original = await ObserveAsync(fixture, policy, false);
        // Request the optimization even for a filtered binding: the bound scope must win.
        var optimized = await ObserveAsync(fixture, policy, true);
        CollectionAssert.AreEqual(original.Rows, optimized.Rows, "Every prepared column, including ancestor, ownership and health flags, must match.");
        Assert.IsTrue(original.Rows.Length > 100);
        Assert.AreEqual(2, original.Statements, "Prepare policy and physical inventory once, then apply active cleanup ownership once.");
        Assert.AreEqual(original.Statements, optimized.Statements);
        if (filtered)
        {
            Assert.AreEqual(original.Steps, optimized.Steps, "A nonempty bound library scope must use the original query.");
        }
        else
        {
            Assert.IsTrue(optimized.Steps * 100L < original.Steps * 95L,
                $"Expected meaningful avoided aggregation work: {original.Steps:N0} -> {optimized.Steps:N0} VM steps.");
        }
        Assert.IsTrue(optimized.Bytes <= original.Bytes + 64 * 1024, "Avoided native work must not introduce managed allocation growth.");
        TestContext.WriteLine($"Filtered={filtered}; edges={edgeCases}; rows={original.Rows.Length}; VM={original.Steps}->{optimized.Steps}; bytes={original.Bytes}->{optimized.Bytes}.");
    }

    private static async Task<(string[] Rows, int Steps, int Statements, long Bytes)> ObserveAsync(TestFixture fixture, CleanupPolicy policy, bool optIn)
    {
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await ReportingDb.ConfigureAsync(connection, default);
        await using var transaction = connection.BeginTransaction(deferred: true);
        ReportingTvPolicy.Configure(connection, policy, fixture.Now);
        await using var readiness = new PreparedCleanupReadiness(connection, transaction);
        int steps;
        int statements;
        long bytes;
        using (var observation = new TvQueryObservation(connection))
        {
            var allocated = GC.GetTotalAllocatedBytes(true);
            await readiness.PrepareAsync("""
                WITH matches AS (SELECT id,root,parent FROM reporting_tv_discovery WHERE kind='episode'),
                visible AS (SELECT * FROM matches)
                """, command => command.Parameters.AddWithValue("$libraries", JsonSerializer.Serialize(policy.LibraryIds)), default,
                useUnfilteredCatalogFacts: optIn);
            bytes = GC.GetTotalAllocatedBytes(true) - allocated;
            steps = observation.VmSteps;
            statements = observation.Statements;
        }
        await using var select = ReportingDb.Command(connection, transaction, "SELECT * FROM temp.prepared_cleanup_rows ORDER BY id");
        var rows = new List<string>();
        await using var reader = await select.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var values = new object[reader.FieldCount];
            reader.GetValues(values);
            rows.Add(JsonSerializer.Serialize(values.Select(value => value is DBNull ? null : value)));
        }
        return ([.. rows], steps, statements, bytes);
    }
}
