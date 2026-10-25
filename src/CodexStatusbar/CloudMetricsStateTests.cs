using System.Text.Json;

namespace CodexStatusbar;

internal sealed record CloudMetricsStateCheck(string Name, bool Passed, string Detail);

internal static class CloudMetricsStateTests
{
    public static IReadOnlyList<CloudMetricsStateCheck> Evaluate()
    {
        var checks = new List<CloudMetricsStateCheck>();
        try
        {
            var state = new CloudMetricsState();
            Check(checks, "durable snapshots keep independent conversation state", () =>
            {
                Process(state, Snapshot("id-a", 4, "A", input: 100, cached: 40, output: 20));
                Process(state, Snapshot("id-b", 9, "B", input: 200, cached: 30, output: 5));
                var a = state.GetSnapshot("id-a");
                var b = state.GetSnapshot("id-b");
                return a?.TotalTokens == 120 && a.CachedInputTokens == 40 && a.Title == "A"
                    && b?.TotalTokens == 205 && b.CachedInputTokens == 30 && b.Title == "B"
                    && state.GetThreads().Count == 2
                    && state.GetThreads().All(thread => thread.HostId == "durable" && thread.RolloutPath is null);
            });

            Check(checks, "cloud snapshot preserves official cache counters and has no derived speed", () =>
            {
                var snapshot = state.GetSnapshot("id-a")!;
                var sameRevision = Snapshot("id-a", 5, "A", input: 100, cached: 40, output: 20);
                Process(state, sameRevision);
                var unchanged = state.GetSnapshot("id-a");
                return snapshot.CachedInputTokens == 40
                    && snapshot.InputTokens == 100
                    && snapshot.TotalTokens == 120
                    && snapshot.Tps is null && snapshot.LastTurnTps is null && snapshot.TtftMs is null
                    && snapshot.TpsState == "unavailable"
                    && snapshot.Source == "cloud-ipc" && snapshot.Carrier == "cloud-ipc"
                    && ReferenceEquals(snapshot, unchanged);
            });

            Check(checks, "missing and invalid usage never fabricate zero counters", () =>
            {
                var missing = JsonDocument.Parse("""
                    {"hostId":"durable","conversationId":"missing","change":{"type":"snapshot","revision":1,"conversationState":{"title":"missing","latestTokenUsageInfo":{"total":{"inputTokens":0}}}}}
                    """);
                using (missing)
                {
                    state.Process(missing.RootElement);
                    var invalid = Snapshot("invalid", 1, "bad", input: 8, cached: 9, output: 2);
                    using (invalid) state.Process(invalid.RootElement);
                }
                return state.GetSnapshot("missing") is null && state.NeedsResync("missing")
                    && state.GetSnapshot("invalid") is null && state.NeedsResync("invalid");
            });

            Check(checks, "embedded conversation identity cannot cross-bind a snapshot", () =>
            {
                using var mismatch = JsonDocument.Parse("""
                    {"hostId":"durable","conversationId":"expected","change":{"type":"snapshot","revision":1,"conversationState":{"id":"different","latestTokenUsageInfo":{"last":{"inputTokens":0,"cachedInputTokens":0,"outputTokens":0,"totalTokens":0,"reasoningOutputTokens":0},"total":{"inputTokens":0,"cachedInputTokens":0,"outputTokens":0,"totalTokens":0,"reasoningOutputTokens":0}}}}}
                    """);
                state.Process(mismatch.RootElement);
                return state.GetSnapshot("expected") is null && state.NeedsResync("expected");
            });

            Check(checks, "revision-ordered local patches preserve untouched metrics", () =>
            {
                Process(state, Snapshot("patch", 10, "patch", input: 100, cached: 25, output: 40));
                using var patch = JsonDocument.Parse("""
                    {"hostId":"durable","conversationId":"patch","change":{"type":"patches","baseRevision":10,"revision":11,"patches":[{"op":"replace","path":["latestTokenUsageInfo","total","cachedInputTokens"],"value":30}]}}
                    """);
                var accepted = state.Process(patch.RootElement);
                var updated = state.GetSnapshot("patch");
                if (!accepted || updated?.InputTokens != 100 || updated.OutputTokens != 40
                    || updated.CachedInputTokens != 30 || updated.TotalTokens != 140)
                    return false;
                using var history = JsonDocument.Parse("""
                    {"hostId":"durable","conversationId":"patch","change":{"type":"patches","baseRevision":11,"revision":12,"patches":[{"op":"add","path":["turnHistory","history","entitiesByKey","turn:abc","items",1522]}]}}
                    """);
                var acceptedHistory = state.Process(history.RootElement);
                return acceptedHistory && !state.NeedsResync("patch")
                    && updated?.InputTokens == 100 && updated.OutputTokens == 40
                    && updated.CachedInputTokens == 30 && updated.TotalTokens == 140
                    && ReferenceEquals(updated, state.GetSnapshot("patch"));
            });

            Check(checks, "revision gaps invalidate only the affected snapshot", () =>
            {
                using var gap = JsonDocument.Parse("""
                    {"hostId":"durable","conversationId":"patch","change":{"type":"patches","baseRevision":13,"revision":14,"patches":[]}}
                    """);
                state.Process(gap.RootElement);
                return state.GetSnapshot("patch") is null && state.NeedsResync("patch")
                    && state.GetSnapshot("id-b")?.TotalTokens == 205;
            });

            Check(checks, "JSON pointer root replacement refreshes the same session", () =>
            {
                Process(state, Snapshot("pointer", 1, "pointer", input: 12, cached: 3, output: 4));
                using var patch = JsonDocument.Parse("""
                    {"hostId":"durable","conversationId":"pointer","change":{"type":"patches","baseRevision":1,"revision":2,"patches":[{"op":"replace","path":"/latestTokenUsageInfo","value":{"last":{"inputTokens":5,"cachedInputTokens":1,"outputTokens":2,"totalTokens":7,"reasoningOutputTokens":0},"total":{"inputTokens":14,"cachedInputTokens":4,"outputTokens":6,"totalTokens":20,"reasoningOutputTokens":2}}}]}}
                    """);
                state.Process(patch.RootElement);
                var snapshot = state.GetSnapshot("pointer");
                return snapshot?.InputTokens == 14 && snapshot.CachedInputTokens == 4
                    && snapshot.OutputTokens == 6 && snapshot.TotalTokens == 20
                    && snapshot.ReasoningOutputTokens == 2;
            });

            Check(checks, "disconnect clears cloud snapshots and catalog", () =>
            {
                state.Clear();
                return state.GetSnapshot("id-a") is null && state.GetThreads().Count == 0
                    && state.NeedsResync("id-a");
            });
        }
        catch (Exception exception)
        {
            checks.Add(new CloudMetricsStateCheck(
                "cloud metrics state checks complete", false,
                exception.GetType().Name + ": " + exception.Message));
        }
        return checks;
    }

    private static JsonDocument Snapshot(
        string id, long revision, string title, long input, long cached, long output)
    {
        var last = new
        {
            inputTokens = input,
            cachedInputTokens = cached,
            outputTokens = output,
            totalTokens = input + output,
            reasoningOutputTokens = 1
        };
        var total = new
        {
            inputTokens = input,
            cachedInputTokens = cached,
            outputTokens = output,
            totalTokens = input + output,
            reasoningOutputTokens = 2
        };
        return JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            hostId = "durable",
            conversationId = id,
            change = new
            {
                type = "snapshot",
                revision,
                conversationState = new
                {
                    title,
                    latestTokenUsageInfo = new { last, total }
                }
            }
        }));
    }

    private static void Process(CloudMetricsState state, JsonDocument document)
    {
        using (document) state.Process(document.RootElement);
    }

    private static void Check(
        ICollection<CloudMetricsStateCheck> checks,
        string name,
        Func<bool> assertion)
    {
        var passed = assertion();
        checks.Add(new CloudMetricsStateCheck(name, passed, passed ? string.Empty : "Observed state did not match the expected durable IPC behavior."));
    }
}
