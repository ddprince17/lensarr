using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace DavidHome.Lensarr.Tests;

internal sealed class SqliteWriteObservation : IDisposable
{
    private readonly SqliteConnection connection;
    internal long VmSteps { get; private set; }

    internal SqliteWriteObservation(SqliteConnection connection)
    {
        this.connection = connection;
        raw.sqlite3_progress_handler(connection.Handle!, 100, _ =>
        {
            VmSteps += 100;
            return 0;
        }, null);
    }

    public void Dispose() => raw.sqlite3_progress_handler(connection.Handle!, 0, null!, null);
}
