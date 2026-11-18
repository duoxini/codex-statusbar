using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace CodexStatusbar;

/// <summary>
/// Resolves a Codex top-level window to a conversation by matching its root document title to
/// supplied session metadata. UI Automation is read on a worker so window polling never blocks UI.
/// </summary>
internal sealed class AutoWindowSessionResolver : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(350);
    private readonly object _sync = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _worker;
    private IReadOnlyList<CodexWindowTarget> _windows = [];
    private IReadOnlyList<StateThreadRecord> _candidateSource = Array.Empty<StateThreadRecord>();
    private IReadOnlyDictionary<string, IReadOnlyList<StateThreadRecord>> _candidateRowsByTitle =
        new Dictionary<string, IReadOnlyList<StateThreadRecord>>(StringComparer.Ordinal);
    private IReadOnlySet<FollowedThreadIdentity>? _followedThreads;
    private IReadOnlyDictionary<string, StateThreadRecord?> _titleIndex =
        new Dictionary<string, StateThreadRecord?>(StringComparer.Ordinal);
    private readonly Dictionary<long, AutomationElement> _documents = new();
    private readonly Dictionary<long, string> _titles = new();
    private readonly Dictionary<long, StateThreadRecord> _resolved = new();
    private readonly Dictionary<long,DesktopSurfaceScan> _surfaces=new();
    private bool _disposed;

    internal AutoWindowSessionResolver() => _worker = Task.Run(() => PollAsync(_stop.Token));

    /// <summary>Updates the current windows and candidate metadata without performing UIA calls.</summary>
    internal void Refresh(
        IReadOnlyList<CodexWindowTarget> windows,
        IReadOnlyList<StateThreadRecord> candidates,
        IReadOnlySet<FollowedThreadIdentity>? followedThreads = null)
    {
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(candidates);
        lock (_sync)
        {
            if (_disposed) return;
            var nextWindows = windows.ToArray();
            var liveHandles = nextWindows.Select(WindowHandle).ToHashSet();
            var windowSetChanged = !_windows.Select(WindowHandle).ToHashSet().SetEquals(liveHandles);
            _windows = nextWindows;
            foreach (var hwnd in _documents.Keys.Where(hwnd => !liveHandles.Contains(hwnd)).ToArray())
                _documents.Remove(hwnd);
            foreach (var hwnd in _titles.Keys.Where(hwnd => !liveHandles.Contains(hwnd)).ToArray())
                _titles.Remove(hwnd);
            foreach (var hwnd in _resolved.Keys.Where(hwnd => !liveHandles.Contains(hwnd)).ToArray())
                _resolved.Remove(hwnd);
            foreach(var hwnd in _surfaces.Keys.Where(hwnd=>!liveHandles.Contains(hwnd)).ToArray())_surfaces.Remove(hwnd);

            // The coordinator publishes immutable catalog snapshots. Reuse the index while that
            // exact snapshot remains current; rebuild only when the catalog reference changes.
            var catalogChanged = !ReferenceEquals(candidates, _candidateSource);
            var followedChanged = !SetEquals(_followedThreads, followedThreads);
            _followedThreads = followedThreads;
            if (catalogChanged)
            {
                _candidateSource = candidates;
                _titleIndex = BuildTitleIndex(candidates);
                _candidateRowsByTitle = candidates.GroupBy(candidate => candidate.DisplayName, StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => (IReadOnlyList<StateThreadRecord>)group.ToArray(), StringComparer.Ordinal);
            }

            // A changed candidate catalog can invalidate an otherwise unchanged title immediately.
            if (catalogChanged || windowSetChanged || followedChanged)
            {
                _resolved.Clear();
                foreach (var (hwnd, title) in _titles)
                    if (!IsUnsupportedDot(hwnd)&&TryResolveTitle(title, _titleIndex, _candidateRowsByTitle, _followedThreads, out var thread)) _resolved[hwnd] = thread;
            }
        }
    }

    internal StateThreadRecord? Resolve(long hwnd)
    {
        lock (_sync) return _resolved.GetValueOrDefault(hwnd);
    }
    internal DesktopSurfaceScan? ReadSurface(long hwnd){lock(_sync)return _surfaces.GetValueOrDefault(hwnd);}
    internal bool IsUnsupportedDot(long hwnd){lock(_sync)return _surfaces.GetValueOrDefault(hwnd)?.UnsupportedDot==true;}
    internal bool HasUnsupportedDot {get{lock(_sync)return _surfaces.Values.Any(s=>s.UnsupportedDot);}}

    /// <summary>Returns the latest root-document title read for this HWND, for diagnostics.</summary>
    internal string? ReadTitle(long hwnd)
    {
        lock (_sync) return _titles.GetValueOrDefault(hwnd);
    }

    internal static bool TryResolveTitle(
        string? title,
        IReadOnlyList<StateThreadRecord> candidates,
        out StateThreadRecord thread)
    {
        return TryResolveTitle(title, BuildTitleIndex(candidates), out thread);
    }

    internal static bool TryResolveTitle(
        string? title,
        IReadOnlyDictionary<string, StateThreadRecord?> titleIndex,
        IReadOnlyDictionary<string, IReadOnlyList<StateThreadRecord>>? candidateRowsByTitle,
        IReadOnlySet<FollowedThreadIdentity>? followedThreads,
        out StateThreadRecord thread)
    {
        if (TryResolveTitle(title, titleIndex, out thread)) return true;
        thread = null!;
        if (string.IsNullOrWhiteSpace(title) || followedThreads is null || candidateRowsByTitle is null
            || !titleIndex.TryGetValue(title, out var match) || match is not null) return false;
        if (!candidateRowsByTitle.TryGetValue(title, out var rows)) return false;
        var candidates = rows.Where(candidate => followedThreads.Contains(new(candidate.HostId, candidate.Id)))
            .DistinctBy(candidate => new FollowedThreadIdentity(candidate.HostId, candidate.Id)).ToArray();
        if (candidates is not { Length: 1 }) return false;
        thread = candidates[0];
        return true;
    }

    internal static Dictionary<string, StateThreadRecord?> BuildTitleIndex(
        IReadOnlyList<StateThreadRecord> candidates)
    {
        var index = new Dictionary<string, StateThreadRecord?>(StringComparer.Ordinal);
        foreach (var candidate in candidates)
        {
            var displayName = candidate.DisplayName;
            if (!index.TryGetValue(displayName, out var existing))
            {
                index.Add(displayName, candidate);
            }
            else if (existing is not null
                && !string.Equals(existing.Id, candidate.Id, StringComparison.Ordinal))
            {
                // A null value marks a display name shared by different thread IDs.
                index[displayName] = null;
            }
        }
        return index;
    }

    internal static bool TryResolveTitle(
        string? title,
        IReadOnlyDictionary<string, StateThreadRecord?> titleIndex,
        out StateThreadRecord thread)
    {
        thread = null!;
        if (string.IsNullOrWhiteSpace(title)
            || !titleIndex.TryGetValue(title, out var match)
            || match is null) return false;
        thread = match;
        return true;
    }

    private async Task PollAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            CodexWindowTarget[] windows;
            lock (_sync)
            {
                windows = _windows.ToArray();
            }

            var liveHandles = windows.Select(WindowHandle).ToHashSet();
            lock (_sync)
            {
                foreach (var hwnd in _documents.Keys.Where(hwnd => !liveHandles.Contains(hwnd)).ToArray())
                    _documents.Remove(hwnd);
                foreach (var hwnd in _titles.Keys.Where(hwnd => !liveHandles.Contains(hwnd)).ToArray())
                    _titles.Remove(hwnd);
                foreach (var hwnd in _resolved.Keys.Where(hwnd => !liveHandles.Contains(hwnd)).ToArray())
                    _resolved.Remove(hwnd);
                foreach(var hwnd in _surfaces.Keys.Where(hwnd=>!liveHandles.Contains(hwnd)).ToArray())_surfaces.Remove(hwnd);
            }

            foreach (var target in windows)
            {
                if (stop.IsCancellationRequested) break;
                var hwnd = WindowHandle(target);
                try
                {
                    var document = GetRootDocument(hwnd);
                    if (document is null)
                    {
                        ClearResult(hwnd, clearDocument: true);
                        continue;
                    }

                    string title;DesktopSurfaceScan surface;
                    try
                    {
                        // Read Name each pass: a conversation switch updates the same root document.
                        title = document.Current.Name;
                        try{surface=DesktopSurfaceClassifier.Read(document);}
                        catch(Exception error) when(IsAutomationFailure(error))
                        {surface=new(false,"unknown",null,0);}
                    }
                    catch (Exception error) when (IsAutomationFailure(error))
                    {
                        ClearResult(hwnd, clearDocument: true);
                        continue;
                    }

                    lock (_sync)
                    {
                        if (!_windows.Any(window => WindowHandle(window) == hwnd)) continue;
                        _titles[hwnd] = title;
                        surface=DesktopSurfaceClassifier.Merge(_surfaces.GetValueOrDefault(hwnd),surface);
                        _surfaces[hwnd]=surface;
                        _resolved.Remove(hwnd); // Title changes never retain a stale binding.
                        if (!surface.UnsupportedDot&&TryResolveTitle(title, _titleIndex, _candidateRowsByTitle, _followedThreads, out var thread)) _resolved[hwnd] = thread;
                    }
                }
                catch (Exception error) when (IsAutomationFailure(error))
                {
                    ClearResult(hwnd, clearDocument: true);
                }
            }

            try { await Task.Delay(PollInterval, stop).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private AutomationElement? GetRootDocument(long hwnd)
    {
        lock (_sync)
            if (_documents.TryGetValue(hwnd, out var cached)) return cached;

        var root = AutomationElement.FromHandle(new IntPtr(hwnd));
        var documentCondition = new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document),
            new PropertyCondition(AutomationElement.AutomationIdProperty, "RootWebArea"));
        // The HWND root is a Window. Search its descendants for the app-level WebView document;
        // using this HWND-scoped search avoids matching documents in another Codex top-level window.
        var element = root.FindFirst(TreeScope.Descendants, documentCondition);
        if (element is null) return null;

        lock (_sync)
        {
            if (_windows.Any(window => WindowHandle(window) == hwnd)) _documents[hwnd] = element;
        }
        return element;
    }

    private void ClearResult(long hwnd, bool clearDocument)
    {
        lock (_sync)
        {
            _titles.Remove(hwnd);
            _resolved.Remove(hwnd);
            // Temporary provider loss must not flash empty metrics onto an already identified Dot.
            // A verified normal composer or removal of this HWND clears this suppression.
            if(_surfaces.GetValueOrDefault(hwnd)?.UnsupportedDot!=true)_surfaces.Remove(hwnd);
            if (clearDocument) _documents.Remove(hwnd);
        }
    }

    private static long WindowHandle(CodexWindowTarget target) => target.HostWindow.Handle.ToInt64();

    private static bool SetEquals(IReadOnlySet<FollowedThreadIdentity>? left, IReadOnlySet<FollowedThreadIdentity>? right) =>
        left is null ? right is null : right is not null && left.SetEquals(right);

    private static bool IsAutomationFailure(Exception error) =>
        error is ElementNotAvailableException or COMException or InvalidOperationException
            or UnauthorizedAccessException or ArgumentException;

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _windows = [];
            _candidateSource = Array.Empty<StateThreadRecord>();
            _candidateRowsByTitle = new Dictionary<string, IReadOnlyList<StateThreadRecord>>(StringComparer.Ordinal);
            _titleIndex = new Dictionary<string, StateThreadRecord?>(StringComparer.Ordinal);
            _documents.Clear();
            _titles.Clear();
            _resolved.Clear();
            _surfaces.Clear();
        }
        _stop.Cancel();
        try { _worker.Wait(TimeSpan.FromMilliseconds(100)); }
        catch (AggregateException) { }
        _stop.Dispose();
    }
}
