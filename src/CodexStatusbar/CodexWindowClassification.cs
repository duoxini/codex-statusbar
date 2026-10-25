namespace CodexStatusbar;

internal sealed record WindowCandidateFacts(
    IntPtr Handle,
    uint ProcessId,
    bool IsCodexProcess,
    bool IsVisible,
    bool IsMinimized,
    IntPtr OwnerHandle,
    long ExtendedStyle,
    IntRect Bounds,
    string ClassName);

internal sealed record CodexWindowCandidateSelection(WindowCandidateFacts Host);

internal static class CodexWindowClassifier
{
    internal const long WsExToolWindow = 0x00000080L;
    internal const long WsExLayered = 0x00080000L;
    private const string ChromiumTopLevelClass = "Chrome_WidgetWin_1";

    public static CodexWindowCandidateSelection? Select(
        IReadOnlyList<WindowCandidateFacts> candidates,
        IntPtr foregroundHandle)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var foreground = candidates.FirstOrDefault(item => item.Handle == foregroundHandle);
        if (foreground is null || !foreground.IsCodexProcess || !foreground.IsVisible)
        {
            return null;
        }

        var sameProcess = candidates
            .Where(item => item.ProcessId == foreground.ProcessId && item.IsCodexProcess)
            .ToArray();
        // A foreground top-level Codex window is the exact host the user is working in. Prefer it
        // over a larger sibling window so switching between multiple Codex windows rebinds the strip
        // to the right one. Auxiliary Chromium surfaces still fall back to the largest real host.
        var host = IsHost(foreground)
            ? foreground
            : SelectLargestHost(sameProcess);
        if (host is null)
        {
            return null;
        }

        return new CodexWindowCandidateSelection(host);
    }

    public static CodexWindowCandidateSelection? SelectAny(
        IReadOnlyList<WindowCandidateFacts> candidates,
        uint expectedProcessId)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        if (expectedProcessId == 0)
        {
            return null;
        }

        var host = SelectLargestHost(candidates.Where(item =>
            item.ProcessId == expectedProcessId && item.IsCodexProcess));
        return host is null ? null : new CodexWindowCandidateSelection(host);
    }

    private static WindowCandidateFacts? SelectLargestHost(IEnumerable<WindowCandidateFacts> candidates) =>
        candidates
            .Where(IsHost)
            .OrderByDescending(Area)
            .ThenBy(item => item.Handle.ToInt64())
            .FirstOrDefault();

    internal static bool IsHost(WindowCandidateFacts item) =>
        item.IsVisible &&
        !item.IsMinimized &&
        item.OwnerHandle == IntPtr.Zero &&
        item.ClassName.Equals(ChromiumTopLevelClass, StringComparison.Ordinal) &&
        item.Bounds.Width >= 500 &&
        item.Bounds.Height >= 400 &&
        (item.ExtendedStyle & (WsExToolWindow | WsExLayered)) == 0;

    private static long Area(WindowCandidateFacts item) =>
        (long)item.Bounds.Width * item.Bounds.Height;
}

internal sealed class WindowClassificationProbeRequest
{
    public IReadOnlyList<WindowClassificationProbeCaseRequest> Cases { get; init; } = [];
}

internal sealed class WindowClassificationProbeCaseRequest
{
    public string Name { get; init; } = string.Empty;
    public long ForegroundHandle { get; init; }
    public IReadOnlyList<WindowCandidateFactsProbe> Candidates { get; init; } = [];
}

internal sealed class WindowCandidateFactsProbe
{
    public long Handle { get; init; }
    public uint ProcessId { get; init; }
    public bool IsCodexProcess { get; init; }
    public bool IsVisible { get; init; }
    public bool IsMinimized { get; init; }
    public long OwnerHandle { get; init; }
    public long ExtendedStyle { get; init; }
    public IntRect Bounds { get; init; }
    public string ClassName { get; init; } = string.Empty;

    public WindowCandidateFacts ToModel() => new(
        new IntPtr(Handle),
        ProcessId,
        IsCodexProcess,
        IsVisible,
        IsMinimized,
        new IntPtr(OwnerHandle),
        ExtendedStyle,
        Bounds,
        ClassName);
}

internal sealed record WindowClassificationProbeCaseResult(
    string Name,
    long? HostHandle);

internal sealed record WindowClassificationProbeResult(
    IReadOnlyList<WindowClassificationProbeCaseResult> Cases);

internal static class WindowClassificationProbe
{
    public static WindowClassificationProbeResult Execute(WindowClassificationProbeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var cases = request.Cases.Select(item =>
        {
            var selection = CodexWindowClassifier.Select(
                item.Candidates.Select(candidate => candidate.ToModel()).ToArray(),
                new IntPtr(item.ForegroundHandle));
            return new WindowClassificationProbeCaseResult(
                item.Name,
                selection?.Host.Handle.ToInt64());
        }).ToArray();

        return new WindowClassificationProbeResult(cases);
    }
}
