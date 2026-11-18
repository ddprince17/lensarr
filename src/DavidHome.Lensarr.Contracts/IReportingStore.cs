using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Contracts;

/// <summary>Transactional persistence for application documents; mutations serialize concurrent writers.</summary>
public interface IReportingStore
{
    /// <summary>Reads at most four thousand exact document IDs using the typed primary key; never scans all retained documents.</summary>
    /// <typeparam name="T">The stored entity type.</typeparam>
    /// <param name="ids">Exact distinct internal document identifiers.</param>
    /// <param name="cancellationToken">Caller cancellation.</param>
    /// <returns>Only existing documents matching these IDs.</returns>
    Task<T[]> ReadManyAsync<T>(string[] ids, CancellationToken cancellationToken = default) where T : Entity;

    /// <summary>Initializes the schema and rejects databases created by a newer schema version.</summary>
    /// <param name="cancellationToken">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    Task InitializeAsync(CancellationToken cancellationToken = default);
    /// <summary>Reads retained documents of the requested entity type.</summary>
    /// <param name="cancellationToken">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>All documents of the requested type, ordered by stable identifier.</returns>
    /// <typeparam name="T">The stored entity or result element type.</typeparam>
    Task<T[]> ReadAllAsync<T>(CancellationToken cancellationToken = default) where T : Entity;
    /// <summary>Reads one typed document by its stable identifier.</summary>
    /// <param name="id">The stable identifier of the document or cleanup plan.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>The document, or null when it is absent.</returns>
    /// <typeparam name="T">The stored entity or result element type.</typeparam>
    Task<T?> ReadAsync<T>(string id, CancellationToken cancellationToken = default) where T : Entity;
    /// <summary>Upserts one entity document in a transaction.</summary>
    /// <param name="entity">The application document to persist.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    /// <typeparam name="T">The stored entity or result element type.</typeparam>
    Task WriteAsync<T>(T entity, CancellationToken cancellationToken = default) where T : Entity;
    /// <summary>Upserts a sequence of entity documents in one transaction.</summary>
    /// <param name="entities">The application documents to persist in one transaction.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    /// <typeparam name="T">The stored entity or result element type.</typeparam>
    Task WriteManyAsync<T>(IEnumerable<T> entities, CancellationToken cancellationToken = default) where T : Entity;
    /// <summary>Removes one typed document by its stable identifier.</summary>
    /// <param name="id">The stable identifier of the document or cleanup plan.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    /// <typeparam name="T">The stored entity or result element type.</typeparam>
    Task DeleteAsync<T>(string id, CancellationToken cancellationToken = default) where T : Entity;
    /// <summary>Reads and transforms one document while holding the serialized writer transaction.</summary>
    /// <param name="id">The stable identifier of the document or cleanup plan.</param>
    /// <param name="mutation">A serialized transformation; null removes the document and identity changes are rejected.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>The transformed document, or null when the mutation removed it.</returns>
    /// <typeparam name="T">The stored entity or result element type.</typeparam>
    Task<T?> MutateAsync<T>(string id, Func<T?, T?> mutation, CancellationToken cancellationToken = default) where T : Entity;
    /// <summary>Commits all supplied replacements and deletions atomically.</summary>
    /// <param name="changes">Serialized replacements and deletions to commit atomically.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    Task CommitAsync(IEnumerable<StoredChange> changes, CancellationToken cancellationToken = default);

    /// <summary>Commits atomically with bounded stage notifications when supported by the store.</summary>
    /// <param name="changes">Serialized replacements and deletions.</param>
    /// <param name="progress">A synchronous, memory-only observer which must not reenter the store or queue writes. Notifications precede commit and do not imply durability; observer failures abort the transaction.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller.</param>
    /// <returns>A task completing after the same atomic commit as CommitAsync.</returns>
    Task CommitWithProgressAsync(IEnumerable<StoredChange> changes, IProgress<StorageWriteProgress> progress, CancellationToken cancellationToken = default)
    {
        return CommitAsync(changes, cancellationToken);
    }
}
