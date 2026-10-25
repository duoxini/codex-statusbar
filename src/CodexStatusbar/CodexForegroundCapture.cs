using System.Runtime.InteropServices;

namespace CodexStatusbar;

/// <summary>Observes foreground events only; never changes another window's activation or input.</summary>
internal sealed class CodexForegroundCapture : IDisposable
{
    private readonly WinEventDelegate _callback;
    private IntPtr _hook;
    private int _processId;
    internal IntPtr LastWindow { get; private set; }

    internal CodexForegroundCapture() => _callback = OnForeground;

    internal void Watch(int processId)
    {
        if (_processId != processId)
        {
            DisposeHook();
            _processId = processId;
            LastWindow = IntPtr.Zero;
            if (processId > 0)
                _hook = SetWinEventHook(3, 3, IntPtr.Zero, _callback, (uint)processId, 0, 0);
        }
        CaptureForeground();
    }

    internal CodexWindowTarget? Resolve(IReadOnlyList<CodexWindowTarget> windows)
    {
        CaptureForeground();
        return windows.FirstOrDefault(target => target.HostWindow.Handle == LastWindow);
    }

    private void CaptureForeground()
    {
        if (_processId > 0 && CodexWindowLocator.TryGetForegroundCodexTarget(out var target))
            Remember(target.HostWindow.Handle);
    }

    private void OnForeground(IntPtr hook, uint eventType, IntPtr hwnd, int objectId, int childId, uint threadId, uint time)
    {
        if (eventType == 3) Remember(hwnd);
    }

    private void Remember(IntPtr hwnd)
    {
        if (CodexWindowLocator.IsLiveCodexWindow(hwnd.ToInt64(), _processId)) LastWindow = hwnd;
    }

    public void Dispose()
    {
        DisposeHook();
        _processId = 0;
        LastWindow = IntPtr.Zero;
    }

    private void DisposeHook()
    {
        if (_hook != IntPtr.Zero) UnhookWinEvent(_hook);
        _hook = IntPtr.Zero;
    }

    private delegate void WinEventDelegate(IntPtr hook, uint eventType, IntPtr hwnd, int objectId, int childId, uint threadId, uint time);
    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module, WinEventDelegate callback, uint processId, uint threadId, uint flags);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(IntPtr hook);
}
