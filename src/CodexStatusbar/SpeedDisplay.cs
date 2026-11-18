namespace CodexStatusbar;

// Presentation only: a retained completed response is never fed back into current TPS accounting.
internal sealed record SpeedReading(double? Rate, bool Recent, DateTime? MeasuredUtc = null);

internal static class SpeedDisplay
{
    internal static SpeedReading ForMain(TokenSnapshot snapshot, DateTime now) => snapshot.Source == "cloud-ipc"
        ? new(Valid(snapshot.ProseTps) ? snapshot.ProseTps : null, false)
        : Resolve(snapshot.Tps, snapshot.TpsHeld, snapshot.SpeedSample, snapshot.RecentSpeedSample, now);

    internal static SpeedReading Agent(AgentThreadSpeed agent, DateTime now) =>
        Resolve(agent.Tps, agent.Held, agent.Sample, agent.RecentSample, now);

    internal static bool Valid(double? rate) => rate is { } value && double.IsFinite(value) && value > 0;

    internal static DateTime NextExpiry(TokenSnapshot snapshot, DateTime now)
    {
        var samples = new[] { snapshot.SpeedSample, snapshot.RecentSpeedSample }
            .Concat((snapshot.AgentSpeeds ?? []).SelectMany(a => new[] { a.Sample, a.RecentSample }));
        return samples.Where(s => s is not null).Select(s => s!.MeasuredUtc.AddMinutes(10).AddTicks(1))
            .Where(expiry => expiry > now).DefaultIfEmpty(DateTime.MaxValue).Min();
    }

    internal static SpeedReading Resolve(double? rate, bool held, LocalSpeedSample? current,
        LocalSpeedSample? recent, DateTime now)
    {
        bool Fresh(LocalSpeedSample? sample) => sample is { ElapsedMs: > 0 }
            && Valid(sample.Tps) && sample.MeasuredUtc <= now && now - sample.MeasuredUtc <= TimeSpan.FromMinutes(10);
        if (Fresh(current)) return new(current!.Tps, true, current.MeasuredUtc);
        if (Fresh(recent)) return new(recent!.Tps, true, recent.MeasuredUtc);
        // A timestamped but expired response must not sneak back through the un-timestamped rate.
        if (current is not null || recent is not null) return new(null, false);
        return new(Valid(rate) ? rate : null, held);
    }

    internal static string Text(SpeedReading reading, bool active, bool condensed = false)
    {
        if (reading.Rate is null) return active ? "采样中" : "--";
        return (reading.Recent ? condensed ? "近 " : "最近 " : "")
            + MetricFormat.FormatTps(reading.Rate, reading.Recent) + (condensed ? "/s" : " tok/s");
    }
}
