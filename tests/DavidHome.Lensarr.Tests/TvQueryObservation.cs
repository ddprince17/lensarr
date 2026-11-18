using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace DavidHome.Lensarr.Tests;

internal sealed class TvQueryObservation : IDisposable
{
    private readonly SqliteConnection connection;
    private readonly GCHandle registration;
    private readonly delegate_authorizer authorizer;
    private bool disposed;
    internal List<string>? Queries { get; }
    internal int Authorizations { get; private set; }
    internal long SqlBytes { get; private set; }
    internal int Statements { get; private set; }
    internal int VmSteps { get; private set; }

    internal unsafe TvQueryObservation(SqliteConnection connection, bool captureSql = false, bool reviewMetadataOnly = false)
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
        // The string delegate marshals every table, column, database and CTE name on
        // every authorization, which would count the guard's allocations as query work.
        authorizer = (_, action, table, column, _, _) =>
        {
            Authorizations++;
            var forbidden = reviewMetadataOnly
                ? IsName(table, "cleanup_review_items"u8) || IsName(table, "cleanup_review_actions"u8) || IsName(table, "cleanup_review_files"u8) ||
                  IsName(table, "cleanup_review_episode_labels"u8) || IsName(table, "cleanup_review_action_members"u8)
                : IsName(table, "documents"u8) || IsName(table, "reporting_events"u8) && IsName(column, "json"u8);
            return action == raw.SQLITE_READ && forbidden ? raw.SQLITE_DENY : raw.SQLITE_OK;
        };
        if (raw.sqlite3_set_authorizer(connection.Handle, authorizer, null) != raw.SQLITE_OK)
        {
            Dispose();
            throw new InvalidOperationException("Could not guard SQLite reads.");
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        raw.sqlite3_set_authorizer(connection.Handle!, (delegate_authorizer)null!, null);
        raw.sqlite3_progress_handler(connection.Handle!, 0, null!, null);
        Trace(connection.Handle!.DangerousGetHandle(), 0, IntPtr.Zero, IntPtr.Zero);
        registration.Free();
    }

    private static unsafe bool IsName(utf8z name, ReadOnlySpan<byte> expected)
    {
        fixed (byte* bytes = name)
        {
            if (bytes is null)
            {
                return false;
            }
            for (var index = 0; index < expected.Length; index++)
            {
                // A shorter SQLite name differs at its terminator, so comparison
                // stops before reading beyond that name's zero-terminated bytes.
                if (bytes[index] != expected[index])
                {
                    return false;
                }
            }
            return bytes[expected.Length] == 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe int OnTrace(uint kind, IntPtr context, IntPtr statement, IntPtr sql)
    {
        var observation = (TvQueryObservation)GCHandle.FromIntPtr(context).Target!;
        observation.Statements++;
        var bytes = (byte*)sql;
        while (*bytes != 0)
        {
            observation.SqlBytes++;
            bytes++;
        }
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
