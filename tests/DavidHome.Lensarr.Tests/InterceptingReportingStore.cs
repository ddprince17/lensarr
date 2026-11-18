using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

internal sealed class InterceptingReportingStore(IReportingStore store) : IReportingStore
{
    internal Func<StoredChange[], CancellationToken, Task>? BeforeCommit { get; set; }
    internal Func<Connection[], Connection[]>? ConnectionOrder { get; set; }

    public Task<T[]> ReadManyAsync<T>(string[] ids, CancellationToken cancellationToken = default) where T : Entity
    {
        return store.ReadManyAsync<T>(ids, cancellationToken);
    }

    public Task InitializeAsync(CancellationToken cancellationToken = default) => store.InitializeAsync(cancellationToken);
    public async Task<T[]> ReadAllAsync<T>(CancellationToken cancellationToken = default) where T : Entity
    {
        var result = await store.ReadAllAsync<T>(cancellationToken);
        return typeof(T) == typeof(Connection) && ConnectionOrder is not null
            ? (T[])(object)ConnectionOrder((Connection[])(object)result) : result;
    }
    public Task<T?> ReadAsync<T>(string id, CancellationToken cancellationToken = default) where T : Entity => store.ReadAsync<T>(id, cancellationToken);
    public Task WriteAsync<T>(T entity, CancellationToken cancellationToken = default) where T : Entity => CommitAsync([ModelJson.Change(entity)], cancellationToken);
    public Task WriteManyAsync<T>(IEnumerable<T> entities, CancellationToken cancellationToken = default) where T : Entity => CommitAsync(entities.Select(ModelJson.Change), cancellationToken);
    public Task DeleteAsync<T>(string id, CancellationToken cancellationToken = default) where T : Entity => CommitAsync([new StoredChange(typeof(T).Name, id, null)], cancellationToken);
    public Task<T?> MutateAsync<T>(string id, Func<T?, T?> mutation, CancellationToken cancellationToken = default) where T : Entity => store.MutateAsync(id, mutation, cancellationToken);

    public async Task CommitWithProgressAsync(IEnumerable<StoredChange> changes, IProgress<StorageWriteProgress> progress, CancellationToken cancellationToken = default)
    {
        var batch = changes.ToArray();
        if (BeforeCommit is not null)
        {
            await BeforeCommit(batch, cancellationToken);
        }
        await store.CommitWithProgressAsync(batch, progress, cancellationToken);
    }

    public async Task CommitAsync(IEnumerable<StoredChange> changes, CancellationToken cancellationToken = default)
    {
        var batch = changes.ToArray();
        if (BeforeCommit is not null)
        {
            await BeforeCommit(batch, cancellationToken);
        }
        await store.CommitAsync(batch, cancellationToken);
    }
}
