using System.Diagnostics;
using System.Text.Json;

namespace CodexStatusbar;

internal sealed record WindowPlacementStatus(long Hwnd, bool Visible, bool GeometryReady,
    bool ConversationBound, string Reason, string? TpsText = null);

internal sealed record RuntimeStatus(int Schema, int ProcessId, DateTime ProcessStartedUtc,
    string ExecutablePath, string Version, DateTime UpdatedUtc, string State,
    int CodexProcessId, bool OverlayVisible, string? Error, int RestartCount = 0,
    IReadOnlyList<WindowPlacementStatus>? Windows = null);

internal static class RuntimePublicationPolicy
{
    internal static bool ShouldPublish(RuntimeStatus? previous,RuntimeStatus next)
    {
        if(previous is null || next.UpdatedUtc-previous.UpdatedUtc>=TimeSpan.FromSeconds(10)
            || previous.State!=next.State || previous.CodexProcessId!=next.CodexProcessId
            || previous.OverlayVisible!=next.OverlayVisible || previous.Error!=next.Error)return true;
        // Bounds/metric-width changes do not require disk writes on every movement frame.
        // Visibility, binding, geometry readiness and the reason category do.
        static string Category(string reason)=>reason.Split(": screen=",2,StringSplitOptions.None)[0];
        static IEnumerable<(long,bool,bool,bool,string)> Placements(RuntimeStatus s)=>
            (s.Windows??[]).OrderBy(w=>w.Hwnd).Select(w=>(w.Hwnd,w.Visible,w.GeometryReady,w.ConversationBound,Category(w.Reason)));
        return !Placements(previous).SequenceEqual(Placements(next));
    }
}

/// <summary>Small persistent lifecycle evidence, also available without --debug. No conversation data.</summary>
internal static class RuntimeDiagnostics
{
    private static readonly object Gate = new();
    internal static string DirectoryPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexStatusbar");
    internal static string StatusPath => Path.Combine(DirectoryPath, "runtime.json");
    private static RuntimeStatus? _status;
    internal static bool Started => _status is not null;

    internal static void Restart()
    {
        lock (Gate)
        {
            if (_status is not null) _status = _status with { RestartCount = _status.RestartCount + 1 };
            Event("restarting overlay context within the scheduled process");
            Update("RESTARTING", 0, false);
        }
    }

    internal static void Start()
    {
        using var process = Process.GetCurrentProcess();
        _status = new(1, process.Id, process.StartTime.ToUniversalTime(), Environment.ProcessPath ?? "",
            typeof(Program).Assembly.GetName().Version?.ToString() ?? "unknown", DateTime.UtcNow,
            "STARTING", 0, false, null);
        Event($"starting pid={process.Id} exe={_status.ExecutablePath} version={_status.Version}");
        Update("STARTING", 0, false);
    }

    internal static void Update(string state, int codexPid, bool visible, string? error = null,
        IReadOnlyList<WindowPlacementStatus>? windows = null)
    {
        lock (Gate)
        {
            if (_status is null) return;
            _status = _status with { UpdatedUtc = DateTime.UtcNow, State = state,
                CodexProcessId = codexPid, OverlayVisible = visible, Error = error, Windows = windows };
            try
            {
                Directory.CreateDirectory(DirectoryPath);
                var temporary = StatusPath + "." + Environment.ProcessId + ".tmp";
                File.WriteAllText(temporary, JsonSerializer.Serialize(_status));
                File.Move(temporary, StatusPath, overwrite: true);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static void Refresh(string state,int codexPid,bool visible,string? error,
        IReadOnlyList<WindowPlacementStatus> windows)
    {
        lock(Gate)
        {
            if(_status is null)return;
            var candidate=_status with{UpdatedUtc=DateTime.UtcNow,State=state,CodexProcessId=codexPid,
                OverlayVisible=visible,Error=error,Windows=windows};
            if(RuntimePublicationPolicy.ShouldPublish(_status,candidate))Update(state,codexPid,visible,error,windows);
        }
    }

    internal static void Event(string message)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(DirectoryPath);
                var path = Path.Combine(DirectoryPath, "lifecycle.log");
                if (File.Exists(path) && new FileInfo(path).Length > 1024 * 1024)
                    File.Move(path, path + ".1", overwrite: true);
                File.AppendAllText(path, $"{DateTimeOffset.Now:o} {message}{Environment.NewLine}");
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static RuntimeStatus? Read()
    {
        try { return JsonSerializer.Deserialize<RuntimeStatus>(File.ReadAllText(StatusPath)); }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    internal static bool IsLive(RuntimeStatus? status)
    {
        if (status is null || status.State is "STOPPED" or "FAILED") return false;
        try
        {
            using var process = Process.GetProcessById(status.ProcessId);
            return !process.HasExited && process.ProcessName.Equals("CodexStatusbar", StringComparison.OrdinalIgnoreCase)
                && process.StartTime.ToUniversalTime() == status.ProcessStartedUtc
                && string.Equals(process.MainModule?.FileName, status.ExecutablePath, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception failure) when (failure is ArgumentException or InvalidOperationException
            or System.ComponentModel.Win32Exception) { return false; }
    }
}
