using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class PeopleBulkProjectionTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task PreferencesRefreshOnlySelectedPeopleAndAuditFailureRollsBackEverything()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var seed = AnalyticsScalabilityFixture.Create(203, 3);
        var sample = seed.Events[0];
        var history = Enumerable.Range(0, 30000).Select(index => sample with
        {
            Id = "unrelated-" + index,
            ExternalEventId = "unrelated-" + index,
            StartedAt = sample.StartedAt.AddMinutes(-index),
            EndedAt = null
        });
        await fixture.Store.CommitAsync(seed.Connections.Select(ModelJson.Change).Concat(seed.Sources.Select(ModelJson.Change))
            .Concat(seed.Identities.Select(ModelJson.Change)).Concat(seed.People.Select(ModelJson.Change))
            .Concat(seed.Users.Select(ModelJson.Change)).Concat(seed.Events.Concat(history).Select(ModelJson.Change)).Concat(seed.Counters.Select(ModelJson.Change)));
        var people = seed.People.Take(200).ToArray();
        await using var connection = new SqliteConnection($"Data Source={fixture.DatabasePath}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE preference_probe(kind TEXT);
            CREATE TRIGGER probe_person AFTER UPDATE ON reporting_people BEGIN INSERT INTO preference_probe VALUES('person'); END;
            CREATE TRIGGER reject_accounts BEFORE DELETE ON reporting_accounts BEGIN SELECT RAISE(ABORT,'unexpected account rebuild'); END;
            CREATE TRIGGER reject_events BEFORE DELETE ON reporting_events BEGIN SELECT RAISE(ABORT,'unexpected event rebuild'); END;
            CREATE TRIGGER reject_daily BEFORE DELETE ON reporting_daily BEGIN SELECT RAISE(ABORT,'unexpected usage rebuild'); END;
            """;
        await command.ExecuteNonQueryAsync();
        var service = new PersonPreferenceService(fixture.Store, fixture.Gate);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.AreEqual((200, 0), await service.UpdateAsync(people.Select(person => person.Id).ToArray(), true, true, "admin", default));
        TestContext.WriteLine($"200-person atomic preference update: {watch.Elapsed.TotalMilliseconds:F1} ms.");
        command.CommandText = "SELECT count(*) FROM preference_probe";
        Assert.AreEqual(200L, await command.ExecuteScalarAsync());
        // Mixed batches must still refresh identity-dependent account projections in either order.
        command.CommandText = "DROP TRIGGER reject_accounts; DROP TRIGGER reject_events; DROP TRIGGER reject_daily; DELETE FROM preference_probe;";
        await command.ExecuteNonQueryAsync();
        var renamed = (await fixture.Store.ReadAsync<Person>("person-202"))! with { Name = "Latest name", NameOverridden = true };
        var preference = (await fixture.Store.ReadAsync<Person>("person-2"))! with { ReportEnabled = false };
        await fixture.Store.CommitAsync([ModelJson.Change(renamed), ModelJson.Change(preference)]);
        command.CommandText = "SELECT count(*) FROM preference_probe";
        Assert.IsTrue(Convert.ToInt64(await command.ExecuteScalarAsync()) > 200, "A later preference must not clear the identity dirty reason.");
        preference.ReportEnabled = true;
        renamed.Name = "Latest name again";
        command.CommandText = "DELETE FROM preference_probe";
        await command.ExecuteNonQueryAsync();
        await fixture.Store.CommitAsync([ModelJson.Change(preference), ModelJson.Change(renamed)]);
        command.CommandText = "SELECT count(*) FROM preference_probe";
        Assert.IsTrue(Convert.ToInt64(await command.ExecuteScalarAsync()) > 200, "Identity invalidation must also work after a preference change.");
        command.CommandText = "DELETE FROM preference_probe; CREATE TRIGGER reject_audit BEFORE INSERT ON documents WHEN new.type='AuditEntry' BEGIN SELECT RAISE(ABORT,'synthetic audit failure'); END;";
        await command.ExecuteNonQueryAsync();
        await Assert.ThrowsExceptionAsync<SqliteException>(() => service.UpdateAsync(["person-0", "person-1"], false, false, "admin", default));
        Assert.IsTrue((await fixture.Store.ReadAsync<Person>("person-0"))!.ReportEnabled);
        command.CommandText = "SELECT count(*) FROM preference_probe";
        Assert.AreEqual(0L, await command.ExecuteScalarAsync());
    }
}
