namespace CodexStatusbar;

internal sealed record WindowSessionBinding(long WindowHandle, int ProcessId, string ThreadId);

/// <summary>In-memory, per-HWND session choices. This type has no Win32 or persistence side effects.</summary>
internal sealed class WindowSessionBindings
{
    private readonly Dictionary<long, WindowSessionBinding> _bindings = new();

    public void Bind(long windowHandle, int processId, StateThreadRecord thread)
    {
        ArgumentNullException.ThrowIfNull(thread);
        if (windowHandle == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(windowHandle));
        }

        if (processId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(processId));
        }

        if (string.IsNullOrWhiteSpace(thread.Id))
        {
            throw new ArgumentException("A bound thread must have an id.", nameof(thread));
        }

        _bindings[windowHandle] = new WindowSessionBinding(windowHandle, processId, thread.Id);
    }

    public WindowSessionBinding? Resolve(long windowHandle, int processId)
    {
        return _bindings.TryGetValue(windowHandle, out var binding)
            && binding.ProcessId == processId
                ? binding
                : null;
    }

    public bool Unbind(long windowHandle) => _bindings.Remove(windowHandle);

    /// <summary>Removes bindings for closed HWNDs and handles whose owning PID has changed.</summary>
    public void RetainWindows(IEnumerable<(long WindowHandle, int ProcessId)> windows)
    {
        ArgumentNullException.ThrowIfNull(windows);
        var liveWindows = windows.ToHashSet();
        foreach (var binding in _bindings.Values.ToArray())
        {
            if (!liveWindows.Contains((binding.WindowHandle, binding.ProcessId)))
            {
                _bindings.Remove(binding.WindowHandle);
            }
        }
    }
}

internal sealed record WindowSessionBindingCheck(string Name, bool Passed, string Detail);

/// <summary>Pure regression checks for the production HWND-to-thread binding model.</summary>
internal static class WindowSessionBindingsTests
{
    public static IReadOnlyList<WindowSessionBindingCheck> Evaluate()
    {
        var checks = new List<WindowSessionBindingCheck>();
        var bindings = new WindowSessionBindings();
        var threadA = Thread("thread-a");
        var threadB = Thread("thread-b");
        var threadC = Thread("thread-c");

        bindings.Bind(101, 1001, threadA);
        bindings.Bind(202, 2002, threadB);
        Check(
            checks,
            "two HWNDs keep independent thread bindings",
            bindings.Resolve(101, 1001)?.ThreadId == threadA.Id
                && bindings.Resolve(202, 2002)?.ThreadId == threadB.Id);

        bindings.Bind(101, 1001, threadC);
        Check(
            checks,
            "switching one HWND leaves the other binding unchanged",
            bindings.Resolve(101, 1001)?.ThreadId == threadC.Id
                && bindings.Resolve(202, 2002)?.ThreadId == threadB.Id);

        _ = bindings.Unbind(101);
        Check(
            checks,
            "unbinding one HWND leaves the other binding unchanged",
            bindings.Resolve(101, 1001) is null
                && bindings.Resolve(202, 2002)?.ThreadId == threadB.Id);

        bindings.Bind(101, 1001, threadA);
        Check(
            checks,
            "a PID mismatch never resolves a stale HWND binding",
            bindings.Resolve(101, 9999) is null
                && bindings.Resolve(101, 1001)?.ThreadId == threadA.Id);

        bindings.RetainWindows([(101, 9999), (202, 2002)]);
        Check(
            checks,
            "retaining live HWND/PID pairs clears PID changes but keeps other windows",
            bindings.Resolve(101, 9999) is null
                && bindings.Resolve(101, 1001) is null
                && bindings.Resolve(202, 2002)?.ThreadId == threadB.Id);

        bindings.RetainWindows([(101, 9999)]);
        Check(
            checks,
            "retaining live windows clears closed HWNDs",
            bindings.Resolve(202, 2002) is null
                && bindings.Resolve(101, 9999) is null);

        return checks;
    }

    private static StateThreadRecord Thread(string id) => new(id, null, null, 0, 0);

    private static void Check(List<WindowSessionBindingCheck> checks, string name, bool passed) =>
        checks.Add(new WindowSessionBindingCheck(name, passed, passed ? "" : "binding state did not match expectation"));
}
