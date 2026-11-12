using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Interrupts long synchronous SQLite preparation statements when the owned job stops.</summary>
internal sealed class ReportingInitializationCancellation : IDisposable
{
    private readonly SqliteConnection connection;

    internal ReportingInitializationCancellation(SqliteConnection connection, CancellationToken ct)
    {
        this.connection = connection;
        raw.sqlite3_progress_handler(connection.Handle!, 10000, _ => ct.IsCancellationRequested ? 1 : 0, null);
    }

    public void Dispose()
    {
        raw.sqlite3_progress_handler(connection.Handle!, 0, null!, null);
    }
}
