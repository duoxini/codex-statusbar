using System.Text.Json;

namespace CodexStatusbar;

/// <summary>Pairs one prose-only response with its usage boundary. Retains no message text.</summary>
internal sealed class CloudProseTps
{
    private long _output;
    private long _reasoning;
    private bool _hasBaseline;
    private string? _liveTurnKey;
    private bool _tainted = true; // A snapshot can arrive halfway through a model response.
    private readonly HashSet<string> _messages = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _starts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _ends = new(StringComparer.Ordinal);

    internal double? Rate { get; private set; }
    internal long Tokens { get; private set; }
    internal long ElapsedMs { get; private set; }
    internal string? MessageId { get; private set; }

    internal void Initialize(long output, long reasoning, bool hasBaseline = true)
    {
        _output = output;
        _reasoning = reasoning;
        _hasBaseline = hasBaseline;
        Rate = null;
        Tokens = ElapsedMs = 0;
        MessageId = null;
        ResetWindow(tainted: true);
    }

    internal void Process(JsonElement patches, long output, long reasoning)
    {
        JsonElement usage = default;
        var usageChanged = false;
        foreach (var patch in patches.EnumerateArray())
        {
            if (!patch.TryGetProperty("path", out var rawPath)) continue;
            var path = Path(rawPath);
            if (path.Length == 0) { _tainted = true; continue; }
            patch.TryGetProperty("value", out var value);
            var op = Text(patch, "op");
            if (path[0] == "latestTokenUsageInfo")
            {
                if (path.Length == 1) { usageChanged = true; usage = value; }
                else if (path.Length > 1 && path[1] is "last" or "total") usageChanged = true;
                continue;
            }
            if (path[0] is not ("turnHistory" or "turns")) continue;
            if (op is not ("add" or "replace")) { _tainted = true; continue; }

            // A newly added, empty live turn is a complete observation boundary.
            // Historical replacements and snapshots cannot establish this boundary.
            if (op == "add" && path.Length == 4 && path[2] == "entitiesByKey"
                && Text(value, "status") == "inProgress"
                && value.TryGetProperty("items", out var initialItems)
                && initialItems.ValueKind == JsonValueKind.Array && initialItems.GetArrayLength() == 0)
            {
                ResetWindow(tainted: false);
                _liveTurnKey = path[3];
                continue;
            }

            var startMap = Array.IndexOf(path, "aeonAssistantMessageStartedAtMsById");
            var endMap = Array.IndexOf(path, "agentMessageCompletedAtMsById");
            if (startMap >= 0 || endMap >= 0)
            {
                var index = startMap >= 0 ? startMap : endMap;
                var map = startMap >= 0 ? _starts : _ends;
                if (path.Length == index + 2 && Number(value, out var stamp))
                    map[path[^1]] = stamp;
                else if (path.Length == index + 1 && value.ValueKind == JsonValueKind.Object)
                {
                    foreach (var entry in value.EnumerateObject())
                        if (Number(entry.Value, out stamp)) map[entry.Name] = stamp;
                }
                else _tainted = true;
                continue;
            }
            var itemIndex = Array.IndexOf(path, "items");
            if (itemIndex >= 0 && path.Length == itemIndex + 2 && value.ValueKind == JsonValueKind.Object)
            {
                var type = Text(value, "type");
                if (type == "agentMessage" && Text(value, "id") is { } id)
                    _messages.Add(id);
                else if (type is not ("reasoning" or "userMessage"))
                    _tainted = true; // Tool/plan/unknown output cannot be charged to prose.
            }
            else if ((itemIndex >= 0 && path.Length <= itemIndex + 1
                || itemIndex < 0 && (path.Length <= 2 || path[2] == "entitiesByKey" && path.Length <= 4))
                && value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                _tainted = true; // Replaced history is not a live response boundary.
        }

        if (!usageChanged) return;
        // Duplicate counters are not a new model-response boundary.
        if (_hasBaseline && output == _output && reasoning == _reasoning) return;
        if (!_tainted && _messages.Count == 1
            && usage.ValueKind == JsonValueKind.Object && usage.TryGetProperty("last", out var last)
            && last.TryGetProperty("outputTokens", out var outValue) && Number(outValue, out var lastOutput)
            && last.TryGetProperty("reasoningOutputTokens", out var reasonValue) && Number(reasonValue, out var lastReasoning)
            && output >= _output && reasoning >= _reasoning
            && (!_hasBaseline || (output - _output == lastOutput && reasoning - _reasoning == lastReasoning))
            && lastOutput <= output && lastReasoning <= reasoning
            && lastOutput > lastReasoning)
        {
            var id = _messages.Single();
            if (_starts.TryGetValue(id, out var start) && _ends.TryGetValue(id, out var end)
                && end > start && end - start <= TpsRules.MaximumItemDurationMs)
            {
                Tokens = lastOutput - lastReasoning;
                ElapsedMs = end - start;
                Rate = Tokens * 1000d / ElapsedMs;
                MessageId = id;
            }
        }
        if (output < _output || reasoning < _reasoning)
        {
            Rate = null;
            Tokens = ElapsedMs = 0;
            MessageId = null;
        }
        _output = output;
        _reasoning = reasoning;
        _hasBaseline = true;
        ResetWindow(tainted: false);
    }

    private void ResetWindow(bool tainted)
    {
        _liveTurnKey = null;
        _tainted = tainted;
        _messages.Clear();
        _starts.Clear();
        _ends.Clear();
    }

    // Called only when a valid snapshot has unchanged cumulative counters.
    // Retain the established live boundary, checking all items for missed tools.
    internal void ReconcileSnapshot(JsonElement state)
    {
        if (_liveTurnKey is null) { ResetWindow(tainted: true); return; }
        if (!state.TryGetProperty("turnHistory", out var history)
            || !history.TryGetProperty("history", out history)
            || !history.TryGetProperty("entitiesByKey", out var entities)
            || !entities.TryGetProperty(_liveTurnKey, out var turn)
            || !turn.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
        { ResetWindow(tainted: true); return; }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items.EnumerateArray())
        {
            var type = Text(item, "type");
            if (type == "agentMessage" && Text(item, "id") is { } id) seen.Add(id);
            else if (type is not ("reasoning" or "userMessage")) _tainted = true;
        }
        if (!_messages.IsSubsetOf(seen)) _tainted = true;
        _messages.UnionWith(seen);
        Merge("aeonAssistantMessageStartedAtMsById", _starts);
        Merge("agentMessageCompletedAtMsById", _ends);
        void Merge(string name, Dictionary<string, long> target)
        {
            if (!turn.TryGetProperty(name, out var map) || map.ValueKind != JsonValueKind.Object) return;
            foreach (var entry in map.EnumerateObject())
                if (Number(entry.Value, out var stamp))
                {
                    if (target.TryGetValue(entry.Name, out var prior) && prior != stamp) _tainted = true;
                    target[entry.Name] = stamp;
                }
        }
    }

    private static string[] Path(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Array => value.EnumerateArray().Select(x => x.ToString()).ToArray(),
        JsonValueKind.String => (value.GetString() ?? "").TrimStart('/').Split('/')
            .Select(x => x.Replace("~1", "/").Replace("~0", "~")).ToArray(),
        _ => []
    };
    private static string? Text(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object
        && value.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;
    private static bool Number(JsonElement value, out long number)
    {
        number = 0;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out number) && number >= 0;
    }
}
