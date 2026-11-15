using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace DavidHome.Lensarr.Tests;

internal sealed class TvQueryObservation : IDisposable
{
    private readonly SqliteConnection connection;
    private readonly GCHandle registration;
    internal List<string>? Queries { get; }
    internal int Statements { get; private set; }
    internal int VmSteps { get; private set; }

    internal unsafe TvQueryObservation(SqliteConnection connection, bool captureSql = false)
    {
        this.connection = connection;
        if (captureSql)
        {
            Queries = [];
        }
        registration = GCHandle.Alloc(this);
        var callback = (IntPtr)(delegate* unmanaged[Cdecl]<uint, IntPtr, IntPtr, IntPtr, int>)&OnTrace;
        if (Trace(connection.Handle!.DangerousGetHandle(), 1, callback, GCHandle.ToIntPtr(registration)) != raw.SQLITE_OK)
        {
            registration.Free();
            throw new InvalidOperationException("Could not observe SQLite statements.");
        }
        raw.sqlite3_progress_handler(connection.Handle, 100, _ =>
        {
            VmSteps += 100;
            return 0;
        }, null);
        raw.sqlite3_set_authorizer(connection.Handle, (strdelegate_authorizer)((_, action, table, column, _, _) =>
            action == raw.SQLITE_READ && (table == "documents" || table == "reporting_events" && column == "json") ? raw.SQLITE_DENY : raw.SQLITE_OK), null);
    }

    public void Dispose()
    {
        raw.sqlite3_set_authorizer(connection.Handle!, (strdelegate_authorizer)null!, null);
        raw.sqlite3_progress_handler(connection.Handle!, 0, null!, null);
        Trace(connection.Handle!.DangerousGetHandle(), 0, IntPtr.Zero, IntPtr.Zero);
        registration.Free();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnTrace(uint kind, IntPtr context, IntPtr statement, IntPtr sql)
    {
        var observation = (TvQueryObservation)GCHandle.FromIntPtr(context).Target!;
        observation.Statements++;
        if (observation.Queries is { } queries)
        {
            var text = Marshal.PtrToStringUTF8(sql) ?? "";
            if (text.StartsWith("WITH matches AS", StringComparison.Ordinal))
            {
                queries.Add(text);
            }
        }
        return 0;
    }

    [DllImport("e_sqlite3", EntryPoint = "sqlite3_trace_v2", CallingConvention = CallingConvention.Cdecl)]
    private static extern int Trace(IntPtr database, uint mask, IntPtr callback, IntPtr context);
}
