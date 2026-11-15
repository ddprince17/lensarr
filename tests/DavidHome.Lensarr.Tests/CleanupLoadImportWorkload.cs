using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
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
    private readonly SyncStatus status;
    private readonly RecordingLogger<SqliteReportingStore> log;
    private readonly List<int> progressCounts = [];
    private readonly ActivityListener listener;
    private readonly ConcurrentBag<Activity> spans = [];
    private Task completion = Task.CompletedTask;
    private TaskCompletionSource transactionStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource projectionStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private DateTimeOffset observedAt;
    private string phase = "idle";
    private int sequence;

    private CleanupLoadImportWorkload(SqliteReportingStore store, UsageCounter[] counters, SyncStatus status, TestContext context, RecordingLogger<SqliteReportingStore> log)
    {
        this.store = store;
        this.counters = counters;
        this.context = context;
        this.status = status;
        this.log = log;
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
                    projectionStarted.TrySetResult();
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

    internal string? OutputPath { get; set; }

    internal string Phase => Volatile.Read(ref phase);

    internal static async Task<CleanupLoadImportWorkload> CreateAsync(string databasePath, SyncStatus status, TestContext context)
    {
        await using (var connection = new SqliteConnection("Data Source=" + databasePath))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA journal_mode";
            Assert.AreEqual("wal", await command.ExecuteScalarAsync(), "Concurrent acceptance must use actual WAL snapshot reads.");
        }
        var log = new RecordingLogger<SqliteReportingStore>();
        var store = new SqliteReportingStore(databasePath, log);
        var counters = await store.ReadAllAsync<UsageCounter>();
        Assert.AreEqual(40482, counters.Length);
        Assert.IsTrue(counters.All(counter => counter.ConnectionId == "jf"));
        return new(store, counters, status, context, log);
    }

    internal async Task<int> StartAsync(bool projection = false)
    {
        // A new cohort starts after the prior real save, before a filter/reset action.
        // Nothing holds the writer artificially or pauses it to manufacture overlap.
        await completion;
        sequence++;
        observedAt = DateTimeOffset.UtcNow;
        transactionStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        projectionStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        completion = Task.Run(async () =>
        {
            status.Started();
            status.ConnectionStarted("jf");
            var progress = new SyncWriteProgress(status, "jf");
            var observer = new RecordingWriteProgress(progress.Report);
            try
            {
                await store.CommitWithProgressAsync(counters.Select(counter => ModelJson.Change(counter with { ObservedAt = observedAt })), observer);
                progressCounts.Add(observer.Updates.Count);
            }
            finally
            {
                status.Completed();
            }
        });
        var entered = projection ? projectionStarted.Task : transactionStarted.Task;
        await Task.WhenAny(entered, completion);
        if (!entered.IsCompleted)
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
            var evidence = JsonSerializer.Serialize(new
            {
                kind = "import-workload",
                journalMode = "wal",
                progressCallbacks = progressCounts.ToArray(),
                storageMetrics = log.Messages.ToArray(),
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
            });
            context.WriteLine(evidence);
            if (OutputPath is not null)
            {
                await File.AppendAllTextAsync(OutputPath, evidence + Environment.NewLine);
            }
        }
        finally
        {
            listener.Dispose();
            store.Dispose();
        }
    }
}
