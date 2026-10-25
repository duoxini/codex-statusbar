using System.Diagnostics;
using System.Text.Json;

namespace CodexStatusbar;

internal static class InstanceControl
{
    internal const string StopEventName = "Local\\CodexStatusbar.StopRequest";
    internal const string RestartEventName = "Local\\CodexStatusbar.RestartRequest";

    internal static bool TryRun(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (args.Contains("--restart", StringComparer.OrdinalIgnoreCase))
        {
            if (EventWaitHandle.TryOpenExisting(RestartEventName, out var restart))
            { using (restart) restart.Set(); }
            else exitCode = 3;
            return true;
        }
        if (args.Contains("--runtime-status", StringComparer.OrdinalIgnoreCase))
        {
            var status = RuntimeDiagnostics.Read();
            var live = RuntimeDiagnostics.IsLive(status);
            var healthy = live && status!.UpdatedUtc <= DateTime.UtcNow
                && DateTime.UtcNow - status.UpdatedUtc < TimeSpan.FromSeconds(30)
                && status.State is "ACTIVE" or "WAITING_FOR_CODEX";
            Console.WriteLine(JsonSerializer.Serialize(new { Running = live, Healthy = healthy,
                DisplayReady = healthy && status!.OverlayVisible,
                PausedForCurrentLogon = ScheduledLaunchPolicy.IsPaused, Status = status }));
            exitCode = healthy ? 0 : 1;
            return true;
        }
        if (!args.Contains("--stop", StringComparer.OrdinalIgnoreCase)) return false;
        var current = RuntimeDiagnostics.Read();
        if (!EventWaitHandle.TryOpenExisting(StopEventName, out var request))
        {
            // Do not report success when an older instance cannot accept graceful shutdown.
            using var self = Process.GetCurrentProcess();
            var others = Process.GetProcessesByName("CodexStatusbar");
            try { exitCode = others.Any(p => p.Id != self.Id && p.SessionId == self.SessionId) ? 3 : 0; }
            finally { foreach (var process in others) process.Dispose(); }
            return true;
        }
        using (request) request.Set();
        if (RuntimeDiagnostics.IsLive(current))
        {
            try
            {
                using var process = Process.GetProcessById(current!.ProcessId);
                if (!process.WaitForExit(10_000)) exitCode = 3;
            }
            catch (ArgumentException) { } // Already exited.
        }
        return true;
    }
}
