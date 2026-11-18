using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

internal sealed class ImportBarrierStore(IReportingStore store) : IReportingStore
{
    internal Func<CancellationToken, Task>? BeforeSnapshotCommit { get; set; }
    internal Func<CancellationToken, Task>? AfterSnapshotCommit { get; set; }

    public Task<T[]> ReadManyAsync<T>(string[] ids, CancellationToken cancellationToken = default) where T : Entity
    {
        return store.ReadManyAsync<T>(ids, cancellationToken);
    }

    public Task InitializeAsync(CancellationToken cancellationToken = default) => store.InitializeAsync(cancellationToken);
    public Task<T[]> ReadAllAsync<T>(CancellationToken cancellationToken = default) where T : Entity => store.ReadAllAsync<T>(cancellationToken);
    public Task<T?> ReadAsync<T>(string id, CancellationToken cancellationToken = default) where T : Entity => store.ReadAsync<T>(id, cancellationToken);
    public Task WriteAsync<T>(T entity, CancellationToken cancellationToken = default) where T : Entity => store.WriteAsync(entity, cancellationToken);
    public Task WriteManyAsync<T>(IEnumerable<T> entities, CancellationToken cancellationToken = default) where T : Entity => store.WriteManyAsync(entities, cancellationToken);
    public Task DeleteAsync<T>(string id, CancellationToken cancellationToken = default) where T : Entity => store.DeleteAsync<T>(id, cancellationToken);
    public Task<T?> MutateAsync<T>(string id, Func<T?, T?> mutation, CancellationToken cancellationToken = default) where T : Entity => store.MutateAsync(id, mutation, cancellationToken);

    public async Task CommitAsync(IEnumerable<StoredChange> changes, CancellationToken cancellationToken = default)
    {
        var batch = changes.ToArray();
        var snapshot = batch.Any(change => change.Type == nameof(ExternalUser)) && batch.Any(change => change.Type == nameof(SyncRun));
        if (snapshot && BeforeSnapshotCommit is not null)
        {
            await BeforeSnapshotCommit(cancellationToken);
        }
        await store.CommitAsync(batch, cancellationToken);
        if (snapshot && AfterSnapshotCommit is not null)
        {
            await AfterSnapshotCommit(cancellationToken);
        }
    }
}
