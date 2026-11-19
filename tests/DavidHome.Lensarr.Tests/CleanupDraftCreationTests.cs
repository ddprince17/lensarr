using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class CleanupDraftCreationTests
{
    [TestMethod]
    public async Task IndexedDraftDoesNotWaitForGlobalGateOrReadWholesaleHistory()
    {
        await using var fixture = new TestFixture();
        var scopes = await CleanupPlanOwnershipTests.ScopesAsync(fixture);
        var guarded = new FaultingReportingStore(fixture.Store)
        {
            ForbiddenReads = [typeof(PlayEvent), typeof(UsageCounter), typeof(SourceItem), typeof(ContentIdentity), typeof(KeepRequest), typeof(CleanupBatch)]
        };
        var cleanup = new CleanupService(guarded, new CatalogService(guarded), fixture.Analytics, fixture.Sync, fixture.Gate,
            new ReportingRuntime(false), fixture.CleanupLogger, fixture.Diagnostics, fixture.Coordinator, fixture.Clock, fixture.CleanupReviews, fixture.Ownership);
        using var held = await fixture.Gate.EnterAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var batch = await cleanup.CreateAsync("Independent", new() { IncludeNeverPlayed = true }, [scopes[0].Key], "admin", timeout.Token,
            scopes.ToDictionary(scope => scope.Key, scope => scope.Fingerprint));
        Assert.AreEqual(scopes[0].Fingerprint, batch.Targets.Single().Fingerprint);
        Assert.AreEqual(batch.Id, (await fixture.Ownership.CheckAsync(scopes, default)).Single().OwningPlanId);
        Assert.AreEqual(0, fixture.Plex.Deletes);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [DataTestMethod]
    [DataRow("fingerprint")]
    [DataRow("protection")]
    [DataRow("ownership")]
    public async Task ChangedSelectionRejectsEveryTargetWithoutPartialDraft(string change)
    {
        await using var fixture = new TestFixture();
        var scopes = await CleanupPlanOwnershipTests.ScopesAsync(fixture, 2);
        var fingerprints = scopes.ToDictionary(scope => scope.Key, scope => scope.Fingerprint);
        if (change == "fingerprint")
        {
            fingerprints[scopes[0].Key] = "stale";
        }
        else if (change == "protection")
        {
            await fixture.Store.WriteAsync(new Protection { ItemKey = scopes[0].Key, Name = "Retain" });
        }
        else
        {
            await fixture.Store.WriteAsync(CleanupPlanOwnershipTests.Batch("Existing", [scopes[0]]));
        }
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Cleanup.CreateAsync("Rejected", new() { IncludeNeverPlayed = true },
            scopes.Select(scope => scope.Key).ToArray(), "admin", default, fingerprints));
        Assert.AreEqual(409, error.StatusCode);
        Assert.IsFalse((await fixture.Store.ReadAllAsync<CleanupBatch>()).Any(batch => batch.Name == "Rejected"));
        Assert.AreEqual(0, (await fixture.Ownership.CheckAsync([scopes[1]], default)).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<AuditEntry>()).Length);
    }

    [TestMethod]
    public async Task IndependentDraftWritersHaveOneWinnerAndAuditFailureRollsBack()
    {
        await using var fixture = new TestFixture();
        var scopes = await CleanupPlanOwnershipTests.ScopesAsync(fixture, 2);
        async Task<bool> CreateAsync()
        {
            try
            {
                await fixture.Cleanup.CreateAsync("Winner", new() { IncludeNeverPlayed = true }, [scopes[0].Key], "admin", default);
                return true;
            }
            catch (ReportingException error) when (error.StatusCode == 409)
            {
                return false;
            }
        }
        using var barrier = new Barrier(2);
        Task<bool> Start() => Task.Run(async () =>
        {
            Assert.IsTrue(barrier.SignalAndWait(TimeSpan.FromSeconds(5)));
            return await CreateAsync();
        });
        var winners = await Task.WhenAll(Start(), Start());
        Assert.AreEqual(1, winners.Count(winner => winner));
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "CREATE TRIGGER reject_draft_audit BEFORE INSERT ON documents WHEN NEW.type='AuditEntry' BEGIN SELECT RAISE(ABORT,'isolated rollback'); END";
        await command.ExecuteNonQueryAsync();
        await Assert.ThrowsExceptionAsync<SqliteException>(() => fixture.Cleanup.CreateAsync("Rollback", new() { IncludeNeverPlayed = true }, [scopes[1].Key], "admin", default));
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<CleanupBatch>()).Length);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<AuditEntry>()).Length);
        Assert.AreEqual(0, (await fixture.Ownership.CheckAsync([scopes[1]], default)).Length);
    }
}
