namespace CodexStatusbar;

internal static class SpeedDisplayTests
{
    private static readonly DateTime Epoch = new(2026, 11, 3, 10, 0, 0, DateTimeKind.Utc);
    private static LocalSpeedSample Sample(string id, DateTime at, long elapsed = 1000, long output = 100) =>
        new(id, "turn", "root", "model", output, elapsed, at, "response-output-span");

    internal static IReadOnlyList<(string Name, bool Passed)> Evaluate()
    {
        var checks = new List<(string, bool)>();
        void Check(string name, bool passed) => checks.Add((name, passed));

        var recent = Sample("recent", Epoch);
        var root = new TokenSnapshot("root", "", 0, 0, 0, 0, 0, 0, 0, Epoch,
            Streaming: true, Tps: 25, TpsHeld: true, RecentSpeedSample: recent);
        var reading = SpeedDisplay.ForMain(root, Epoch.AddMinutes(1));
        Check("new turn displays recent sample instead of sampling state", reading.Rate == 100 && reading.Recent
            && SpeedDisplay.Text(reading, true).Contains("最近", StringComparison.Ordinal)
            && !SpeedDisplay.Text(reading, true).Contains("采样中", StringComparison.Ordinal));

        Check("expired recent sample is filtered", SpeedDisplay.ForMain(root, Epoch.AddMinutes(10).AddTicks(1)).Rate is null);
        Check("future sample is filtered", SpeedDisplay.ForMain(root with { RecentSpeedSample = Sample("future", Epoch.AddSeconds(1)) }, Epoch).Rate is null);
        Check("invalid elapsed sample is filtered", SpeedDisplay.ForMain(root with { RecentSpeedSample = Sample("bad", Epoch, 0) }, Epoch).Rate is null);
        Check("invalid sample rate is filtered", SpeedDisplay.ForMain(root with { RecentSpeedSample = Sample("bad-rate", Epoch, output: 0) }, Epoch).Rate is null);

        var child = new AgentThreadSpeed("child", "Child", "model", 12, true, true, "running",
            Sample: null, RecentSample: recent);
        var childReading = SpeedDisplay.Agent(child, Epoch.AddSeconds(1));
        Check("child follows the same recent display rule", childReading.Rate == 100 && childReading.Recent
            && SpeedDisplay.Text(childReading, true).Contains("最近", StringComparison.Ordinal));
        var newChild = child with { ThreadId = "new-child", RecentSample = null, Tps = null };
        Check("new child without recent sample remains sampling", SpeedDisplay.Text(SpeedDisplay.Agent(newChild, Epoch), true) == "采样中");

        var history = new TpsHistoryStore();
        history.Observe(root with { Tps = 100, Streaming = false }, Epoch);
        var original = history.Read("root", "root", Epoch).Single();
        history.Observe(root with { SpeedSample = null, Tps = null, RecentSpeedSample = recent,
            UpdatedAtUtc = Epoch.AddSeconds(5), Streaming = false }, Epoch.AddSeconds(5));
        var afterRecent = history.Read("root", "root", Epoch.AddSeconds(5));
        Check("history does not duplicate or retimestamp a retained recent sample", afterRecent.Count == 1
            && afterRecent[0].AtUtc == original.AtUtc && afterRecent[0].AtUtc == Epoch);

        var expiring = root with { AgentSpeeds = [child with { RecentSample = Sample("child-recent", Epoch.AddSeconds(2)) }] };
        Check("next expiry schedules the earliest current or child sample expiry",
            SpeedDisplay.NextExpiry(expiring, Epoch) == Epoch.AddMinutes(10).AddTicks(1));
        Check("next expiry is disabled after samples expire",
            SpeedDisplay.NextExpiry(root, Epoch.AddMinutes(10).AddTicks(1)) == DateTime.MaxValue);
        return checks;
    }
}
