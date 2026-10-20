using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Tests;

internal sealed class FaultingReportingStore(IReportingStore store) : IReportingStore
{
    public Exception? CommitFailure { get; set; }
    public int? FailureOnCommit { get; set; }
    public int CommitCalls { get; private set; }
    public HashSet<Type> ForbiddenReads { get; set; } = [];

    public Task InitializeAsync(CancellationToken cancellationToken = default) => store.InitializeAsync(cancellationToken);
    public Task<T[]> ReadAllAsync<T>(CancellationToken cancellationToken = default) where T : Entity =>
        ForbiddenReads.Contains(typeof(T)) ? throw new InvalidOperationException("Unexpected read of " + typeof(T).Name) : store.ReadAllAsync<T>(cancellationToken);
    public Task<T?> ReadAsync<T>(string id, CancellationToken cancellationToken = default) where T : Entity =>
        store.ReadAsync<T>(id, cancellationToken);
    public Task WriteAsync<T>(T entity, CancellationToken cancellationToken = default) where T : Entity =>
        store.WriteAsync(entity, cancellationToken);
    public Task WriteManyAsync<T>(IEnumerable<T> entities, CancellationToken cancellationToken = default) where T : Entity =>
        store.WriteManyAsync(entities, cancellationToken);
    public Task DeleteAsync<T>(string id, CancellationToken cancellationToken = default) where T : Entity =>
        store.DeleteAsync<T>(id, cancellationToken);
    public Task<T?> MutateAsync<T>(string id, Func<T?, T?> mutation, CancellationToken cancellationToken = default) where T : Entity =>
        store.MutateAsync(id, mutation, cancellationToken);

    public Task CommitAsync(IEnumerable<StoredChange> changes, CancellationToken cancellationToken = default)
    {
        CommitCalls++;
        return CommitFailure is not null && (FailureOnCommit is null || CommitCalls == FailureOnCommit) ?
            Task.FromException(CommitFailure) : store.CommitAsync(changes, cancellationToken);
    }
}
