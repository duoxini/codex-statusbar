using System.Text;
using System.Text.Json;

namespace CodexStatusbar;

/// <summary>
/// Exercises the production HWND binding and TokenLogMonitor polling chain against synthetic
/// sessions. It creates no windows and never opens the user's state database.
/// </summary>
internal static class MultiWindowIntegrationTests
{
    private const string ThreadA = "a1111111-1111-4111-8111-111111111111";
    private const string ThreadB = "b2222222-2222-4222-8222-222222222222";
    private const long WindowA = 0xA001;
    private const long WindowB = 0xB002;
    private const int ProcessA = 91001;
    private const int ProcessB = 91002;

    public static IReadOnlyList<MultiWindowIntegrationCheck> Evaluate()
    {
        var checks = new List<MultiWindowIntegrationCheck>();
        var temporaryRoot = Path.Combine(
            Path.GetTempPath(),
            "CodexStatusbar-MultiWindow-" + Guid.NewGuid().ToString("N"));
        var created = false;

        try
        {
            Directory.CreateDirectory(temporaryRoot);
            created = true;
            var sessionsRoot = Path.Combine(temporaryRoot, "sessions");
            Directory.CreateDirectory(sessionsRoot);
            var databasePath = Path.Combine(temporaryRoot, "intentionally-missing-state.sqlite");
            WriteRollout(sessionsRoot, ThreadA, input: 100, cached: 20, output: 10);
            WriteRollout(sessionsRoot, ThreadB, input: 200, cached: 40, output: 20);

            var recordA = new StateThreadRecord(ThreadA, null, null, 0, 0);
            var recordB = new StateThreadRecord(ThreadB, null, null, 0, 0);
            var bindings = new WindowSessionBindings();
            bindings.Bind(WindowA, ProcessA, recordA);
            bindings.Bind(WindowB, ProcessB, recordB);

            var bindingA = bindings.Resolve(WindowA, ProcessA);
            var bindingB = bindings.Resolve(WindowB, ProcessB);
            if (bindingA is null || bindingB is null)
            {
                Check(checks, "both synthetic HWNDs resolve their own binding", false,
                    "one or both exact HWND/PID pairs did not resolve");
                return checks;
            }

            using var monitorA = CreatePinnedMonitor(bindingA, sessionsRoot, databasePath);
            using var monitorB = CreatePinnedMonitor(bindingB, sessionsRoot, databasePath);

            var initialA = monitorA.Poll(forceFullScan: true);
            var initialB = monitorB.Poll(forceFullScan: true);
            Check(
                checks,
                "HWND A binding drives its forced-pin monitor to rollout A",
                initialA?.ThreadId == ThreadA && initialA.TotalTokens == 110,
                SnapshotDetail(initialA, ThreadA));
            Check(
                checks,
                "HWND B binding drives its forced-pin monitor to rollout B",
                initialB?.ThreadId == ThreadB && initialB.TotalTokens == 220,
                SnapshotDetail(initialB, ThreadB));

            AppendTokenCount(sessionsRoot, ThreadA, input: 125, cached: 25, output: 15);
            var updatedA = monitorA.Poll(forceFullScan: true);
            var unchangedB = monitorB.Poll(forceFullScan: true);
            Check(
                checks,
                "appending usage to A updates only A's production poll",
                updatedA?.ThreadId == ThreadA && updatedA.TotalTokens == 140
                    && unchangedB?.ThreadId == ThreadB && unchangedB.TotalTokens == 220,
                $"A={SnapshotDetail(updatedA, ThreadA)}; B={SnapshotDetail(unchangedB, ThreadB)}");

            _ = bindings.Unbind(WindowA);
            var afterUnbindA = bindings.Resolve(WindowA, ProcessA);
            var retainedB = bindings.Resolve(WindowB, ProcessB);
            var afterUnbindPollB = monitorB.Poll(forceFullScan: true);
            Check(
                checks,
                "unbinding A leaves B's binding and production poll intact",
                afterUnbindA is null
                    && retainedB?.ThreadId == ThreadB
                    && afterUnbindPollB?.ThreadId == ThreadB
                    && afterUnbindPollB.TotalTokens == 220,
                SnapshotDetail(afterUnbindPollB, ThreadB));
        }
        catch (Exception exception)
        {
            Check(
                checks,
                "synthetic multi-window integration completes",
                false,
                exception.GetType().Name + ": " + exception.Message);
        }
        finally
        {
            if (created && Directory.Exists(temporaryRoot))
            {
                Directory.Delete(temporaryRoot, recursive: true);
            }
        }

        return checks;
    }

    private static TokenLogMonitor CreatePinnedMonitor(
        WindowSessionBinding binding,
        string sessionsRoot,
        string stateDatabasePath)
    {
        var monitor = new TokenLogMonitor(sessionsRoot, stateDatabasePath)
        {
            PinActiveSession = true,
            IsForcedPin = true,
            PreferredThreadId = binding.ThreadId
        };
        return monitor;
    }

    private static void WriteRollout(string sessionsRoot, string threadId, long input, long cached, long output)
    {
        var path = RolloutPath(sessionsRoot, threadId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var metadata = new
        {
            type = "session_meta",
            payload = new
            {
                id = threadId,
                session_id = threadId,
                originator = "Codex Desktop"
            }
        };
        File.WriteAllLines(path, [JsonSerializer.Serialize(metadata), SerializeTokenCount(input, cached, output)], new UTF8Encoding(false));
    }

    private static void AppendTokenCount(string sessionsRoot, string threadId, long input, long cached, long output) =>
        File.AppendAllText(
            RolloutPath(sessionsRoot, threadId),
            SerializeTokenCount(input, cached, output) + "\n",
            new UTF8Encoding(false));

    private static string SerializeTokenCount(long input, long cached, long output) => JsonSerializer.Serialize(new
    {
        type = "event_msg",
        payload = new
        {
            type = "token_count",
            info = new
            {
                total_token_usage = new
                {
                    input_tokens = input,
                    cached_input_tokens = cached,
                    output_tokens = output,
                    reasoning_output_tokens = 0,
                    total_tokens = input + output
                }
            }
        }
    });

    private static string RolloutPath(string sessionsRoot, string threadId) =>
        Path.Combine(sessionsRoot, "2026", "10", "15", $"rollout-{threadId}.jsonl");

    private static string SnapshotDetail(TokenSnapshot? snapshot, string expectedThreadId) => snapshot is null
        ? "snapshot=null"
        : $"threadMatchesExpected={snapshot.ThreadId == expectedThreadId}; total={snapshot.TotalTokens}";

    private static void Check(
        List<MultiWindowIntegrationCheck> checks,
        string name,
        bool passed,
        string detail = "") =>
        checks.Add(new MultiWindowIntegrationCheck(name, passed, detail));
}

internal sealed record MultiWindowIntegrationCheck(string Name, bool Passed, string Detail);
