using System.Text.Json;

namespace CodexStatusbar;

internal sealed record AccountQuotaStateCheck(string Name, bool Passed, string Detail);

internal static class AccountQuotaStateTests
{
    public static IReadOnlyList<AccountQuotaStateCheck> Evaluate()
    {
        var checks = new List<AccountQuotaStateCheck>();
        try
        {
            var fetched = new DateTime(2026, 10, 15, 0, 0, 0, DateTimeKind.Utc);
            Check(checks, "Prolite weekly-only snapshot does not invent a five-hour bucket", () =>
            {
                using var result = Response(fetched, primary: Window(23, 10080, fetched.AddDays(2)), secondary: null);
                var quota = AccountQuotaState.Parse(result.RootElement, fetched);
                return quota is not null && quota.FiveHourRateLimit is null
                    && quota.WeeklyRateLimit?.UsedPercent == 23
                    && quota.WeeklyRateLimit.WindowMinutes == 10080
                    && quota.WeeklyRateLimit.RemainingPercent == 77;
            });

            Check(checks, "bucket identity follows exact duration, not primary/secondary position", () =>
            {
                using var result = Response(fetched,
                    primary: Window(18, 10080, fetched.AddDays(2)),
                    secondary: Window(94, 300, fetched.AddHours(5)));
                var quota = AccountQuotaState.Parse(result.RootElement, fetched);
                return quota is not null && quota.FiveHourRateLimit?.UsedPercent == 94
                    && quota.WeeklyRateLimit?.UsedPercent == 18
                    && quota.FiveHourRateLimit.RemainingPercent == 6
                    && quota.WeeklyRateLimit.RemainingPercent == 82;
            });

            Check(checks, "codex by-limit entry takes precedence over fallback rateLimits", () =>
            {
                using var result = ByLimitResponse(fetched,
                    primary: Window(18, 10080, fetched.AddDays(2)),
                    secondary: null,
                    fallbackPrimary: Window(94, 300, fetched.AddHours(5)));
                var quota = AccountQuotaState.Parse(result.RootElement, fetched);
                return quota is not null && quota.FiveHourRateLimit is null
                    && quota.WeeklyRateLimit?.UsedPercent == 18;
            });

            Check(checks, "fallback rejects another product's limit ID", () =>
            {
                using var result = Response(fetched,
                    primary: Window(23, 10080, fetched.AddDays(2)),
                    secondary: null,
                    limitId: "other");
                var quota = AccountQuotaState.Parse(result.RootElement, fetched);
                return quota is null;
            });

            Check(checks, "invalid and already expired buckets are discarded independently", () =>
            {
                using var result = Response(fetched,
                    primary: Window(101, 300, fetched.AddHours(4)),
                    secondary: Window(18, 10080, fetched.AddSeconds(-1)));
                var quota = AccountQuotaState.Parse(result.RootElement, fetched);
                return quota is null;
            });

            Check(checks, "Apply enforces the 90-second cache TTL and clears stale cloud values", () =>
            {
                using var result = Response(fetched,
                    primary: Window(20, 300, fetched.AddHours(5)),
                    secondary: Window(30, 10080, fetched.AddDays(3)));
                var quota = AccountQuotaState.Parse(result.RootElement, fetched);
                if (quota is null) return false;
                var cloud = CloudSnapshot();
                var fresh = quota.Apply(cloud, fetched.AddSeconds(90));
                var staleInput = CloudSnapshot();
                var stale = quota.Apply(staleInput, fetched.AddSeconds(91));
                return fresh.FiveHourRateLimit?.UsedPercent == 20
                    && fresh.WeeklyRateLimit?.UsedPercent == 30
                    && ReferenceEquals(staleInput, stale)
                    && stale.FiveHourRateLimit is null && stale.WeeklyRateLimit is null;
            });

            Check(checks, "local rollout snapshots are returned untouched", () =>
            {
                using var result = Response(fetched,
                    primary: Window(20, 300, fetched.AddHours(5)),
                    secondary: Window(30, 10080, fetched.AddDays(3)));
                var quota = AccountQuotaState.Parse(result.RootElement, fetched);
                if (quota is null) return false;
                var local = CloudSnapshot() with
                {
                    Source = "rollout",
                    FiveHourRateLimit = new RolloutStreamState.RateLimitSnapshot(5, 300, 4)
                };
                var applied = quota.Apply(local, fetched.AddSeconds(1));
                return ReferenceEquals(local, applied)
                    && applied.FiveHourRateLimit?.UsedPercent == 5
                    && applied.WeeklyRateLimit is null;
            });
        }
        catch (Exception exception)
        {
            checks.Add(new AccountQuotaStateCheck(
                "account quota state checks complete", false,
                exception.GetType().Name + ": " + exception.Message));
        }
        return checks;
    }

    private static JsonDocument Response(
        DateTime fetched,
        object? primary,
        object? secondary,
        string limitId = "codex",
        object? fallbackPrimary = null)
    {
        var fallback = new Dictionary<string, object?>
        {
            ["limitId"] = limitId,
            ["primary"] = fallbackPrimary ?? primary,
            ["secondary"] = secondary
        };
        return JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            rateLimits = fallback,
            fetchedAt = fetched
        }));
    }

    private static JsonDocument ByLimitResponse(
        DateTime fetched,
        object? primary,
        object? secondary,
        object? fallbackPrimary)
    {
        var fallback = new Dictionary<string, object?>
        {
            ["limitId"] = "codex",
            ["primary"] = fallbackPrimary,
            ["secondary"] = null
        };
        return JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            rateLimitsByLimitId = new Dictionary<string, object?>
            {
                ["codex"] = new { limitId = "codex", primary, secondary, planType = "prolite" }
            },
            rateLimits = fallback,
            fetchedAt = fetched
        }));
    }

    private static object Window(double used, int minutes, DateTime reset) => new
    {
        usedPercent = used,
        windowDurationMins = minutes,
        resetsAt = new DateTimeOffset(reset).ToUnixTimeSeconds()
    };

    private static TokenSnapshot CloudSnapshot() => new(
        "thread", string.Empty, 0, 0, 0, 0, 0, 0, 0, DateTime.UtcNow,
        Source: "cloud-ipc");

    private static void Check(ICollection<AccountQuotaStateCheck> checks, string name, Func<bool> assertion)
    {
        var passed = assertion();
        checks.Add(new AccountQuotaStateCheck(name, passed,
            passed ? string.Empty : "Quota parsing or application did not match the expected account snapshot."));
    }
}
