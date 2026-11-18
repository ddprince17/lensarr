using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;

namespace DavidHome.Lensarr.Tests;

internal sealed class StartupProbeStore(SqliteReportingStore inner) : IReportingStore, IDisposable
{
    private int reads;
    private int writes;
    internal Action<Entity?>? AfterMutation { get; set; }
    public int Reads => Volatile.Read(ref reads);
    public int Writes => Volatile.Read(ref writes);
    public Task<T[]> ReadManyAsync<T>(string[] ids, CancellationToken cancellationToken = default) where T : Entity
    {
        Interlocked.Increment(ref reads);
        return inner.ReadManyAsync<T>(ids, cancellationToken);
    }

    public Task InitializeAsync(CancellationToken cancellationToken = default) => inner.InitializeAsync(cancellationToken);
    public Task<T[]> ReadAllAsync<T>(CancellationToken cancellationToken = default) where T : Entity
    {
        Interlocked.Increment(ref reads);
        return inner.ReadAllAsync<T>(cancellationToken);
    }
    public Task<T?> ReadAsync<T>(string id, CancellationToken cancellationToken = default) where T : Entity
    {
        Interlocked.Increment(ref reads);
        return inner.ReadAsync<T>(id, cancellationToken);
    }
    public Task WriteAsync<T>(T entity, CancellationToken cancellationToken = default) where T : Entity
    {
        Interlocked.Increment(ref writes);
        return inner.WriteAsync(entity, cancellationToken);
    }
    public Task WriteManyAsync<T>(IEnumerable<T> entities, CancellationToken cancellationToken = default) where T : Entity
    {
        Interlocked.Increment(ref writes);
        return inner.WriteManyAsync(entities, cancellationToken);
    }
    public Task DeleteAsync<T>(string id, CancellationToken cancellationToken = default) where T : Entity
    {
        Interlocked.Increment(ref writes);
        return inner.DeleteAsync<T>(id, cancellationToken);
    }
    public async Task<T?> MutateAsync<T>(string id, Func<T?, T?> mutation, CancellationToken cancellationToken = default) where T : Entity
    {
        Interlocked.Increment(ref writes);
        var result = await inner.MutateAsync(id, mutation, cancellationToken);
        AfterMutation?.Invoke(result);
        return result;
    }
    public Task CommitAsync(IEnumerable<StoredChange> changes, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref writes);
        return inner.CommitAsync(changes, cancellationToken);
    }
    public void Dispose() => inner.Dispose();
}
