using System.Text.Json;

namespace CodexStatusbar;

/// <summary>In-memory, transcript-free metrics and thread catalog from durable Codex IPC.</summary>
internal sealed class CloudMetricsState
{
    private sealed record Usage(long Input, long CachedInput, long Output, long Total, long Reasoning)
    {
        public bool IsValid => Input >= 0 && CachedInput >= 0 && Output >= 0 && Total >= 0 && Reasoning >= 0
            && CachedInput <= Input && Input <= long.MaxValue - Output && Total == Input + Output;
    }

    private sealed class Session
    {
        public long Revision;
        public bool NeedsResync = true;
        public TokenSnapshot? Snapshot;
        public Usage? Usage;
        public string? Title;
        public string? Name;
        public long ContextWindow;
        public CloudProseTps Prose { get; } = new();
    }

    private readonly object _sync = new();
    private readonly Dictionary<string, Session> _sessions = new(StringComparer.Ordinal);

    /// <summary>Processes one decoded durable-host IPC params object. Invalid data never becomes zero usage.</summary>
    public bool Process(JsonElement parameters)
    {
        if (parameters.ValueKind != JsonValueKind.Object
            || !TryString(parameters, "hostId", out var hostId)
            || !string.Equals(hostId, "durable", StringComparison.Ordinal)
            || !TryString(parameters, "conversationId", out var id)
            || string.IsNullOrWhiteSpace(id)
            || !TryProperty(parameters, "change", out var change)
            || change.ValueKind != JsonValueKind.Object
            || !TryString(change, "type", out var type)
            || !TryInt64(change, "revision", out var revision)
            || revision < 0)
        {
            return false;
        }

        lock (_sync)
        {
            if (string.Equals(type, "snapshot", StringComparison.Ordinal))
                return ProcessSnapshot(id, revision, change);
            if (string.Equals(type, "patches", StringComparison.Ordinal))
                return ProcessPatches(id, revision, change);
            return false;
        }
    }

    public TokenSnapshot? GetSnapshot(string id)
    {
        lock (_sync)
            return _sessions.TryGetValue(id, out var session) && !session.NeedsResync
                ? session.Snapshot
                : null;
    }

    public IReadOnlyList<StateThreadRecord> GetThreads()
    {
        lock (_sync)
        {
            return _sessions
                .Where(pair => pair.Value.Title is not null || pair.Value.Name is not null)
                .Select(pair => new StateThreadRecord(
                    pair.Key, pair.Value.Title, null,
                    pair.Value.Usage?.Total ?? 0, 0, pair.Value.Name, HostId: "durable"))
                .ToArray();
        }
    }

    public bool NeedsResync(string id)
    {
        lock (_sync)
            return !_sessions.TryGetValue(id, out var session) || session.NeedsResync;
    }

    /// <summary>Clears all durable state on IPC disconnect; no conversation data crosses connections.</summary>
    public void Clear()
    {
        lock (_sync) _sessions.Clear();
    }

    private bool ProcessSnapshot(string id, long revision, JsonElement change)
    {
        if (_sessions.TryGetValue(id, out var previous) && revision < previous.Revision)
            return false;
        if (!TryProperty(change, "conversationState", out var state)
            || state.ValueKind != JsonValueKind.Object
            || !TryProperty(state, "latestTokenUsageInfo", out var usageInfo))
        {
            Invalidate(id);
            return false;
        }

        Usage? cumulative = null;
        if (usageInfo.ValueKind != JsonValueKind.Null)
        {
            if (!TryReadUsage(usageInfo, out _, out var parsedUsage))
            {
                Invalidate(id);
                return false;
            }
            cumulative = parsedUsage;
        }

        if (TryProperty(state, "id", out var embeddedId)
            && (embeddedId.ValueKind != JsonValueKind.String
                || !string.Equals(embeddedId.GetString(), id, StringComparison.Ordinal)))
        {
            Invalidate(id);
            return false;
        }

        var title = OptionalString(state, "title");
        var name = OptionalString(state, "name");
        var contextWindow = OptionalNonNegativeInt64(usageInfo, "modelContextWindow") ?? 0;
        var session = previous ?? new Session();
        var duplicate = previous is not null && !previous.NeedsResync
            && previous.Revision == revision && previous.Usage == cumulative;
        var unchangedUsage = previous is not null && !previous.NeedsResync && previous.Usage == cumulative;
        session.Title = title;
        session.Name = name;
        session.ContextWindow = contextWindow;
        session.Revision = revision;
        session.NeedsResync = false;
        session.Usage = cumulative;
        if (!duplicate && unchangedUsage)
            session.Prose.ReconcileSnapshot(state);
        else if (!duplicate)
            session.Prose.Initialize(cumulative?.Output ?? 0, cumulative?.Reasoning ?? 0, cumulative is not null);
        session.Snapshot = cumulative is null ? null : CreateOrReuseSnapshot(id, session, cumulative);
        _sessions[id] = session;
        return true;
    }

    private bool ProcessPatches(string id, long revision, JsonElement change)
    {
        if (!_sessions.TryGetValue(id, out var session)
            || session.NeedsResync
            || revision != session.Revision + 1
            || !TryInt64(change, "baseRevision", out var baseRevision)
            || baseRevision != session.Revision
            || !TryProperty(change, "patches", out var patches)
            || patches.ValueKind != JsonValueKind.Array)
        {
            Invalidate(id);
            return false;
        }

        var usage = session.Usage;
        var title = session.Title;
        var name = session.Name;
        var contextWindow = session.ContextWindow;
        foreach (var patch in patches.EnumerateArray())
        {
            if (!TryString(patch, "op", out var op)
                || !TryProperty(patch, "path", out var pathElement)
                || !TryReadPath(pathElement, out var path))
            {
                Invalidate(id);
                return false;
            }

            var isUsagePath = path.Count > 0 && path[0] == "latestTokenUsageInfo";
            var isMetadataPath = path.Count == 1
                && path[0] is "title" or "name" or "modelContextWindow";
            if (!string.Equals(op, "replace", StringComparison.Ordinal))
            {
                if (isUsagePath || isMetadataPath)
                {
                    Invalidate(id);
                    return false;
                }
                continue;
            }

            if (!TryProperty(patch, "value", out var value))
            {
                if (isUsagePath || isMetadataPath)
                {
                    Invalidate(id);
                    return false;
                }
                continue;
            }

            if (path.Count == 1 && path[0] == "latestTokenUsageInfo")
            {
                if (!TryReadUsage(value, out _, out usage))
                {
                    Invalidate(id);
                    return false;
                }
                contextWindow = OptionalNonNegativeInt64(value, "modelContextWindow") ?? contextWindow;
            }
            else if (path.Count == 2 && path[0] == "latestTokenUsageInfo"
                && path[1] == "modelContextWindow")
            {
                if (!TryNonNegativeInt64(value, out contextWindow))
                {
                    Invalidate(id);
                    return false;
                }
            }
            else if (path.Count == 1 && path[0] is "title" or "name")
            {
                if (value.ValueKind != JsonValueKind.String)
                {
                    Invalidate(id);
                    return false;
                }
                if (path[0] == "title") title = value.GetString();
                else name = value.GetString();
            }
            else if (path.Count == 1 && path[0] == "modelContextWindow")
            {
                if (!TryNonNegativeInt64(value, out contextWindow))
                {
                    Invalidate(id);
                    return false;
                }
            }
            else if (path.Count == 3 && path[0] == "latestTokenUsageInfo"
                && path[1] == "total" && usage is not null)
            {
                if (!TryNonNegativeInt64(value, out var count))
                {
                    Invalidate(id);
                    return false;
                }
                usage = path[2] switch
                {
                    "inputTokens" => usage with { Input = count },
                    "cachedInputTokens" => usage with { CachedInput = count },
                    "outputTokens" => usage with { Output = count },
                    "totalTokens" => usage with { Total = count },
                    "reasoningOutputTokens" => usage with { Reasoning = count },
                    _ => usage
                };
            }
            else if (path.Count == 3 && path[0] == "latestTokenUsageInfo"
                && path[1] == "last")
            {
                // Last-turn subfields are validated, but deliberately do not participate in TPS.
                if (!TryNonNegativeInt64(value, out _))
                {
                    Invalidate(id);
                    return false;
                }
            }
            // Unrelated conversation-state patches advance revision without retaining their payload.
        }

        if (usage is not null && !usage.IsValid)
        {
            Invalidate(id);
            return false;
        }

        session.Revision = revision;
        session.Title = title;
        session.Name = name;
        session.ContextWindow = contextWindow;
        session.Usage = usage;
        session.Prose.Process(patches, usage?.Output ?? 0, usage?.Reasoning ?? 0);
        session.Snapshot = usage is null ? null : CreateOrReuseSnapshot(id, session, usage);
        session.NeedsResync = false;
        return true;
    }

    private static TokenSnapshot CreateOrReuseSnapshot(string id, Session session, Usage usage)
    {
        var old = session.Snapshot;
        if (old is not null
            && old.InputTokens == usage.Input
            && old.CachedInputTokens == usage.CachedInput
            && old.OutputTokens == usage.Output
            && old.TotalTokens == usage.Total
            && old.ReasoningOutputTokens == usage.Reasoning
            && old.ProseTps == session.Prose.Rate
            && old.ProseMessageId == session.Prose.MessageId
            && old.Title == (session.Title ?? string.Empty)
            && old.ContextWindowTokens == session.ContextWindow)
            return old;

        return new TokenSnapshot(
            id, string.Empty, usage.Total, usage.Input, usage.CachedInput, usage.Output,
            usage.Reasoning, 0, session.ContextWindow, DateTime.UtcNow,
            Title: session.Title ?? session.Name ?? string.Empty,
            Tps: null, LastTurnTps: null, TtftMs: null,
            Source: "cloud-ipc", TpsState: "unavailable", Carrier: "cloud-ipc",
            ProseTps: session.Prose.Rate, ProseOutputTokens: session.Prose.Tokens,
            ProseElapsedMs: session.Prose.ElapsedMs, ProseMessageId: session.Prose.MessageId);
    }

    private void Invalidate(string id)
    {
        if (!_sessions.TryGetValue(id, out var session))
            _sessions[id] = session = new Session();
        session.Snapshot = null;
        session.NeedsResync = true;
    }

    private static bool TryReadUsage(JsonElement info, out Usage last, out Usage total)
    {
        last = total = null!;
        return info.ValueKind == JsonValueKind.Object
            && TryProperty(info, "last", out var lastElement)
            && TryReadUsageObject(lastElement, out last)
            && TryProperty(info, "total", out var totalElement)
            && TryReadUsageObject(totalElement, out total);
    }

    private static bool TryReadUsageObject(JsonElement element, out Usage usage)
    {
        usage = null!;
        if (element.ValueKind != JsonValueKind.Object
            || !TryInt64(element, "inputTokens", out var input)
            || !TryInt64(element, "cachedInputTokens", out var cached)
            || !TryInt64(element, "outputTokens", out var output)
            || !TryInt64(element, "totalTokens", out var total)
            || !TryInt64(element, "reasoningOutputTokens", out var reasoning))
            return false;
        var candidate = new Usage(input, cached, output, total, reasoning);
        if (!candidate.IsValid) return false;
        usage = candidate;
        return true;
    }

    private static bool TryReadPath(JsonElement element, out List<string> path)
    {
        path = [];
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var segment in element.EnumerateArray())
            {
                if (segment.ValueKind == JsonValueKind.String)
                    path.Add(segment.GetString() ?? string.Empty);
                else if (segment.ValueKind == JsonValueKind.Number && segment.TryGetInt64(out var index))
                    path.Add(index.ToString(System.Globalization.CultureInfo.InvariantCulture));
                else
                    return false;
            }
            return true;
        }
        if (element.ValueKind != JsonValueKind.String) return false;
        var text = element.GetString() ?? string.Empty;
        if (text.Length == 0) return true;
        if (text[0] == '/') text = text[1..];
        path = text.Split('/').Select(segment => segment.Replace("~1", "/").Replace("~0", "~")).ToList();
        return true;
    }

    private static string? OptionalString(JsonElement element, string name) =>
        TryProperty(element, name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static long? OptionalNonNegativeInt64(JsonElement element, string name) =>
        TryProperty(element, name, out var value) && TryNonNegativeInt64(value, out var number)
            ? number
            : null;

    private static bool TryProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }
        value = default;
        return false;
    }

    private static bool TryString(JsonElement element, string name, out string value)
    {
        value = string.Empty;
        if (!TryProperty(element, name, out var property) || property.ValueKind != JsonValueKind.String)
            return false;
        value = property.GetString() ?? string.Empty;
        return true;
    }

    private static bool TryInt64(JsonElement element, string name, out long value)
    {
        value = 0;
        return TryProperty(element, name, out var property)
            && TryNonNegativeInt64(property, out value);
    }

    private static bool TryNonNegativeInt64(JsonElement element, out long value)
    {
        value = 0;
        return element.ValueKind == JsonValueKind.Number
            && element.TryGetInt64(out value)
            && value >= 0;
    }
}
