namespace CodexStatusbar;

internal sealed record TpsRegressionCheck(string Name, bool Passed, string Detail);

/// <summary>Focused regression cases for incompatible cumulative and per-turn usage carriers.</summary>
internal static class TpsRegressionTests
{
    public static IReadOnlyList<TpsRegressionCheck> EvaluateCarrierScopeCases()
    {
        var checks = new List<TpsRegressionCheck>();

        // This reproduces the captured rollout sequence: the thread carrier jumps ahead because it
        // includes work absent from token_count, then token_count returns to its own cumulative total.
        var mixed = new RolloutStreamState();
        mixed.ObserveLine(TokenCount(100_197, 0));
        mixed.ObserveLine(TaskStarted("turn-mixed"));
        mixed.ObserveLine(ItemCompleted("turn-mixed", 1_000_000, 1_001_070));
        mixed.ObserveLine(UsageRecord(
            "turn-mixed",
            turnOutput: 42,
            threadOutput: 107_325,
            responseOutput: 42,
            turnInput: 42,
            threadInput: 107_325));
        var mixedOutput = mixed.Tps.TurnOutputTokens;
        var mixedTpsBeforeTokenCount = mixed.Tps.SmoothedTps;
        mixed.ObserveLine(TokenCount(100_239, 42));
        mixed.ObserveLine(TaskComplete("turn-mixed"));
        var expectedMixedTps = 1000d * 42 / 1070;
        checks.Add(Check("distinct per-turn usage wins over a divergent thread total",
            mixedOutput == 42 && Near(mixedTpsBeforeTokenCount, expectedMixedTps)
                && Near(mixed.Tps.LastTurnTps, expectedMixedTps),
            $"tokens={mixedOutput}, sample={mixedTpsBeforeTokenCount?.ToString("0.0") ?? "null"}, "
            + $"final={mixed.Tps.LastTurnTps?.ToString("0.0") ?? "null"}, expected={expectedMixedTps:0.0}"));

        // A modern build may copy the thread total into turn_token_usage. Equality keeps that field
        // untrusted, so the exact thread delta and response usage still determine this turn.
        var equal = new RolloutStreamState();
        equal.ObserveLine(TokenCount(100, 0));
        equal.ObserveLine(TaskStarted("turn-equal"));
        equal.ObserveLine(ItemCompleted("turn-equal", 2_000_000, 2_001_000));
        equal.ObserveLine(UsageRecord(
            "turn-equal",
            turnOutput: 150,
            threadOutput: 150,
            responseOutput: 50,
            turnInput: 150,
            threadInput: 150));
        checks.Add(Check("equal turn/thread totals keep the thread-delta path",
            equal.Tps.TurnOutputTokens == 50 && Near(equal.Tps.SmoothedTps, 50d),
            $"tokens={equal.Tps.TurnOutputTokens}, tps={equal.Tps.SmoothedTps?.ToString("0.0") ?? "null"}"));

        // Codex 0.151 has token_count only. Its thread cumulative delta remains an exact carrier.
        var legacy = new RolloutStreamState();
        legacy.ObserveLine(TokenCount(0, 0));
        legacy.ObserveLine(TaskStarted("turn-legacy"));
        legacy.ObserveLine(ItemCompleted("turn-legacy", 3_000_000, 3_002_000));
        legacy.ObserveLine(TokenCount(50, 50));
        checks.Add(Check("token_count-only carrier remains usable",
            legacy.Tps.TurnOutputTokens == 50 && Near(legacy.Tps.SmoothedTps, 25d),
            $"tokens={legacy.Tps.TurnOutputTokens}, tps={legacy.Tps.SmoothedTps?.ToString("0.0") ?? "null"}"));

        // Captured failure: a 250-token custom tool call advances output without any new measured
        // model interval. The former turn-wide formula spuriously increased the reported speed.
        foreach (var callType in new[] { "custom_tool_call", "function_call", "web_search_call", "mcp_call" })
        {
            var tool = new RolloutStreamState();
            tool.ObserveLine(TaskStarted("tool"));
            tool.ObserveLine(ItemCompleted("tool", 1_000, 2_000));
            tool.ObserveLine(TokenCount(100, 100));
            tool.ObserveLine(System.Text.Json.JsonSerializer.Serialize(new {
                type="response_item", payload=new { type=callType, call_id="call-1" } }));
            checks.Add(Check($"{callType}: invalidated before tool completion/usage",
                tool.Tps.DisplayTps is null && tool.Tps.TimingUnavailableReason is not null, "no fabricated interval"));
            tool.ObserveLine(TokenCount(350, 250));
            tool.ObserveLine(UsageRecord("tool", 350, 350, 250, 100000, 100000));
            tool.ObserveLine(ItemCompleted("tool", 3_000, 4_000));
            tool.ObserveLine(TaskComplete("tool"));
            checks.Add(Check($"{callType}: counters stay exact while final TPS stays unavailable",
                tool.Tps.TurnOutputTokens == 350 && tool.OutputTokens == 350
                && tool.Tps.DisplayTps is null && tool.Tps.LastTurnTps is null, "usage preserved, rate rejected"));
            tool.ObserveLine(TaskStarted("clean"));
            tool.ObserveLine(ItemCompleted("clean", 5_000, 6_000));
            tool.ObserveLine(TokenCount(450, 100));
            tool.ObserveLine(TaskComplete("clean"));
            checks.Add(Check($"{callType}: next complete prose turn recovers independently",
                Near(tool.Tps.DisplayTps, 100) && tool.Tps.TimingUnavailableReason is null, "new turn, own sample"));
        }
        var invalidState = new RolloutStreamState {CurrentTurnStartedUtc=DateTime.UtcNow};
        var invalidChild = invalidState.Tps;
        invalidChild.BeginTurn("child", true, 0, true);
        invalidChild.ObserveModelOutputItem(1_000, 2_000);
        invalidChild.ObserveTurnUsageOutput(155);
        invalidChild.RefreshMeasurement();
        invalidChild.MarkTimingUnavailable("missing tool-call timing");
        checks.Add(Check("invalid child timing remains unavailable independently",
            AgentSpeedMonitor.Describe(new("invalid","root","","luna"),invalidState).Tps is null
                && Near(legacy.Tps.DisplayTps,25), "valid sibling/parent data is not replaced by a mean"));
        var independent = new RolloutStreamState();
        independent.ObserveLine(TaskStarted("parent"));
        independent.ObserveLine(ItemCompleted("parent", 1_000, 2_000));
        independent.ObserveLine(TokenCount(100, 100));
        foreach (var passive in new[] { "UserMessage", "SubAgentActivity" })
            independent.ObserveLine(System.Text.Json.JsonSerializer.Serialize(new { type="event_msg",
                payload=new { type="item_completed", turn_id="parent", item=new { type=passive },
                    started_at_ms=2000, completed_at_ms=3000 } }));
        checks.Add(Check("child lifecycle events do not invalidate independent parent timing",
            Near(independent.Tps.DisplayTps, 100), "parent's measured prose remains independent"));
        return checks;
    }

    private static TpsRegressionCheck Check(string name, bool passed, string detail) =>
        new(name, passed, detail);

    private static bool Near(double? actual, double expected) =>
        actual.HasValue && Math.Abs(actual.Value - expected) < 0.01d;

    private static string TaskStarted(string turnId) =>
        $"{{\"type\":\"event_msg\",\"payload\":{{\"type\":\"task_started\",\"turn_id\":\"{turnId}\"}}}}";

    private static string TaskComplete(string turnId) =>
        $"{{\"type\":\"event_msg\",\"payload\":{{\"type\":\"task_complete\",\"turn_id\":\"{turnId}\"}}}}";

    private static string ItemCompleted(string turnId, long started, long completed) =>
        $"{{\"type\":\"event_msg\",\"payload\":{{\"type\":\"item_completed\",\"turn_id\":\"{turnId}\","
        + $"\"item\":{{\"type\":\"AgentMessage\",\"id\":\"item-{turnId}\"}},"
        + $"\"started_at_ms\":{started},\"completed_at_ms\":{completed}}}}}";

    private static string TokenCount(long cumulativeOutput, long responseOutput) =>
        $"{{\"type\":\"event_msg\",\"payload\":{{\"type\":\"token_count\",\"info\":{{"
        + $"\"total_token_usage\":{{\"input_tokens\":100000,\"cached_input_tokens\":0,\"output_tokens\":{cumulativeOutput},\"total_tokens\":{100000 + cumulativeOutput}}},"
        + $"\"last_token_usage\":{{\"input_tokens\":1,\"cached_input_tokens\":0,\"output_tokens\":{responseOutput},\"total_tokens\":{1 + responseOutput}}},"
        + "\"model_context_window\":950000}}}";

    private static string UsageRecord(
        string turnId,
        long turnOutput,
        long threadOutput,
        long responseOutput,
        long turnInput,
        long threadInput)
    {
        var turnUsage = Usage(turnInput, turnOutput);
        var threadUsage = Usage(threadInput, threadOutput);
        var responseUsage = Usage(1, responseOutput);
        return $"{{\"type\":\"token_usage_record\",\"payload\":{{\"turn_id\":\"{turnId}\","
            + $"\"response_id\":\"response-{turnId}\",\"turn_token_usage\":{turnUsage},"
            + $"\"thread_token_usage\":{threadUsage},\"usage\":{responseUsage}}}}}";
    }

    private static string Usage(long input, long output) =>
        $"{{\"input_tokens\":{input},\"cached_input_tokens\":0,\"output_tokens\":{output},\"total_tokens\":{input + output}}}";
}
