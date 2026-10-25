using System.Text.Json;

namespace CodexStatusbar;

internal static class CloudProseTpsTests
{
    internal static IReadOnlyList<CloudMetricsStateCheck> Evaluate(string? liveFixture = null)
    {
        var checks = new List<CloudMetricsStateCheck>();
        void Check(string name, bool result) => checks.Add(new(name, result, result ? "" : "Prose attribution mismatch"));
        var tracker = new CloudProseTps();
        tracker.Initialize(100, 20);
        Apply(tracker, 120, 25, Message("a", 1000, 2000), Usage(20, 5));
        Check("mid-response snapshot cannot attribute existing output to prose", tracker.Rate is null);
        Apply(tracker, 320, 65, Message("b", 3000, 5000), Usage(200, 40));
        Check("prose rate uses non-reasoning tokens and server message duration",
            tracker.Rate == 80 && tracker.Tokens == 160 && tracker.ElapsedMs == 2000 && tracker.MessageId == "b");
        Apply(tracker, 620, 165, Message("c", 6000, 7000), Item("commandExecution", "tool"), Usage(300, 100));
        Check("mixed prose and tool output retains the last verified prose rate", tracker.Rate == 80 && tracker.MessageId == "b");
        Apply(tracker, 820, 205, Message("d", 8000, 8000), Usage(200, 40));
        Check("zero-duration delivered messages never fabricate a rate", tracker.MessageId == "b");
        Apply(tracker, 1020, 245, Message("e", 9000, 10000), Message("f", 11000, 12000), Usage(200, 40));
        Check("multiple messages in one usage boundary remain ambiguous", tracker.MessageId == "b");
        Apply(tracker, 1320, 285, Message("g", 13000, 14000), Usage(200, 40));
        Check("cumulative delta must equal the single-response usage", tracker.MessageId == "b");
        Apply(tracker, 1320, 285, Message("h", 15000, 17000));
        Apply(tracker, 1320, 285, Usage(200, 40));
        Apply(tracker, 1520, 325, Usage(200, 40));
        Check("duplicate usage preserves the pending completed message", tracker.Rate == 80 && tracker.MessageId == "h");
        tracker.Initialize(1520, 325);
        Check("resync discards the old speed and partial timing", tracker.Rate is null);
        foreach (var hasTool in new[] { false, true })
        {
            tracker.Initialize(100, 20);
            Apply(tracker, 100, 20, new { op = "add", path = new[] { "turnHistory", "history", "entitiesByKey", "turn:test" },
                value = new { status = "inProgress", items = Array.Empty<object>() } }, Message("snapshot", 1000, 3000));
            using var snapshotState = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                turnHistory = new { history = new { entitiesByKey = new Dictionary<string, object>
                {
                    ["turn:test"] = new { items = hasTool
                        ? new[] { new { type = "agentMessage", id = "snapshot" }, new { type = "commandExecution", id = "tool" } }
                        : new[] { new { type = "agentMessage", id = "snapshot" } } }
                } } }
            }));
            tracker.ReconcileSnapshot(snapshotState.RootElement);
            Apply(tracker, 300, 60, Usage(200, 40));
            Check(hasTool ? "snapshot-discovered tool output prevents prose attribution" : "unchanged-usage snapshot preserves live timing",
                hasTool ? tracker.Rate is null : tracker.Rate == 80);
        }

        var snapshot = new TokenSnapshot("cloud", "", 100, 80, 40, 20, 0, 0, 1000, DateTime.UtcNow,
            Source: "cloud-ipc", ProseTps: 80);
        var variants = OverlayPresentationBuilder.BuildCapsuleVariants(snapshot);
        Check("cloud speed variants explicitly label main prose TPS", variants[0].StartsWith("主正文 TPS 80 tok/s")
            && variants[1].StartsWith("主正文 TPS 80 tok/s") && snapshot.Tps is null);
        Check("local speed uses its model output rate", OverlayPresentationBuilder.BuildCapsuleText(
            snapshot with { Source = "rollout", Tps = 120 }).StartsWith("主 TPS 120 tok/s"));
        var state = new CloudMetricsState();
        bool Feed(object change)
        {
            using var json = JsonDocument.Parse(JsonSerializer.Serialize(new { hostId = "durable", conversationId = "integrated", change }));
            return state.Process(json.RootElement);
        }
        object Counts(long output, long reasoning) => new
        {
            inputTokens = 1000, cachedInputTokens = 500, outputTokens = output,
            reasoningOutputTokens = reasoning, totalTokens = 1000 + output
        };
        object FullUsage(long output, long reasoning, long lastOutput, long lastReasoning) => new
        {
            op = "replace", path = new[] { "latestTokenUsageInfo" },
            value = new { total = Counts(output, reasoning), last = Counts(lastOutput, lastReasoning) }
        };
        Feed(new { type = "snapshot", revision = 1, conversationState = new
        {
            title = "integrated", latestTokenUsageInfo = new { last = Counts(100, 20), total = Counts(100, 20) }
        } });
        Feed(new { type = "patches", baseRevision = 1, revision = 2, patches = new[] { FullUsage(120, 25, 20, 5) } });
        Feed(new { type = "patches", baseRevision = 2, revision = 3, patches = Message("live", 2000, 4000) });
        Feed(new { type = "patches", baseRevision = 3, revision = 4, patches = new[] { FullUsage(320, 65, 200, 40) } });
        var live = state.GetSnapshot("integrated");
        Check("revisioned cloud state publishes prose separately from full model TPS",
            live?.ProseTps == 80 && live.ProseMessageId == "live" && live.Tps is null && live.ProseOutputTokens == 160);
        Feed(new { type = "snapshot", revision = 4, conversationState = new
        {
            title = "integrated", latestTokenUsageInfo = new { last = Counts(200, 40), total = Counts(320, 65) }
        } });
        Check("identical revision snapshots retain verified prose", state.GetSnapshot("integrated")?.ProseTps == 80);
        Feed(new { type = "patches", baseRevision = 5, revision = 6, patches = Array.Empty<object>() });
        Check("cloud revision gaps hide the prose reading with the invalid snapshot", state.GetSnapshot("integrated") is null);
        if (liveFixture is not null)
        {
            using var capture = JsonDocument.Parse(File.ReadAllText(liveFixture));
            var replay = new CloudMetricsState();
            using var initial = JsonDocument.Parse("""
                {"hostId":"durable","conversationId":"replay","change":{"type":"snapshot","revision":2,"conversationState":{"title":"replay","latestTokenUsageInfo":null}}}
                """);
            replay.Process(initial.RootElement);
            Check("null cloud usage waits for live counters without resync or fabricated totals",
                !replay.NeedsResync("replay") && replay.GetSnapshot("replay") is null);
            var timeline = capture.RootElement.GetProperty("timeline").EnumerateArray().ToArray();
            for (var revision = 3; revision <= 104; revision++)
            {
                var batch = timeline.Where(x => x.GetProperty("revision").GetInt32() == revision)
                    .Select(x => new { op = x.GetProperty("op").GetString(), path = x.GetProperty("path"),
                        value = x.TryGetProperty("structure", out var v) ? v : JsonSerializer.SerializeToElement((object?)null) }).ToArray();
                var recordedSnapshot = capture.RootElement.GetProperty("snapshots").EnumerateArray()
                    .FirstOrDefault(x => x.GetProperty("revision").GetInt32() == revision);
                if (recordedSnapshot.ValueKind == JsonValueKind.Object)
                {
                    // Reconstruct transcript-free history from all observed whole-item/map patches.
                    var prior = timeline.Where(x => x.GetProperty("revision").GetInt32() <= revision).ToArray();
                    var turnKey = "tail:1:local:00000000-0000-7000-8000-000000000003";
                    var turn = new Dictionary<string, object?>();
                    turn["items"] = prior.Where(x => x.GetProperty("path").GetArrayLength() == 6
                        && x.GetProperty("path")[4].ToString() == "items")
                        .GroupBy(x => x.GetProperty("path")[5].ToString())
                        .Select(g => g.Last().GetProperty("structure")).ToArray();
                    foreach (var map in new[] { "aeonAssistantMessageStartedAtMsById", "agentMessageCompletedAtMsById" })
                    {
                        var entry = prior.LastOrDefault(x => x.GetProperty("path").GetArrayLength() == 5
                            && x.GetProperty("path")[4].ToString() == map);
                        if (entry.ValueKind == JsonValueKind.Object) turn[map] = entry.GetProperty("structure");
                    }
                    using var snapshotPacket = JsonDocument.Parse(JsonSerializer.Serialize(new
                    {
                        hostId = "durable", conversationId = "replay", change = new
                        {
                            type = "snapshot", revision, conversationState = new
                            {
                                title = "replay", latestTokenUsageInfo = recordedSnapshot.GetProperty("usage"),
                                turnHistory = new { history = new { entitiesByKey = new Dictionary<string, object> { [turnKey] = turn } } }
                            }
                        }
                    }));
                    replay.Process(snapshotPacket.RootElement);
                    continue;
                }
                using var packet = JsonDocument.Parse(JsonSerializer.Serialize(new
                {
                    hostId = "durable", conversationId = "replay",
                    change = new { type = "patches", baseRevision = revision - 1, revision, patches = batch }
                }));
                replay.Process(packet.RootElement);
            }
            var result = replay.GetSnapshot("replay");
            Check("real cloud prose capture yields 206 tokens over 6308 milliseconds",
                result?.ProseOutputTokens == 206 && result.ProseElapsedMs == 6308
                && Math.Abs((result.ProseTps ?? 0) - 206000d / 6308) < 0.000001 && result.Tps is null);
        }
        return checks;
    }

    private static object Item(string type, string id) => new
    {
        op = "add", path = new[] { "turnHistory", "history", "entitiesByKey", "turn:test", "items", id },
        value = new { type, id }
    };
    private static object[] Message(string id, long start, long end) =>
    [
        Item("agentMessage", id),
        new { op = "add", path = new[] { "turnHistory", "history", "entitiesByKey", "turn:test", "aeonAssistantMessageStartedAtMsById", id }, value = start },
        new { op = "add", path = new[] { "turnHistory", "history", "entitiesByKey", "turn:test", "agentMessageCompletedAtMsById", id }, value = end }
    ];
    private static object Usage(long output, long reasoning) => new
    {
        op = "replace", path = new[] { "latestTokenUsageInfo" },
        value = new { last = new { outputTokens = output, reasoningOutputTokens = reasoning } }
    };
    private static void Apply(CloudProseTps tracker, long output, long reasoning, params object[] parts)
    {
        var patches = parts.SelectMany(x => x is object[] array ? array : new[] { x });
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(patches));
        tracker.Process(document.RootElement, output, reasoning);
    }
}
