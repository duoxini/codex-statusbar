using System.Runtime.InteropServices;

namespace CodexStatusbar;

internal sealed record StateDatabaseNamingCheck(string Name, bool Passed, string Detail);

/// <summary>Temporary-database coverage for production state database naming and filtering.</summary>
internal static class StateDatabaseNamingTests
{
    private const int SqliteOk = 0;
    private const int SqliteOpenReadWrite = 0x00000002;
    private const int SqliteOpenCreate = 0x00000004;

    public static IReadOnlyList<StateDatabaseNamingCheck> Evaluate()
    {
        var checks = new List<StateDatabaseNamingCheck>();
        var root = Path.Combine(Path.GetTempPath(), $"codex-state-naming-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var modernDb = Path.Combine(root, "modern.sqlite");
            var namedRollout = CreateRollout(root, "named.jsonl");
            var subagentRollout = CreateRollout(root, "subagent.jsonl");
            var cliRollout = CreateRollout(root, "cli.jsonl");
            var oldRollout = CreateRollout(root, "old.jsonl");
            CreateDatabase(modernDb,
                "CREATE TABLE threads (id TEXT PRIMARY KEY, title TEXT NOT NULL, rollout_path TEXT NOT NULL, " +
                "tokens_used INTEGER, recency_at_ms INTEGER, archived INTEGER, name TEXT, source TEXT);" +
                $"INSERT INTO threads VALUES ('named','Prompt title','{EscapeSql(namedRollout)}',10,400,0,'Friendly session','vscode');" +
                $"INSERT INTO threads VALUES ('subagent','Child title','{EscapeSql(subagentRollout)}',20,300,0,NULL,'{{\"subagent\":{{\"thread_spawn\":true}}}}');" +
                $"INSERT INTO threads VALUES ('cli-empty','CLI background','{EscapeSql(cliRollout)}',30,200,0,NULL,'cli');");

            var recent = StateDatabase.TryReadRecentThreads(modernDb, 10);
            var named = recent.SingleOrDefault(record => record.Id == "named");
            Check(checks, "modern schema prefers name and preserves title",
                named is { Name: "Friendly session", Title: "Prompt title", DisplayName: "Friendly session" },
                named is null ? "named row was not returned" : "name/title/display-name projection differed");
            Check(checks, "modern schema filters subagent and unnamed CLI",
                recent.All(record => record.Id is not ("subagent" or "cli-empty")) && recent.Count == 1,
                "candidate set did not match expected eligible rows");
            var single = StateDatabase.TryReadThread(modernDb, "named");
            Check(checks, "single-thread lookup reads name",
                single is { Name: "Friendly session", Title: "Prompt title", DisplayName: "Friendly session" },
                single is null ? "thread lookup returned no row" : "single-thread name/title projection differed");

            var oldDb = Path.Combine(root, "old.sqlite");
            CreateDatabase(oldDb,
                "CREATE TABLE threads (id TEXT PRIMARY KEY, title TEXT NOT NULL, rollout_path TEXT NOT NULL, " +
                "tokens_used INTEGER, recency_at_ms INTEGER, archived INTEGER);" +
                $"INSERT INTO threads VALUES ('legacy','Legacy desktop title','{EscapeSql(oldRollout)}',40,100,0);");
            var oldRecent = StateDatabase.TryReadRecentThreads(oldDb, 10);
            var legacy = oldRecent.SingleOrDefault(record => record.Id == "legacy");
            Check(checks, "legacy schema without name/source retains title fallback",
                legacy is { Name: null, Title: "Legacy desktop title", DisplayName: "Legacy desktop title" },
                legacy is null ? "legacy row was not returned" : "legacy title fallback differed");
            var oldSingle = StateDatabase.TryReadThread(oldDb, "legacy");
            Check(checks, "legacy single-thread lookup remains compatible",
                oldSingle is { Name: null, Title: "Legacy desktop title", DisplayName: "Legacy desktop title" },
                oldSingle is null ? "legacy thread lookup returned no row" : "legacy single-thread projection differed");
        }
        catch (Exception exception)
        {
            checks.Add(new StateDatabaseNamingCheck("temporary state database fixture", false,
                $"{exception.GetType().Name}: {exception.Message}"));
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch
            {
                checks.Add(new StateDatabaseNamingCheck("temporary fixture cleanup", false, "temporary directory could not be removed"));
            }
        }

        return checks;
    }

    private static string CreateRollout(string root, string filename)
    {
        var path = Path.Combine(root, filename);
        File.WriteAllText(path, "{}");
        return path;
    }

    private static void CreateDatabase(string path, string sql)
    {
        var pathPointer = Marshal.StringToCoTaskMemUTF8(path);
        var sqlPointer = Marshal.StringToCoTaskMemUTF8(sql);
        IntPtr database = IntPtr.Zero;
        try
        {
            if (sqlite3_open_v2(pathPointer, out database, SqliteOpenReadWrite | SqliteOpenCreate, IntPtr.Zero) != SqliteOk)
            {
                throw new InvalidOperationException("Could not create temporary SQLite fixture.");
            }

            if (sqlite3_exec(database, sqlPointer, IntPtr.Zero, IntPtr.Zero, out var errorPointer) != SqliteOk)
            {
                var error = errorPointer == IntPtr.Zero ? "SQLite fixture SQL failed." : Marshal.PtrToStringUTF8(errorPointer);
                if (errorPointer != IntPtr.Zero)
                {
                    sqlite3_free(errorPointer);
                }

                throw new InvalidOperationException(error);
            }
        }
        finally
        {
            if (database != IntPtr.Zero)
            {
                _ = sqlite3_close_v2(database);
            }

            Marshal.FreeCoTaskMem(pathPointer);
            Marshal.FreeCoTaskMem(sqlPointer);
        }
    }

    private static string EscapeSql(string value) => value.Replace("'", "''", StringComparison.Ordinal);

    private static void Check(List<StateDatabaseNamingCheck> checks, string name, bool passed, string failureDetail) =>
        checks.Add(new StateDatabaseNamingCheck(name, passed, passed ? "" : failureDetail));

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int sqlite3_open_v2(IntPtr filename, out IntPtr database, int flags, IntPtr vfs);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int sqlite3_exec(IntPtr database, IntPtr sql, IntPtr callback, IntPtr argument, out IntPtr errorMessage);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern void sqlite3_free(IntPtr pointer);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int sqlite3_close_v2(IntPtr database);
}
