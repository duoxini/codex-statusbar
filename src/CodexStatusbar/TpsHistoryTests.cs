namespace CodexStatusbar;

internal static class TpsHistoryTests
{
    private static readonly DateTime Epoch = new(2026, 11, 2, 10, 0, 0, DateTimeKind.Utc);

    internal static IReadOnlyList<(string Name, bool Passed)> Evaluate()
    {
        var checks = new List<(string, bool)>();
        void Check(string name, bool passed) => checks.Add((name, passed));
        var store = new TpsHistoryStore();
        var sample = new LocalSpeedSample("resp", "turn", "root", "model", 100, 1000, Epoch, "response-output-span");
        var snapshot = new TokenSnapshot("root", "session-a", 0, 0, 0, 100, 0, 0, 0, Epoch,
            Streaming: true, Tps: 100, SpeedSample: sample);
        store.Observe(snapshot, Epoch);
        store.Observe(snapshot with { TpsHeld = true, UpdatedAtUtc = Epoch.AddSeconds(1) }, Epoch.AddSeconds(1));
        Check("held root sample is recorded once", store.Read("root", "root", Epoch.AddSeconds(1)).Count == 1);

        var child = new AgentThreadSpeed("child", "Child", "model", 40, false, true, "running");
        store.Observe(snapshot with { AgentSpeeds = [child] }, Epoch.AddSeconds(2));
        store.Observe(snapshot with { AgentSpeeds = [child] }, Epoch.AddSeconds(3));
        Check("agent fallback stable rate is not repeated", store.Read("root", "child", Epoch.AddSeconds(3)).Count == 1);
        Check("series are isolated by root session and agent", store.Read("other-root", "root", Epoch).Count == 0
            && store.Read("root", "other", Epoch).Count == 0);

        var cloud = snapshot with { ThreadId = "cloud", SpeedSample = null, Source = "cloud-ipc", Tps = 999,
            ProseTps = 32, UpdatedAtUtc = Epoch.AddSeconds(4), OutputTokens = 10, ProseOutputTokens = 5 };
        store.Observe(cloud, Epoch.AddSeconds(4));
        Check("cloud fallback uses prose rate", store.Read("cloud", "cloud", Epoch.AddSeconds(4)).Single().Tps == 32);
        store.Observe(cloud with { TpsHeld = true, UpdatedAtUtc = Epoch.AddSeconds(5) }, Epoch.AddSeconds(5));
        Check("held fallback does not add another point", store.Read("cloud", "cloud", Epoch.AddSeconds(5)).Count == 1);
        store.Observe(cloud with { UpdatedAtUtc = Epoch.AddSeconds(6) }, Epoch.AddSeconds(6));
        Check("updated timestamp without changed counters does not repeat fallback", store.Read("cloud", "cloud", Epoch.AddSeconds(6)).Count == 1);

        var invalid = snapshot with { ThreadId = "invalid", SpeedSample = null, Tps = double.NaN,
            UpdatedAtUtc = Epoch.AddSeconds(6), TpsHeld = false };
        store.Observe(invalid, Epoch.AddSeconds(6));
        Check("non-finite rates are rejected", store.Read("invalid", "invalid", Epoch.AddSeconds(6)).Count == 0);
        var invalidDuration = snapshot with { ThreadId = "invalid-duration", SpeedSample = sample with { ElapsedMs = 0 } };
        store.Observe(invalidDuration, Epoch.AddSeconds(7));
        Check("samples with invalid elapsed time are rejected", store.Read("invalid-duration", "invalid-duration", Epoch.AddSeconds(7)).Count == 0);
        var expired = snapshot with { ThreadId = "expired", SpeedSample = sample with { MeasuredUtc = Epoch.AddMinutes(-11) } };
        store.Observe(expired, Epoch);
        Check("expired samples are rejected at ingestion", store.Read("expired", "expired", Epoch).Count == 0);
        var future = snapshot with { ThreadId = "future", SpeedSample = sample with { MeasuredUtc = Epoch.AddSeconds(1) } };
        store.Observe(future, Epoch);
        Check("future samples are rejected at ingestion", store.Read("future", "future", Epoch).Count == 0);

        var bounded = new TpsHistoryStore();
        for (var i = 0; i <= 600; i++)
        {
            var at = Epoch.AddSeconds(i);
            var pointSample = sample with { ResponseId = "r" + i, MeasuredUtc = at };
            bounded.Observe(snapshot with { SpeedSample = pointSample, UpdatedAtUtc = at }, at);
        }
        Check("history is capped at 600 points", bounded.Read("root", "root", Epoch.AddSeconds(600)).Count == 600);
        var otherIdentity = snapshot with { ThreadId = "other-root", SpeedSample = sample with { ResponseId = "other" } };
        store.Observe(otherIdentity, Epoch.AddSeconds(8));
        Check("new root identity has an independent session series", store.Read("other-root", "other-root", Epoch.AddSeconds(8)).Count == 1
            && store.Read("root", "root", Epoch.AddSeconds(8)).Count == 1);
        Check("expired points are pruned on read", store.Read("root", "root", Epoch.AddMinutes(11)).Count == 0);

        var latencyStore = new TpsHistoryStore();
        var main = snapshot with { TurnId = "turn", SpeedSample = sample with { RootTurnId = "turn" } };
        latencyStore.Observe(main, Epoch);
        Check("response speed alone leaves first-token latency unknown",
            latencyStore.Read("root", "root", Epoch).Single().FirstTokenMs is null);
        latencyStore.Observe(main with { TtftMs = 600, Streaming = false }, Epoch.AddSeconds(1));
        Check("matching turn completion fills TTFT on the same sample without adding a point",
            latencyStore.Read("root", "root", Epoch.AddSeconds(1)) is [{ FirstTokenMs: 600, Tps: 100 }]);
        latencyStore.Observe(main with { TurnId = "following", TtftMs = 100,
            SpeedSample = null, RecentSpeedSample = main.SpeedSample }, Epoch.AddSeconds(2));
        Check("TTFT from another turn is not applied to a retained response sample",
            latencyStore.Read("root", "root", Epoch.AddSeconds(2)) is [{ FirstTokenMs: 600 }]);
        var unverifiable = main with { ThreadId = "separate", TurnId = null, TtftMs = 400 };
        latencyStore.Observe(unverifiable, Epoch.AddSeconds(2));
        Check("matching turn identity is required to display first-token latency",
            latencyStore.Read("separate", "separate", Epoch.AddSeconds(2)) is [{ FirstTokenMs: null }]);
        latencyStore.Observe(cloud with { TtftMs = 123 }, Epoch.AddSeconds(4));
        Check("cloud TPS does not borrow a local first-token delay",
            latencyStore.Read("cloud", "cloud", Epoch.AddSeconds(4)) is [{ FirstTokenMs: null }]);
        return checks;
    }
}
