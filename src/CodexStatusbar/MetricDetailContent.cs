using System.Globalization;

namespace CodexStatusbar;

internal enum MetricDetailKind
{
    Usage,
    ContextQuota
}

/// <summary>Display-ready values for the metric detail panel, without UI dependencies.</summary>
internal sealed record MetricDetailContent(
    MetricDetailKind Kind,
    string Total,
    string Input,
    string Output,
    string Cached,
    string Uncached,
    double? CachePercent,
    double? ContextPercent,
    string ContextTokens,
    IReadOnlyList<MetricQuotaRow> Quotas)
{
    private const string Unknown = "—";
    private const long MaximumUnixSeconds = 253_402_300_799L;

    public static MetricDetailContent Create(MetricDetailKind kind, TokenSnapshot snapshot, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (kind == MetricDetailKind.Usage)
        {
            string Count(long value) => snapshot.HasUsage ? FormatCount(value) : Unknown;
            return new MetricDetailContent(
                kind,
                Count(SaturatingAdd(snapshot.InputTokens, snapshot.OutputTokens)),
                Count(snapshot.InputTokens),
                Count(snapshot.OutputTokens),
                Count(snapshot.CachedInputTokens),
                Count(snapshot.UncachedInputTokens),
                snapshot.CacheHitPercent,
                null,
                Unknown,
                Array.Empty<MetricQuotaRow>());
        }

        if (kind != MetricDetailKind.ContextQuota)
            throw new ArgumentOutOfRangeException(nameof(kind));

        var contextUsed = Math.Max(0, snapshot.ContextUsedTokens);
        var contextCapacity = Math.Max(0, snapshot.ContextWindowTokens);
        double? contextPercent = contextCapacity > 0
            ? Math.Clamp(contextUsed * 100d / contextCapacity, 0d, 100d)
            : null;
        var contextTokens = contextCapacity > 0
            ? $"{FormatCount(contextUsed)} / {FormatCount(contextCapacity)}"
            : Unknown;

        var quotas = new List<MetricQuotaRow>(2);
        if (snapshot.FiveHourRateLimit is { WindowMinutes: 300 } fiveHour)
            quotas.Add(CreateQuotaRow("5 小时", fiveHour, now));
        quotas.Add(snapshot.WeeklyRateLimit is { WindowMinutes: 10080 } weekly
            ? CreateQuotaRow("每周", weekly, now)
            : new MetricQuotaRow("每周", null, "暂无额度数据"));

        return new MetricDetailContent(
            kind, Unknown, Unknown, Unknown, Unknown, Unknown, null,
            contextPercent, contextTokens, quotas.AsReadOnly());
    }

    internal static string FormatPercent(double? value) => value is { } percent && double.IsFinite(percent)
        ? percent.ToString("0.#", CultureInfo.InvariantCulture) + "%"
        : Unknown;

    private static MetricQuotaRow CreateQuotaRow(
        string label,
        RolloutStreamState.RateLimitSnapshot quota,
        DateTimeOffset now)
    {
        var remaining = double.IsFinite(quota.UsedPercent)
            ? quota.RemainingPercent
            : (double?)null;
        return new MetricQuotaRow(label, remaining, FormatReset(quota.ResetsAt, now));
    }

    private static string FormatReset(long resetsAt, DateTimeOffset now)
    {
        if (resetsAt <= 0 || resetsAt > MaximumUnixSeconds)
            return "重置时间未知";

        var remaining = DateTimeOffset.FromUnixTimeSeconds(resetsAt) - now;
        if (remaining <= TimeSpan.Zero) return "重置时间已过 · 等待更新";

        var minutes = (long)Math.Ceiling(remaining.TotalMinutes);
        var days = minutes / 1440;
        var hours = (minutes % 1440) / 60;
        var leftoverMinutes = minutes % 60;
        if (days > 0)
            return hours > 0 ? $"{days} 天 {hours} 小时后重置" : $"{days} 天后重置";
        if (hours > 0)
            return leftoverMinutes > 0 ? $"{hours} 小时 {leftoverMinutes} 分钟后重置" : $"{hours} 小时后重置";
        return $"{Math.Max(1, leftoverMinutes)} 分钟后重置";
    }

    private static string FormatCount(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    private static long SaturatingAdd(long left, long right) =>
        left > long.MaxValue - right ? long.MaxValue : left + right;
}

internal sealed record MetricQuotaRow(string Label, double? RemainingPercent, string ResetText);
