using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

internal sealed class InterceptingReportingStore(IReportingStore store) : IReportingStore
{
    internal Func<StoredChange[], CancellationToken, Task>? BeforeCommit { get; set; }

    public Task InitializeAsync(CancellationToken cancellationToken = default) => store.InitializeAsync(cancellationToken);
    public Task<T[]> ReadAllAsync<T>(CancellationToken cancellationToken = default) where T : Entity => store.ReadAllAsync<T>(cancellationToken);
    public Task<T?> ReadAsync<T>(string id, CancellationToken cancellationToken = default) where T : Entity => store.ReadAsync<T>(id, cancellationToken);
    public Task WriteAsync<T>(T entity, CancellationToken cancellationToken = default) where T : Entity => CommitAsync([ModelJson.Change(entity)], cancellationToken);
    public Task WriteManyAsync<T>(IEnumerable<T> entities, CancellationToken cancellationToken = default) where T : Entity => CommitAsync(entities.Select(ModelJson.Change), cancellationToken);
    public Task DeleteAsync<T>(string id, CancellationToken cancellationToken = default) where T : Entity => CommitAsync([new StoredChange(typeof(T).Name, id, null)], cancellationToken);
    public Task<T?> MutateAsync<T>(string id, Func<T?, T?> mutation, CancellationToken cancellationToken = default) where T : Entity => store.MutateAsync(id, mutation, cancellationToken);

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
