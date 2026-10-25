using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;

namespace CodexStatusbar;

internal sealed record RecoveryWindow(string LogonKey, DateTime StartedUtc, int Attempts);

/// <summary>Periodic crash recovery respects an explicit Exit for this Windows logon.</summary>
internal static class ScheduledLaunchPolicy
{
    private static readonly Lazy<string> CurrentLogon = new(ReadLogonKey);
    private static string PausePath => Path.Combine(RuntimeDiagnostics.DirectoryPath, "paused-logon.txt");
    private static string RecoveryPath => Path.Combine(RuntimeDiagnostics.DirectoryPath, "recovery.json");

    internal static bool IsPaused => ReadText(PausePath)?.Trim() == CurrentLogon.Value;
    internal static bool MayAttempt(RecoveryWindow? window, string key, DateTime now) =>
        window is null || window.LogonKey != key || now < window.StartedUtc
        || now - window.StartedUtc >= TimeSpan.FromMinutes(10) || window.Attempts < 4;

    internal static bool MayLaunchScheduled()
    {
        if (IsPaused) return false;
        return MayAttempt(ReadWindow(), CurrentLogon.Value, DateTime.UtcNow);
    }

    internal static void Begin(bool scheduled)
    {
        Directory.CreateDirectory(RuntimeDiagnostics.DirectoryPath);
        if (!scheduled) ClearPause();
        var now = DateTime.UtcNow;
        var previous = scheduled ? ReadWindow() : null;
        var attempts = previous is not null && previous.LogonKey == CurrentLogon.Value
            && now >= previous.StartedUtc && now - previous.StartedUtc < TimeSpan.FromMinutes(10)
            ? previous.Attempts + 1 : 1;
        var state = new RecoveryWindow(CurrentLogon.Value,
            attempts > 1 ? previous!.StartedUtc : now, attempts);
        File.WriteAllText(RecoveryPath, JsonSerializer.Serialize(state));
    }

    internal static void Pause()
    {
        Directory.CreateDirectory(RuntimeDiagnostics.DirectoryPath);
        File.WriteAllText(PausePath, CurrentLogon.Value);
        RuntimeDiagnostics.Event("automatic recovery paused until manual start or next Windows logon");
    }

    internal static void ClearPause()
    {
        if (File.Exists(PausePath)) File.Delete(PausePath);
        if (File.Exists(RecoveryPath)) File.Delete(RecoveryPath);
    }

    private static string? ReadText(string path)
    {
        try { return File.ReadAllText(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }
    private static RecoveryWindow? ReadWindow()
    {
        try { return JsonSerializer.Deserialize<RecoveryWindow>(ReadText(RecoveryPath) ?? "null"); }
        catch (JsonException) { return null; }
    }

    private static string ReadLogonKey()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var statistics = new byte[64];
        if (!GetTokenInformation(identity.AccessToken.DangerousGetHandle(), 10 /* TokenStatistics */,
                statistics, statistics.Length, out var returned) || returned < 16)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        var luid = new Luid { Low = BitConverter.ToUInt32(statistics, 8), High = BitConverter.ToInt32(statistics, 12) };
        var result = LsaGetLogonSessionData(ref luid, out var data);
        if (result != 0) throw new InvalidOperationException($"Cannot identify Windows logon: 0x{result:X8}");
        try
        {
            var logon = Marshal.PtrToStructure<LogonData>(data);
            return $"{identity.User!.Value}:{luid.High:X8}{luid.Low:X8}:{logon.LogonTime}";
        }
        finally { LsaFreeReturnBuffer(data); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Luid { public uint Low; public int High; }
    [StructLayout(LayoutKind.Sequential)] private struct UnicodeString { public ushort Length, MaximumLength; public IntPtr Buffer; }
    [StructLayout(LayoutKind.Sequential)] private struct LogonData
    {
        public uint Size; public Luid LogonId;
        public UnicodeString UserName, LogonDomain, AuthenticationPackage;
        public uint LogonType, Session; public IntPtr Sid; public long LogonTime;
    }
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int informationClass, byte[] information, int length, out int returned);
    [DllImport("secur32.dll")] private static extern uint LsaGetLogonSessionData(ref Luid logonId, out IntPtr data);
    [DllImport("secur32.dll")] private static extern uint LsaFreeReturnBuffer(IntPtr data);
}
