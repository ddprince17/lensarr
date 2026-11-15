using System.Diagnostics;
using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class CleanupSearchQueryPlanTests
{
    public TestContext TestContext { get; set; } = null!;

    [DataTestMethod]
    [DataRow(24, false)]
    [DataRow(24, true)]
    [DataRow(96, false)]
    [DataRow(96, true)]
    public async Task GroupedSearchReusesDirectMatchesForPageAndCountWithoutChangingHits(int size, bool shown)
    {
        var path = await CleanupLoadFixture.DatabaseAsync();
        await using var connection = new SqliteConnection("Data Source=" + path + ";Mode=ReadOnly");
        await connection.OpenAsync();
        await ReportingDb.ConfigureAsync(connection, default);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        var request = new ListingRequest { Search = "Catalog 0000", PageSize = size, ShowBlocked = shown };
        TvDiscoveryPage expected;
        string[] queries;
        using (var capture = new TvQueryObservation(connection, captureSql: true))
        {
            expected = await ReportingTvDiscovery.ReadAsync(connection, transaction, "grouped", request, policy, default);
            queries = capture.Queries!.ToArray();
        }
        Assert.AreEqual(2, queries.Length, "Capture the actual discovery SELECT and COUNT, not a simplified query.");
        var search = await ReportingTvSearch.ExpressionsAsync(connection, transaction, TvSearchParser.Parse(request.Search), default);
        // Keep the previous complete-root preparation as a test oracle. The production
        // request now scopes operation inventory to candidates and policy to their ancestors.
        await ReportingDb.ExecuteAsync(connection, transaction,
            "CREATE TEMP TABLE prepared_cleanup_rows AS WITH " + ReportingTvPolicy.ForRoots(
                "root IN (SELECT d.root FROM reporting_tv_discovery d WHERE d.rowid IN " +
                "(SELECT rowid FROM reporting_tv_discovery_search WHERE reporting_tv_discovery_search MATCH $match))") + "," +
            ReportingCleanupReadiness.Cte +
            " SELECT p.*,r.flags inventory_flags,r.copies inventory_copies,1 candidate FROM policy_rows p JOIN inventory_flags r ON r.id=p.id",
            default, ("$libraries", "[]"), ("$match", search.Full));
        foreach (var captured in queries)
        {
            var original = captured.Replace("matches AS MATERIALIZED (", "matches AS (", StringComparison.Ordinal);
            var materialized = original.Replace("matches AS (", "matches AS MATERIALIZED (", StringComparison.Ordinal);
            var before = await ObserveAsync(original);
            var after = await ObserveAsync(materialized);
            CollectionAssert.AreEqual(before.Rows, after.Rows);
            Assert.IsTrue(after.Steps * 4 < before.Steps, $"Expected bounded reused matches; {before.Steps:N0}->{after.Steps:N0} VM steps.");
            Assert.IsTrue(after.Bytes < 4 * 1024 * 1024);
            if (after.Rows.Length == 1 && captured.Contains("SELECT count(*) FROM visible", StringComparison.Ordinal))
            {
                Assert.AreEqual(expected.TotalCount.ToString(), after.Rows.Single());
            }
            else
            {
                CollectionAssert.AreEqual(expected.Items.Select(hit => hit.Key).ToArray(), after.Rows.Take(size).ToArray());
            }
            TestContext.WriteLine(JsonSerializer.Serialize(new
            {
                size,
                shown,
                total = expected.TotalCount,
                rows = after.Rows.Length,
                beforeVm = before.Steps,
                afterVm = after.Steps,
                beforeMs = before.Ms,
                afterMs = after.Ms,
                beforeBytes = before.Bytes,
                afterBytes = after.Bytes,
                beforePlan = before.Plan,
                afterPlan = after.Plan
            }));
        }

        async Task<(string[] Rows, int Steps, double Ms, long Bytes, string[] Plan)> ObserveAsync(string sql)
        {
            await using var command = ReportingDb.Command(connection, transaction, "EXPLAIN QUERY PLAN " + sql,
                ("$match", search.Full), ("$own", search.Own), ("$libraries", "[]"), ("$limit", size + 1),
                ("$kind", null), ("$source", null), ("$root", null), ("$server", null), ("$selectedSeason", null), ("$season", null), ("$episode", null));
            var plan = new List<string>();
            await using (var explain = await command.ExecuteReaderAsync())
            {
                while (await explain.ReadAsync())
                {
                    plan.Add(explain.GetString(3));
                }
            }
            command.CommandText = sql;
            using var observation = new TvQueryObservation(connection);
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var watch = Stopwatch.StartNew();
            var rows = new List<string>();
            await using (var reader = await command.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    rows.Add(reader.FieldCount == 1 ? reader.GetInt64(0).ToString() : reader.GetString(reader.GetOrdinal("id")));
                }
            }
            return ([.. rows], observation.VmSteps, watch.Elapsed.TotalMilliseconds,
                GC.GetAllocatedBytesForCurrentThread() - allocated, [.. plan]);
        }
    }
}
