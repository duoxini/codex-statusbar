using System.Runtime.InteropServices;
using System.Text.Json;

namespace CodexStatusbar;

/// <summary>One row of <c>~/.codex/state_5.sqlite</c>'s <c>threads</c> table.</summary>
internal sealed record StateThreadRecord(
    string Id,
    string? Title,
    string? RolloutPath,
    long TokensUsed,
    long RecencyAtMs,
    string? Name = null,
    string HostId = "local",
    string? Model = null)
{
    public string DisplayName => !string.IsNullOrWhiteSpace(Name)
        ? Name
        : !string.IsNullOrWhiteSpace(Title)
            ? Title
            : Id;
}

/// <summary>
/// Read-only access to <c>state_5.sqlite</c> through the SQLite library that ships with Windows
/// (<c>winsqlite3.dll</c>), so the overlay needs no extra package and never writes to Codex state.
/// Used only for restart recovery / thread titles and as a fallback when the IPC route is down.
/// </summary>
internal static partial class StateDatabase
{
    private const int SqliteOk = 0;
    private const int SqliteRow = 100;
    private const int SqliteDone = 101;
    private const int SqliteOpenReadOnly = 0x00000001;

    private const string ThreadColumns = "id, title, rollout_path, tokens_used, recency_at_ms";

    public static string ResolvePath()
    {
        var codexHome = Environment.GetEnvironmentVariable("CODEX_HOME");
        if (string.IsNullOrWhiteSpace(codexHome))
        {
            codexHome = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".codex");
        }

        return Path.Combine(codexHome, "state_5.sqlite");
    }

    /// <summary>
    /// Resolves the database that belongs to a given sessions root, so an overridden
    /// <c>--sessions</c> path (an isolated test home, a second Codex profile) never falls back to the
    /// default home's database and reports another profile's conversation.
    /// </summary>
    public static string ResolvePathForSessionsRoot(string? sessionsRoot)
    {
        if (!string.IsNullOrWhiteSpace(sessionsRoot))
        {
            var home = Path.GetDirectoryName(sessionsRoot.TrimEnd(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!string.IsNullOrWhiteSpace(home))
            {
                var candidate = Path.Combine(home, "state_5.sqlite");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return ResolvePath();
    }

    public static StateThreadRecord? TryReadThread(string databasePath, string threadId)
    {
        if (string.IsNullOrWhiteSpace(threadId))
        {
            return null;
        }

        return QuerySingle(
            databasePath,
            $"SELECT {ThreadColumns} FROM threads WHERE id = $id LIMIT 1",
            threadId);
    }

    /// <summary>
    /// The most recently viewed non-archived thread. This is the documented fallback when the
    /// Codex IPC pipe is unavailable — never an aggregate across all of ~/.codex.
    /// </summary>
    public static StateThreadRecord? TryReadMostRecentThread(string databasePath) =>
        QuerySingle(
            databasePath,
            $"SELECT {ThreadColumns} FROM threads WHERE archived = 0 " +
            "ORDER BY recency_at_ms DESC LIMIT 1",
            null);

    /// <summary>
    /// Reads recent user sessions for explicit per-window selection. Subagent routes, unnamed CLI
    /// background sessions, and rows without an existing local rollout are omitted. The query is
    /// read-only and pages with bound SQLite parameters until it has enough eligible rows.
    /// </summary>
    public static IReadOnlyList<StateThreadRecord> TryReadRecentThreads(string databasePath, int limit = 30)
    {
        if (limit <= 0 || !File.Exists(databasePath))
        {
            return Array.Empty<StateThreadRecord>();
        }

        IntPtr database = IntPtr.Zero;
        IntPtr statement = IntPtr.Zero;
        IntPtr databasePathPointer = IntPtr.Zero;
        try
        {
            databasePathPointer = Marshal.StringToCoTaskMemUTF8(databasePath);
            if (sqlite3_open_v2(databasePathPointer, out database, SqliteOpenReadOnly, IntPtr.Zero) != SqliteOk)
            {
                return Array.Empty<StateThreadRecord>();
            }

            var columns = ReadThreadColumnNames(database);
            var nameColumn = columns.Contains("name") ? "name" : "NULL";
            var sourceColumn = columns.Contains("source") ? "source" : "NULL";
            var modelColumn = columns.Contains("model") ? "model" : "NULL";
            var sql = $"SELECT id, {nameColumn}, title, rollout_path, tokens_used, recency_at_ms, {sourceColumn}, {modelColumn} " +
                "FROM threads WHERE archived = 0 ORDER BY recency_at_ms DESC LIMIT $limit OFFSET $offset";

            const int pageSize = 128;
            var records = new List<StateThreadRecord>(Math.Min(limit, 256));
            var offset = 0;
            while (records.Count < limit)
            {
                IntPtr pageSqlPointer = IntPtr.Zero;
                try
                {
                    pageSqlPointer = Marshal.StringToCoTaskMemUTF8(sql);
                    if (sqlite3_prepare_v2(database, pageSqlPointer, -1, out statement, IntPtr.Zero) != SqliteOk
                        || sqlite3_bind_int(statement, 1, pageSize) != SqliteOk
                        || sqlite3_bind_int(statement, 2, offset) != SqliteOk)
                    {
                        return Array.Empty<StateThreadRecord>();
                    }

                    var rowsRead = 0;
                    int result;
                    while ((result = sqlite3_step(statement)) == SqliteRow)
                    {
                        rowsRead++;
                        var id = ReadText(statement, 0) ?? string.Empty;
                        var name = ReadText(statement, 1);
                        var title = ReadText(statement, 2);
                        var rolloutPath = ReadText(statement, 3);
                        var source = ReadText(statement, 6);

                        if (string.IsNullOrWhiteSpace(id)
                            || IsSubagentSource(source)
                            || (string.Equals(source, "cli", StringComparison.OrdinalIgnoreCase)
                                && string.IsNullOrWhiteSpace(name))
                            || (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(title))
                            || string.IsNullOrWhiteSpace(rolloutPath)
                            || !Path.IsPathFullyQualified(rolloutPath)
                            || !File.Exists(rolloutPath))
                        {
                            continue;
                        }

                        records.Add(new StateThreadRecord(
                            id,
                            title,
                            rolloutPath,
                            sqlite3_column_int64(statement, 4),
                            sqlite3_column_int64(statement, 5),
                            string.IsNullOrWhiteSpace(name) ? null : name, Model: ReadText(statement, 7)));
                        if (records.Count >= limit)
                        {
                            break;
                        }
                    }

                    if (result != SqliteDone && result != SqliteRow)
                    {
                        return Array.Empty<StateThreadRecord>();
                    }

                    if (records.Count >= limit || rowsRead < pageSize)
                    {
                        break;
                    }

                    offset = checked(offset + rowsRead);
                }
                finally
                {
                    if (statement != IntPtr.Zero)
                    {
                        _ = sqlite3_finalize(statement);
                        statement = IntPtr.Zero;
                    }

                    FreeString(pageSqlPointer);
                }
            }

            return records;
        }
        catch (Exception exception) when (exception is DllNotFoundException
            or EntryPointNotFoundException
            or BadImageFormatException
            or AccessViolationException)
        {
            // No usable SQLite on this machine: explicit thread selection is simply unavailable.
            return Array.Empty<StateThreadRecord>();
        }
        finally
        {
            if (statement != IntPtr.Zero)
            {
                _ = sqlite3_finalize(statement);
            }

            if (database != IntPtr.Zero)
            {
                _ = sqlite3_close_v2(database);
            }

            FreeString(databasePathPointer);
        }
    }

    private static HashSet<string> ReadThreadColumnNames(IntPtr database)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sqlPointer = Marshal.StringToCoTaskMemUTF8("PRAGMA table_info(threads)");
        IntPtr statement = IntPtr.Zero;
        try
        {
            if (sqlite3_prepare_v2(database, sqlPointer, -1, out statement, IntPtr.Zero) != SqliteOk)
            {
                return columns;
            }

            int result;
            while ((result = sqlite3_step(statement)) == SqliteRow)
            {
                var name = ReadText(statement, 1);
                if (!string.IsNullOrWhiteSpace(name))
                {
                    columns.Add(name);
                }
            }

            return result == SqliteDone ? columns : [];
        }
        finally
        {
            if (statement != IntPtr.Zero)
            {
                _ = sqlite3_finalize(statement);
            }

            FreeString(sqlPointer);
        }
    }

    private static bool IsSubagentSource(string? source)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return false;
        }

        if (string.Equals(source, "subagent", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        try
        {
            using var document = JsonDocument.Parse(source);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("subagent", out var subagent)
                && subagent.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static StateThreadRecord? QuerySingle(string databasePath, string sql, string? parameter)
    {
        if (!File.Exists(databasePath))
        {
            return null;
        }

        IntPtr database = IntPtr.Zero;
        IntPtr statement = IntPtr.Zero;
        var databasePathPointer = IntPtr.Zero;
        var sqlPointer = IntPtr.Zero;
        var parameterPointer = IntPtr.Zero;
        try
        {
            databasePathPointer = Marshal.StringToCoTaskMemUTF8(databasePath);
            if (sqlite3_open_v2(databasePathPointer, out database, SqliteOpenReadOnly, IntPtr.Zero) != SqliteOk)
            {
                return null;
            }

            var columns = ReadThreadColumnNames(database);
            var projectedColumns = $"{ThreadColumns}, " + (columns.Contains("name") ? "name" : "NULL")
                + ", " + (columns.Contains("model") ? "model" : "NULL");
            var compatibleSql = sql.Replace(
                $"SELECT {ThreadColumns}",
                $"SELECT {projectedColumns}",
                StringComparison.Ordinal);
            sqlPointer = Marshal.StringToCoTaskMemUTF8(compatibleSql);
            if (sqlite3_prepare_v2(database, sqlPointer, -1, out statement, IntPtr.Zero) != SqliteOk)
            {
                return null;
            }

            if (parameter is not null)
            {
                parameterPointer = Marshal.StringToCoTaskMemUTF8(parameter);
                if (sqlite3_bind_text(statement, 1, parameterPointer, -1, IntPtr.Zero) != SqliteOk)
                {
                    return null;
                }
            }

            if (sqlite3_step(statement) != SqliteRow)
            {
                return null;
            }

            return new StateThreadRecord(
                ReadText(statement, 0) ?? string.Empty,
                ReadText(statement, 1),
                ReadText(statement, 2),
                sqlite3_column_int64(statement, 3),
                sqlite3_column_int64(statement, 4),
                ReadText(statement, 5), Model: ReadText(statement, 6));
        }
        catch (Exception exception) when (exception is DllNotFoundException
            or EntryPointNotFoundException
            or BadImageFormatException
            or AccessViolationException)
        {
            // No usable SQLite on this machine: the overlay simply runs without the state-db fallback.
            return null;
        }
        finally
        {
            if (statement != IntPtr.Zero)
            {
                _ = sqlite3_finalize(statement);
            }

            if (database != IntPtr.Zero)
            {
                _ = sqlite3_close_v2(database);
            }

            FreeString(databasePathPointer);
            FreeString(sqlPointer);
            FreeString(parameterPointer);
        }
    }

    private static void FreeString(IntPtr pointer)
    {
        if (pointer != IntPtr.Zero)
        {
            Marshal.FreeCoTaskMem(pointer);
        }
    }

    private static string? ReadText(IntPtr statement, int column)
    {
        var pointer = sqlite3_column_text(statement, column);
        return pointer == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(pointer);
    }

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int sqlite3_open_v2(IntPtr filename, out IntPtr database, int flags, IntPtr vfs);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int sqlite3_prepare_v2(IntPtr database, IntPtr sql, int byteCount, out IntPtr statement, IntPtr tail);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int sqlite3_bind_text(IntPtr statement, int index, IntPtr value, int byteCount, IntPtr destructor);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int sqlite3_bind_int(IntPtr statement, int index, int value);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int sqlite3_step(IntPtr statement);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern IntPtr sqlite3_column_text(IntPtr statement, int column);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern long sqlite3_column_int64(IntPtr statement, int column);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int sqlite3_finalize(IntPtr statement);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int sqlite3_close_v2(IntPtr database);
}
