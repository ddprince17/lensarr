using System.Text.Json;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class CleanupPlanOwnershipQueryTests
{
    public TestContext TestContext { get; set; } = null!;

    [DataTestMethod]
    [DataRow(25)]
    [DataRow(200)]
    public async Task ExactSelectedLookupWorkDoesNotGrowWithUnrelatedOwnersOrReadPlanDocuments(int selected)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await ReportingDb.ConfigureAsync(connection, default);
        var scopes = Enumerable.Range(0, selected).Select(index => new CatalogTitle
        {
            Key = "selected-" + index,
            LibraryIds = ["plex:movies"],
            Sources = [new SourceItem { Id = "source-" + index }],
            AssetKeys = ["asset-" + index],
            FileReferenceKeys = ["reference-" + index]
        }).ToArray();
        var work = new List<int>();
        foreach (var unrelated in new[] { 1000, 10000 })
        {
            await using (var seed = connection.CreateCommand())
            {
                seed.CommandText = """
                    DELETE FROM cleanup_plan_scopes; DELETE FROM cleanup_plan_resources;
                    WITH RECURSIVE numbers(i) AS(SELECT 1 UNION ALL SELECT i+1 FROM numbers WHERE i<$count)
                    INSERT INTO cleanup_plan_scopes(batch,revision,item,root,season,episode,name,libraries)
                    SELECT 'unrelated-'||i,1,'unrelated-'||i,'unrelated-'||i,NULL,NULL,'Synthetic','[]' FROM numbers;
                    INSERT INTO cleanup_plan_resources(kind,key,batch,item)
                    SELECT 'file',root,batch,item FROM cleanup_plan_scopes;
                    """;
                seed.Parameters.AddWithValue("$count", unrelated);
                await seed.ExecuteNonQueryAsync();
            }
            await using var transaction = connection.BeginTransaction(deferred: true);
            using var observation = new TvQueryObservation(connection, captureSql: true);
            Assert.AreEqual(0, (await SqliteCleanupPlanOwnership.CheckAsync(connection, transaction, scopes, default)).Length);
            work.Add(observation.VmSteps);
            Assert.IsTrue(observation.Queries!.All(sql => !sql.Contains("FROM documents", StringComparison.OrdinalIgnoreCase)));
            TestContext.WriteLine($"Selected={selected}; unrelated={unrelated}; VM={observation.VmSteps}; statements={observation.Statements}; no canonical/history reads (authorizer enforced).");
        }
        Assert.IsTrue(Math.Abs(work[0] - work[1]) <= 100, $"Unrelated ownership changed selected query work: {work[0]} / {work[1]}.");
        var rows = scopes.Select(scope => new
        {
            item = scope.Key,
            roots = new[] { scope.Key },
            season = (int?)null,
            episode = (int?)null,
            libraries = scope.LibraryIds,
            resources = new[] { new { kind = "source", key = scope.Sources[0].Id }, new { kind = "file", key = scope.AssetKeys[0] } }
        });
        await using var plan = connection.CreateCommand();
        plan.CommandText = "EXPLAIN QUERY PLAN " + SqliteCleanupPlanOwnership.ConflictsSql;
        plan.Parameters.AddWithValue("$scopes", JsonSerializer.Serialize(rows));
        plan.Parameters.AddWithValue("$exclude", DBNull.Value);
        var details = new List<string>();
        await using (var reader = await plan.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                details.Add(reader.GetString(3));
            }
        }
        Assert.IsTrue(details.Any(detail => detail.Contains("SEARCH o USING INDEX cleanup_plan_scope_seek", StringComparison.Ordinal)));
        Assert.IsTrue(details.Any(detail => detail.Contains("SEARCH r USING COVERING INDEX", StringComparison.Ordinal)));
        Assert.IsFalse(details.Any(detail => System.Text.RegularExpressions.Regex.IsMatch(detail, @"\bSCAN (?:o|r)(?:\s|$)")));
        TestContext.WriteLine(string.Join(Environment.NewLine, details.Where(detail => detail.Contains("SEARCH", StringComparison.Ordinal))));
    }
}
