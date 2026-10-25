using System.Text.Json;

namespace CodexStatusbar;

/// <summary>An immutable, timestamped account-level quota snapshot from the official cloud IPC API.</summary>
internal sealed record AccountQuotaState(
    RolloutStreamState.RateLimitSnapshot? FiveHourRateLimit,
    RolloutStreamState.RateLimitSnapshot? WeeklyRateLimit,
    DateTime FetchedAtUtc)
{
    private static readonly TimeSpan MaximumAge = TimeSpan.FromSeconds(90);
    private const long MaximumUnixSeconds = 253_402_300_799L;

    public static AccountQuotaState? Parse(JsonElement result, DateTime fetchedAtUtc)
    {
        var fetched = AsUtc(fetchedAtUtc);
        if (result.ValueKind != JsonValueKind.Object)
            return null;

        JsonElement limits;
        if (TryProperty(result, "rateLimitsByLimitId", out var byLimitId)
            && byLimitId.ValueKind == JsonValueKind.Object
            && TryProperty(byLimitId, "codex", out var codexLimits))
        {
            // An explicit keyed entry has priority even if malformed; never fall back to a different
            // carrier after the authoritative codex entry was supplied.
            limits = codexLimits;
            if (limits.ValueKind != JsonValueKind.Object || HasNonCodexId(limits))
                return null;
        }
        else
        {
            if (!TryProperty(result, "rateLimits", out limits)
                || limits.ValueKind != JsonValueKind.Object
                || !TryString(limits, "limitId", "limit_id", out var limitId)
                || !string.Equals(limitId, "codex", StringComparison.Ordinal))
                return null;
        }

        var fiveHour = ParseWindow(limits, 300, fetched);
        var weekly = ParseWindow(limits, 10080, fetched);
        return fiveHour is null && weekly is null
            ? null
            : new AccountQuotaState(fiveHour, weekly, fetched);
    }

    /// <summary>Attaches fresh account quotas only to a cloud-carried conversation snapshot.</summary>
    public TokenSnapshot Apply(TokenSnapshot snapshot, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!string.Equals(snapshot.Source, "cloud-ipc", StringComparison.Ordinal))
            return snapshot;

        var now = AsUtc(nowUtc);
        var age = now - FetchedAtUtc;
        var fresh = age >= TimeSpan.Zero && age <= MaximumAge;
        if (!fresh) return snapshot;
        var fiveHour = FiveHourRateLimit is { } five && IsUnexpired(five, now) ? five : null;
        var weekly = WeeklyRateLimit is { } week && IsUnexpired(week, now) ? week : null;
        if (fiveHour is null && weekly is null) return snapshot;
        return snapshot with
        {
            FiveHourRateLimit = fiveHour,
            WeeklyRateLimit = weekly
        };
    }

    private static RolloutStreamState.RateLimitSnapshot? ParseWindow(
        JsonElement limits,
        int expectedWindowMinutes,
        DateTime fetchedAtUtc)
    {
        if (!TryProperty(limits, "primary", out var primary)
            || primary.ValueKind == JsonValueKind.Null)
            primary = default;
        if (!TryProperty(limits, "secondary", out var secondary)
            || secondary.ValueKind == JsonValueKind.Null)
            secondary = default;

        var first = ParseCandidate(primary, expectedWindowMinutes, fetchedAtUtc);
        if (first is not null) return first;
        return ParseCandidate(secondary, expectedWindowMinutes, fetchedAtUtc);
    }

    private static RolloutStreamState.RateLimitSnapshot? ParseCandidate(
        JsonElement candidate,
        int expectedWindowMinutes,
        DateTime fetchedAtUtc)
    {
        if (candidate.ValueKind != JsonValueKind.Object
            || !TryNumber(candidate, "usedPercent", "used_percent", out var used)
            || !double.IsFinite(used) || used < 0d || used > 100d
            || !TryInt32(candidate, "windowDurationMins", "window_minutes", out var minutes)
            || minutes != expectedWindowMinutes
            || !TryInt64(candidate, "resetsAt", "resets_at", out var reset)
            || reset <= 0 || reset > MaximumUnixSeconds)
            return null;

        DateTime resetUtc;
        try { resetUtc = DateTimeOffset.FromUnixTimeSeconds(reset).UtcDateTime; }
        catch (ArgumentOutOfRangeException) { return null; }
        if (resetUtc <= fetchedAtUtc) return null;
        return new RolloutStreamState.RateLimitSnapshot(used, minutes, reset);
    }

    private static bool IsUnexpired(RolloutStreamState.RateLimitSnapshot snapshot, DateTime nowUtc)
    {
        if (snapshot.ResetsAt <= 0 || snapshot.ResetsAt > MaximumUnixSeconds) return false;
        try { return DateTimeOffset.FromUnixTimeSeconds(snapshot.ResetsAt).UtcDateTime > nowUtc; }
        catch (ArgumentOutOfRangeException) { return false; }
    }

    private static bool HasNonCodexId(JsonElement limits) =>
        TryString(limits, "limitId", "limit_id", out var id)
        && !string.Equals(id, "codex", StringComparison.Ordinal);

    private static DateTime AsUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };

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

    private static bool TryString(JsonElement element, string camel, string snake, out string value)
    {
        value = string.Empty;
        if ((!TryProperty(element, camel, out var property) && !TryProperty(element, snake, out property))
            || property.ValueKind != JsonValueKind.String)
            return false;
        value = property.GetString() ?? string.Empty;
        return true;
    }

    private static bool TryNumber(JsonElement element, string camel, string snake, out double value)
    {
        value = 0d;
        return (TryProperty(element, camel, out var property) || TryProperty(element, snake, out property))
            && property.ValueKind == JsonValueKind.Number
            && property.TryGetDouble(out value);
    }

    private static bool TryInt32(JsonElement element, string camel, string snake, out int value)
    {
        value = 0;
        return (TryProperty(element, camel, out var property) || TryProperty(element, snake, out property))
            && property.ValueKind == JsonValueKind.Number
            && property.TryGetInt32(out value);
    }

    private static bool TryInt64(JsonElement element, string camel, string snake, out long value)
    {
        value = 0;
        return (TryProperty(element, camel, out var property) || TryProperty(element, snake, out property))
            && property.ValueKind == JsonValueKind.Number
            && property.TryGetInt64(out value);
    }
}
