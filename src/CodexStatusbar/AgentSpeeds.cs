using System.Runtime.InteropServices;
using System.Text.Json;

namespace CodexStatusbar;

internal sealed record AgentThreadRecord(string Id, string ParentId, string Path, string? Model, string? Name = null);
internal sealed record AgentThreadSpeed(string ThreadId, string Name, string Model, double? Tps,
    bool Held, bool Streaming, string State, DateTime? StartedUtc = null, LocalSpeedSample? Sample = null,
    LocalSpeedSample? RecentSample = null);

internal static partial class StateDatabase
{
    // Independent from the user-conversation catalog: child routes must never become root bindings.
    internal static IReadOnlyList<AgentThreadRecord>? TryReadAgentThreads(string path)
    {
        if (!File.Exists(path)) return null;
        IntPtr database = IntPtr.Zero, statement = IntPtr.Zero, file = IntPtr.Zero, sql = IntPtr.Zero;
        try
        {
            file = Marshal.StringToCoTaskMemUTF8(path);
            if (sqlite3_open_v2(file, out database, SqliteOpenReadOnly, IntPtr.Zero) != SqliteOk) return null;
            var columns = ReadThreadColumnNames(database);
            if (!columns.Contains("source")) return null;
            sql = Marshal.StringToCoTaskMemUTF8("SELECT id, source, rollout_path, "
                + (columns.Contains("model") ? "model" : "NULL")
                + ", " + (columns.Contains("name") ? "name" : "NULL")
                + ", " + (columns.Contains("agent_path") ? "agent_path" : "NULL")
                + ", " + (columns.Contains("agent_nickname") ? "agent_nickname" : "NULL")
                + " FROM threads WHERE source LIKE '%subagent%'");
            if (sqlite3_prepare_v2(database, sql, -1, out statement, IntPtr.Zero) != SqliteOk) return null;
            var result = new List<AgentThreadRecord>();
            int code;
            while ((code = sqlite3_step(statement)) == SqliteRow)
            {
                var parent = ReadParentId(ReadText(statement, 1));
                if (parent is not null && ReadText(statement, 0) is { } id && ReadText(statement, 2) is { } rollout)
                    result.Add(new(id, parent, rollout, ReadText(statement, 3), ReadAgentName(ReadText(statement, 1),
                        ReadText(statement,4),ReadText(statement,5),ReadText(statement,6))));
            }
            return code == SqliteDone ? result : null;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException
            or BadImageFormatException or AccessViolationException) { return null; }
        finally
        {
            if (statement != IntPtr.Zero) _ = sqlite3_finalize(statement);
            if (database != IntPtr.Zero) _ = sqlite3_close_v2(database);
            FreeString(file); FreeString(sql);
        }
    }

    internal static string? ReadParentId(string? source)
    {
        try
        {
            using var json = JsonDocument.Parse(source ?? "null");
            return json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty("subagent", out var sub)
                && sub.ValueKind == JsonValueKind.Object && sub.TryGetProperty("thread_spawn", out var spawn)
                && spawn.ValueKind == JsonValueKind.Object && spawn.TryGetProperty("parent_thread_id", out var parent)
                && parent.ValueKind == JsonValueKind.String ? parent.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    internal static string? ReadAgentName(string? source,string? explicitName=null,string? path=null,string? nickname=null)
    {
        try
        {
            using var json = JsonDocument.Parse(source ?? "null");
            if(json.RootElement.ValueKind==JsonValueKind.Object
                &&json.RootElement.TryGetProperty("subagent",out var sub)&&sub.ValueKind==JsonValueKind.Object
                &&sub.TryGetProperty("thread_spawn",out var spawn)&&spawn.ValueKind==JsonValueKind.Object)
            {
                if(string.IsNullOrWhiteSpace(path)&&spawn.TryGetProperty("agent_path",out var p)&&p.ValueKind==JsonValueKind.String)path=p.GetString();
                if(string.IsNullOrWhiteSpace(nickname)&&spawn.TryGetProperty("agent_nickname",out var n)&&n.ValueKind==JsonValueKind.String)nickname=n.GetString();
            }
        }
        catch (JsonException) { }
        static string? Label(string? name)
        {
            var value=name?.Trim();if(value?.StartsWith('@')==true)value=value[1..];
            return string.IsNullOrWhiteSpace(value)?null:value;
        }
        // Desktop labels path-based agents with the final non-root task component, humanized.
        var component=path?.Split('/').Select(s=>s.Trim()).LastOrDefault(s=>s.Length>0&&s!="root");
        if(component is not null)
        {
            component=System.Text.RegularExpressions.Regex.Replace(component,"[_-]+"," ");
            component=System.Text.RegularExpressions.Regex.Replace(component,"\\s+"," ").Trim().ToLowerInvariant();
            if(component.Length>0)component=char.ToUpperInvariant(component[0])+component[1..];
        }
        return Label(explicitName)??Label(component)??Label(nickname);
    }
}

/// <summary>Polls only descendants of the bound root. Called exclusively from its background poll.</summary>
internal sealed class AgentSpeedMonitor
{
    private readonly Func<IReadOnlyList<AgentThreadRecord>?> _catalogReader;
    private IReadOnlyList<AgentThreadRecord>? _catalog;
    private readonly Dictionary<string, RolloutReader> _readers = new(StringComparer.Ordinal);
    private long _lastCatalogRead = -2000;
    private long _lastSample = -1000;
    private string? _rootId;
    private DateTime? _rootTurn;
    private string? _rootTurnId;
    private TokenSnapshot? _input, _output;
    private IReadOnlyList<AgentThreadSpeed>? _groups;

    internal AgentSpeedMonitor(string sessionsRoot, Func<IReadOnlyList<AgentThreadRecord>?>? catalogReader = null)
        => _catalogReader = catalogReader ?? (() => StateDatabase.TryReadAgentThreads(
            StateDatabase.ResolvePathForSessionsRoot(sessionsRoot)));

    internal TokenSnapshot Apply(TokenSnapshot snapshot)
    {
        if (snapshot.Source is "unbound" or "cloud-ipc") return snapshot; // No invented local/cloud linkage.
        if (_rootId != snapshot.ThreadId || _rootTurn != snapshot.TurnStartedUtc || _rootTurnId != snapshot.TurnId)
        {
            _readers.Clear(); _rootId = snapshot.ThreadId; _rootTurn = snapshot.TurnStartedUtc;
            _rootTurnId = snapshot.TurnId;
            _input = null; _lastCatalogRead = -2000; _lastSample = -1000;
        }
        if (Environment.TickCount64 - _lastCatalogRead >= 2000)
        {
            _lastCatalogRead = Environment.TickCount64;
            _catalog = _catalogReader();
        }
        var sampleDue = Environment.TickCount64 - _lastSample >= 1000;
        IReadOnlyList<AgentThreadSpeed>? groups = sampleDue ? null : _groups;
        if (sampleDue && _catalog is not null && (snapshot.TurnStartedUtc is not null || snapshot.TurnId is not null))
        {
            _lastSample = Environment.TickCount64;
            var selected = Descendants(snapshot.ThreadId, _catalog);
            var live = selected.Select(record => record.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var id in _readers.Keys.Where(id => !live.Contains(id)).ToArray()) _readers.Remove(id);
            var samples = new List<AgentThreadSpeed>();
            foreach (var record in selected)
            {
                try
                {
                    // NTFS may retain creation-time LastWriteTime while Codex holds its log
                    // open. Scope by parsed task_started records, never by file timestamps.
                    if (!_readers.TryGetValue(record.Id, out var reader) || reader.Path != record.Path)
                    {
                        reader = new RolloutReader(record.Path); reader.Initialize(); _readers[record.Id] = reader;
                    }
                    else if (reader.TryUpdate() == RolloutUpdateResult.NeedsReinitialize) reader.Initialize();
                    if (reader.HeadIdentity != record.Id) continue;
                    var childStart = reader.State.CurrentTurnStartedUtc;
                    if (reader.State.ResponseSpeeds.RootTurnId is { } rootTurn && snapshot.TurnId is { } parentTurn)
                    { if (rootTurn != parentTurn) continue; }
                    else if (snapshot.TurnStartedUtc is { } start)
                    { if (childStart is not null && childStart < start) continue; }
                    else continue; // No exact linkage or observed start; never guess current-turn scope.
                    samples.Add(Describe(record, reader.State));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            groups = samples.OrderBy(s => s.StartedUtc).ThenBy(s => s.ThreadId, StringComparer.Ordinal).ToArray();
        }
        if (ReferenceEquals(snapshot, _input) && (groups is null && _groups is null
            || groups is not null && _groups is not null && groups.SequenceEqual(_groups))) return _output!;
        _input = snapshot; _groups = groups;
        return _output = snapshot with { AgentSpeeds = groups };
    }

    internal static IReadOnlyList<AgentThreadRecord> Descendants(string root, IReadOnlyList<AgentThreadRecord> catalog)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal) { root };
        var result = new List<AgentThreadRecord>();
        bool changed;
        do
        {
            changed = false;
            foreach (var record in catalog)
                if (ids.Contains(record.ParentId) && ids.Add(record.Id)) { result.Add(record); changed = true; }
        } while (changed);
        return result;
    }

    internal static AgentThreadSpeed Describe(AgentThreadRecord record, RolloutStreamState state)
    {
        var tracker = state.Tps;
        var ready = state.CurrentTurnStartedUtc is not null || state.ResponseSpeeds.SawModernUsage;
        var status = !ready ? "等待数据" : tracker.Streaming ? "运行中" : "已结束";
        if (state.DisplayTps is null && tracker.TimingUnavailableReason is not null) status += " · 计时不足";
        return new(record.Id, CleanName(record.Name, record.Id), state.Model ?? record.Model ?? "未知模型",
            ready ? state.DisplayTps : null, ready && state.DisplayTpsHeld, ready && tracker.Streaming,
            status, state.CurrentTurnStartedUtc, state.ResponseSpeeds.Sample, state.ResponseSpeeds.RecentSample);
    }

    internal static string CleanName(string? name, string id)
    {
        var clean = string.Concat((name ?? "").Where(c => !char.IsControl(c))).Trim();
        return string.IsNullOrEmpty(clean) ? "代理 " + id[^Math.Min(6, id.Length)..] : clean;
    }

    internal static int PrimaryIndex(IReadOnlyList<AgentThreadSpeed> agents)
    {
        for (var i = 0; i < agents.Count; i++) if (agents[i].Streaming) return i;
        return agents.Count > 0 ? 0 : -1;
    }

    internal static bool IsEnded(AgentThreadSpeed agent)=>!agent.Streaming
        && (agent.State.StartsWith("已结束",StringComparison.Ordinal)
            || agent.State.StartsWith("已完成",StringComparison.Ordinal)
            || agent.State.StartsWith("已中止",StringComparison.Ordinal));
    internal static IReadOnlyList<AgentThreadSpeed> DisplayOrder(IReadOnlyList<AgentThreadSpeed> agents)=>
        agents.OrderByDescending(a=>a.Streaming).ToArray(); // Stable within each state; identity is always ThreadId.

    internal static string ModelLabel(string? model, bool compact = false)
    {
        if (string.IsNullOrWhiteSpace(model)) return "TPS";
        var label = model.Replace("gpt-", "", StringComparison.OrdinalIgnoreCase);
        if (compact)
            label = label.Split('-')[^1] switch { "luna" => "Luna", "sol" => "Sol", "astra" => "Astra", var other => other };
        return label.Length > 24 ? label[..24] : label;
    }
}
