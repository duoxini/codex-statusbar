namespace CodexStatusbar;

internal sealed record TpsHistoryPoint(DateTime AtUtc, double Tps, double? FirstTokenMs = null);

/// <summary>In-memory, bounded history for the root response and its child agents.</summary>
internal sealed class TpsHistoryStore
{
    private static readonly TimeSpan Retention = TimeSpan.FromMinutes(10);
    private const int MaxPoints = 600;
    private const int MaxSeries = 128;

    private sealed class Series
    {
        public readonly List<TpsHistoryPoint> Points = new();
        public DateTime LastAccessUtc;
        public string? SampleKey;
        public (long Output, long Prose, string? Turn, string? Message)? RootFallbackKey;
        public double? AgentFallbackRate;
    }

    private readonly Dictionary<(string Session, string Agent), Series> _series = new();

    internal void Observe(TokenSnapshot snapshot, DateTime now)
    {
        Prune(now);
        // The root thread is the stable session identity. LogPath can be empty or change
        // across cloud and local routes for the same conversation.
        var session = snapshot.ThreadId;
        var cloud = snapshot.Source == "cloud-ipc";
        var rootSample = cloud ? null : snapshot.SpeedSample ?? snapshot.RecentSpeedSample;
        // TTFT arrives on turn completion. Associate it with the sampled response only
        // through the turn ID, including when the same response was seen before completion.
        var firstTokenMs = rootSample is { TurnId: { Length: > 0 } turn } && turn == snapshot.TurnId
            && (rootSample.RootTurnId is null || rootSample.RootTurnId == turn)
            && snapshot.TtftMs is { } latency && double.IsFinite(latency) && latency >= 0
                ? latency : (double?)null;
        Add((session, snapshot.ThreadId), rootSample,
            cloud ? snapshot.ProseTps : snapshot.Tps, snapshot.Streaming,
            cloud ? false : snapshot.TpsHeld, snapshot.UpdatedAtUtc,
            snapshot.OutputTokens, snapshot.ProseOutputTokens, snapshot.TurnId,
            snapshot.ProseMessageId, now, isRoot: true, firstTokenMs);

        if (snapshot.AgentSpeeds is null) return;
        foreach (var agent in snapshot.AgentSpeeds)
            Add((session, agent.ThreadId), agent.Sample ?? agent.RecentSample, agent.Tps, agent.Streaming, agent.Held,
                snapshot.UpdatedAtUtc, snapshot.OutputTokens, snapshot.ProseOutputTokens,
                snapshot.TurnId, agent.ThreadId, now, isRoot: false);
    }

    internal IReadOnlyList<TpsHistoryPoint> Read(string sessionId, string agentId, DateTime now)
    {
        Prune(now);
        var key = (sessionId, agentId);
        if (!_series.TryGetValue(key, out var series)) return Array.Empty<TpsHistoryPoint>();
        series.LastAccessUtc = now;
        return series.Points.ToArray();
    }

    private void Add((string Session, string Agent) key, LocalSpeedSample? sample,
        double? rate, bool streaming, bool held, DateTime updatedAt, long output, long prose,
        string? turnId, string? messageId, DateTime now, bool isRoot, double? firstTokenMs = null)
    {
        if (!_series.TryGetValue(key, out var series))
        {
            if (_series.Count >= MaxSeries)
            {
                var oldest = _series.MinBy(pair => pair.Value.LastAccessUtc).Key;
                _series.Remove(oldest);
            }
            _series[key] = series = new Series();
        }
        series.LastAccessUtc = now;
        if (sample is not null)
        {
            if (sample.ElapsedMs <= 0 || !IsFresh(sample.MeasuredUtc, now)) return;
            var sampleKey = sample.ResponseId + "\0" + sample.MeasuredUtc.Ticks;
            if (series.SampleKey == sampleKey)
            {
                if (firstTokenMs is not null && series.Points.LastOrDefault() is { } last
                    && last.AtUtc == RoundToSecond(sample.MeasuredUtc) && last.Tps == sample.Tps
                    && last.FirstTokenMs != firstTokenMs)
                    series.Points[^1] = last with { FirstTokenMs = firstTokenMs };
                return;
            }
            series.SampleKey = sampleKey;
            AddPoint(series, sample.MeasuredUtc, sample.Tps, now, firstTokenMs);
            return;
        }

        if (isRoot)
        {
            var fallbackKey = (output, prose, turnId, messageId);
            if (!streaming || held || series.RootFallbackKey == fallbackKey) return;
            series.RootFallbackKey = fallbackKey;
        }
        else
        {
            if (!streaming || held || rate is null || series.AgentFallbackRate == rate) return;
            series.AgentFallbackRate = rate;
        }
        AddPoint(series, updatedAt, rate ?? double.NaN, now);
    }

    private static bool IsFresh(DateTime at, DateTime now)
    {
        var utc = at.Kind == DateTimeKind.Utc ? at : at.ToUniversalTime();
        var current = now.ToUniversalTime();
        return utc >= current - Retention && utc <= current;
    }

    private static DateTime RoundToSecond(DateTime at)
    {
        var utc = at.ToUniversalTime();
        return new DateTime(utc.Ticks - utc.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
    }

    private static void AddPoint(Series series, DateTime at, double rate, DateTime now, double? firstTokenMs = null)
    {
        if (!double.IsFinite(rate) || rate <= 0 || !IsFresh(at, now)) return;
        var second = RoundToSecond(at);
        var point = new TpsHistoryPoint(second, rate, firstTokenMs);
        if (series.Points.Count > 0 && series.Points[^1].AtUtc == second)
            series.Points[^1] = point;
        else series.Points.Add(point);
        if (series.Points.Count > MaxPoints) series.Points.RemoveAt(0);
    }

    private void Prune(DateTime now)
    {
        var cutoff = now.ToUniversalTime() - Retention;
        foreach (var key in _series.Keys.ToArray())
        {
            var series = _series[key];
            series.Points.RemoveAll(point => point.AtUtc < cutoff);
            if (series.Points.Count == 0 && series.LastAccessUtc < cutoff) _series.Remove(key);
        }
    }
}
