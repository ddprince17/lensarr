using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

/// <summary>A real counter-save workload confined to one benchmark app's synthetic database clone.</summary>
internal sealed class CleanupLoadImportWorkload : IAsyncDisposable
{
    private readonly SqliteReportingStore store;
    private readonly UsageCounter[] counters;
    private readonly TestContext context;
    private readonly ActivityListener listener;
    private readonly ConcurrentBag<Activity> spans = [];
    private Task completion = Task.CompletedTask;
    private TaskCompletionSource transactionStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private DateTimeOffset observedAt;
    private string phase = "idle";
    private int sequence;

    private CleanupLoadImportWorkload(SqliteReportingStore store, UsageCounter[] counters, TestContext context)
    {
        this.store = store;
        this.counters = counters;
        this.context = context;
        var source = ReportingActivity.Source;
        listener = new ActivityListener
        {
            ShouldListenTo = candidate => candidate == source,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllData,
            ActivityStarted = activity =>
            {
                if (activity.OperationName == "storage.write.transaction")
                {
                    activity.SetTag("cleanup-load.import", sequence);
                    Volatile.Write(ref phase, "canonical-write");
                    transactionStarted.TrySetResult();
                }
                else if (activity.OperationName == "storage.write.projection")
                {
                    activity.SetTag("cleanup-load.import", sequence);
                    Volatile.Write(ref phase, "projection");
                }
            },
            ActivityStopped = activity =>
            {
                if (activity.GetTagItem("cleanup-load.import") is not null)
                {
                    spans.Add(activity);
                    Volatile.Write(ref phase, activity.OperationName == "storage.write.projection" ? "commit" : "idle");
                }
            }
        };
        ActivitySource.AddActivityListener(listener);
    }

    internal string Phase => Volatile.Read(ref phase);

    internal static async Task<CleanupLoadImportWorkload> CreateAsync(string databasePath, TestContext context)
    {
        await using (var connection = new SqliteConnection("Data Source=" + databasePath))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA journal_mode";
            Assert.AreEqual("wal", await command.ExecuteScalarAsync(), "Concurrent acceptance must use actual WAL snapshot reads.");
        }
        var store = new SqliteReportingStore(databasePath);
        var counters = await store.ReadAllAsync<UsageCounter>();
        Assert.AreEqual(40482, counters.Length);
        Assert.IsTrue(counters.All(counter => counter.ConnectionId == "jf"));
        return new(store, counters, context);
    }

    internal async Task<int> StartAsync()
    {
        // A new cohort starts after the prior real save, before a filter/reset action.
        // Nothing holds the writer artificially or pauses it to manufacture overlap.
        await completion;
        sequence++;
        observedAt = DateTimeOffset.UtcNow;
        transactionStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        completion = Task.Run(() => store.WriteManyAsync(counters.Select(counter => counter with { ObservedAt = observedAt })));
        await Task.WhenAny(transactionStarted.Task, completion);
        if (!transactionStarted.Task.IsCompleted)
        {
            await completion;
            Assert.Fail("The synthetic import did not enter the real storage transaction.");
        }
        return sequence;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await completion;
            var persisted = await store.ReadAllAsync<UsageCounter>();
            Assert.IsTrue(sequence > 0);
            Assert.AreEqual(counters.Length, persisted.Count(counter => counter.ObservedAt == observedAt), "Every newer provider observation must persist.");
            Assert.IsTrue(spans.Any(activity => activity.OperationName == "storage.write.projection"));
            context.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "import-workload",
                saves = sequence,
                persistedObservations = persisted.Length,
                phases = spans.OrderBy(activity => activity.StartTimeUtc).Select(activity => new
                {
                    id = activity.GetTagItem("cleanup-load.import"),
                    phase = activity.OperationName,
                    startUtc = activity.StartTimeUtc,
                    endUtc = activity.StartTimeUtc + activity.Duration,
                    ms = activity.Duration.TotalMilliseconds
                })
            }));
        }
        finally
        {
            listener.Dispose();
            store.Dispose();
        }
    }
}
