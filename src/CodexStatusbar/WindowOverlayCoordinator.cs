namespace CodexStatusbar;

/// <summary>One shared tray controls independent strips resolved from each window's document.</summary>
internal sealed class WindowOverlayCoordinator : IDisposable
{
    private readonly WindowSessionBindings _bindings = new();
    private readonly Dictionary<long, BoundWindowOverlay> _overlays = new();
    private readonly Dictionary<long, int> _processIds = new();
    private readonly Dictionary<long, StateThreadRecord> _threadRecords = new();
    private readonly string _sessionRoot;
    private readonly OverlaySettings _settings;
    private readonly DebugDiagnostics _debug;
    private readonly CloudMetricsMonitor? _cloudMetrics;
    private readonly AutoWindowSessionResolver _automatic = new();
    private IReadOnlyList<StateThreadRecord> _candidates = [];
    private long _lastCatalogRead;
    private int _catalogReadPending;
    private bool _disposed;

    public bool AnyVisible => _overlays.Values.Any(overlay => overlay.Visible);
    public bool HasReadyPlacement => _automatic.HasUnsupportedDot || _overlays.Values.Any(overlay => overlay.HasReadyPlacement);
    internal IReadOnlyList<WindowPlacementStatus> Placements => _overlays.Values.Select(o => o.Placement).ToArray();

    internal WindowOverlayCoordinator(string sessionRoot, OverlaySettings settings, DebugDiagnostics debug,
        CloudMetricsMonitor? cloudMetrics = null)
    {
        _sessionRoot = sessionRoot;
        _settings = settings;
        _debug = debug;
        _cloudMetrics = cloudMetrics;
    }

    internal WindowSessionBinding? Resolve(long hwnd, int pid)
    {
        var binding = _bindings.Resolve(hwnd, pid);
        return binding?.ThreadId == _automatic.Resolve(hwnd)?.Id ? binding : null;
    }
    internal StateThreadRecord? ResolveThread(long hwnd, int pid) => Resolve(hwnd, pid) is not null
        && _threadRecords.TryGetValue(hwnd, out var thread) ? thread : null;

    internal void Bind(CodexWindowTarget target, int pid, StateThreadRecord thread)
    {
        var hwnd = target.HostWindow.Handle.ToInt64();
        _threadRecords[hwnd] = thread; // Names can change without changing the conversation identity.
        if (Resolve(hwnd, pid)?.ThreadId == thread.Id
            && _overlays.TryGetValue(hwnd, out var current) && current.ThreadId == thread.Id) return;
        _bindings.Bind(hwnd, pid, thread);
        _processIds[hwnd] = pid;
        _threadRecords[hwnd] = thread;
        Func<TokenSnapshot?>? cloud = thread.HostId == "durable"
            ? () => _cloudMetrics?.GetSnapshot(thread.Id) : null;
        if (_overlays.TryGetValue(hwnd, out var existing))
            existing.SwitchThread(thread.Id, cloud);
        else
            _overlays[hwnd] = new BoundWindowOverlay(target, thread.Id, _sessionRoot, _settings, _debug, cloud);
        _debug.Event($"window binding: HWND {hwnd:X}, PID {pid}, thread {thread.Id}");
    }

    internal void Unbind(long hwnd)
    {
        if (_overlays.Remove(hwnd, out var overlay)) overlay.Dispose();
        _processIds.Remove(hwnd);
        _threadRecords.Remove(hwnd);
        _bindings.Unbind(hwnd);
    }

    internal void Tick(IReadOnlyList<CodexWindowTarget> windows, bool hidden, OverlayThemePalette palette,
        IReadOnlySet<FollowedThreadIdentity>? followedThreads = null)
    {
        if (windows.Count > 0)
        {
            var missingTitle = windows.Any(window =>
                !string.IsNullOrWhiteSpace(_automatic.ReadTitle(window.HostWindow.Handle.ToInt64()))
                && _automatic.Resolve(window.HostWindow.Handle.ToInt64()) is null);
            RefreshCatalog(missingTitle);
        }
        _automatic.Refresh(windows, Volatile.Read(ref _candidates), followedThreads);
        foreach (var (hwnd, pid) in _processIds.ToArray())
        {
            if (!CodexWindowLocator.IsLiveCodexWindow(hwnd, pid)) Unbind(hwnd);
        }
        var anyCodexForeground = CodexWindowLocator.TryGetForegroundCodexTarget(out _);
        var visible = windows.ToDictionary(window => window.HostWindow.Handle.ToInt64());
        foreach (var target in windows)
        {
            var thread = _automatic.Resolve(target.HostWindow.Handle.ToInt64());
            if (thread is not null)
            {
                GetWindowThreadProcessId(target.HostWindow.Handle, out var pid);
                Bind(target, checked((int)pid), thread);
            }
            else if (_settings.PositionMode == OverlayPositionMode.TopBar)
            {
                // Header geometry and account quotas do not require a conversation match.
                // Discard old conversation data immediately on Settings/Home/ambiguous titles.
                var hwnd = target.HostWindow.Handle.ToInt64();
                GetWindowThreadProcessId(target.HostWindow.Handle, out var pid);
                Func<TokenSnapshot?> waiting = () => _cloudMetrics?.GetWaitingSnapshot();
                if (_overlays.TryGetValue(hwnd, out var overlay))
                    overlay.SwitchThread(CloudMetricsMonitor.UnboundThreadId, waiting);
                else
                    _overlays[hwnd] = new BoundWindowOverlay(target, CloudMetricsMonitor.UnboundThreadId,
                        _sessionRoot, _settings, _debug, waiting);
                _processIds[hwnd] = checked((int)pid);
            }
        }
        foreach (var (hwnd, overlay) in _overlays)
        {
            overlay.SetSurfaceSuppressed(_automatic.IsUnsupportedDot(hwnd));
            if (visible.TryGetValue(hwnd, out var target)
                && (_settings.PositionMode == OverlayPositionMode.TopBar || _automatic.Resolve(hwnd) is not null))
                overlay.Tick(target, hidden, anyCodexForeground, palette);
            else
                overlay.Hide(visible.ContainsKey(hwnd) ? "conversation not resolved" : "host not visible or minimized");
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _automatic.Dispose();
        foreach (var hwnd in _overlays.Keys.ToArray()) Unbind(hwnd);
    }

    private void RefreshCatalog(bool missingTitle)
    {
        // New/renamed conversations still get the previous 2 s discovery cadence. Resolved idle
        // windows do not need to rescan every rollout path that often.
        var interval = _candidates.Count == 0 || missingTitle ? 2000 : 10000;
        if (Environment.TickCount64 - _lastCatalogRead < interval
            || Interlocked.CompareExchange(ref _catalogReadPending, 1, 0) != 0) return;
        _lastCatalogRead = Environment.TickCount64;
        _ = Task.Run(() =>
        {
            try
            {
                var candidates = StateDatabase.TryReadRecentThreads(
                    StateDatabase.ResolvePathForSessionsRoot(_sessionRoot), int.MaxValue)
                    .Concat(_cloudMetrics?.GetThreads() ?? CloudSessionCatalog.Load())
                    .Select(thread => thread with { TokensUsed = 0, RecencyAtMs = 0 })
                    .OrderBy(thread => thread.HostId, StringComparer.Ordinal)
                    .ThenBy(thread => thread.Id, StringComparer.Ordinal).ToArray();
                // Token/recency updates are not catalog changes. Preserve the immutable reference
                // so the title resolver can reuse its index.
                if (!_disposed && !Volatile.Read(ref _candidates).SequenceEqual(candidates))
                    Volatile.Write(ref _candidates, candidates);
            }
            finally { Interlocked.Exchange(ref _catalogReadPending, 0); }
        });
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
}
