using System.Diagnostics;
using System.Text.Json;

namespace CodexStatusbar;

/// <summary>Reads the current signed-in account's official limits, without starting any thread/turn.</summary>
internal sealed class AccountQuotaMonitor : IDisposable
{
    private AccountQuotaState? _latest;
    private CancellationTokenSource? _stop;
    private Task? _runner;
    private readonly Dictionary<string, (TokenSnapshot Input, AccountQuotaState Quota, TokenSnapshot Output)> _cache = new();

    internal void Start(string executable)
    {
        if (_runner is not null || !File.Exists(executable)) return;
        _stop = new CancellationTokenSource();
        var token = _stop.Token;
        _runner = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                Volatile.Write(ref _latest, await FetchAsync(executable, token).ConfigureAwait(false));
                try { await Task.Delay(TimeSpan.FromSeconds(30), token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }, token);
    }

    internal TokenSnapshot Apply(TokenSnapshot snapshot)
    {
        var quota = Volatile.Read(ref _latest);
        if (quota is null) return snapshot;
        var decorated = quota.Apply(snapshot, DateTime.UtcNow);
        if (ReferenceEquals(decorated, snapshot)) return snapshot;
        lock (_cache)
        {
            if (_cache.TryGetValue(snapshot.ThreadId, out var previous)
                && ReferenceEquals(previous.Input, snapshot) && ReferenceEquals(previous.Quota, quota)
                && previous.Output.FiveHourRateLimit == decorated.FiveHourRateLimit
                && previous.Output.WeeklyRateLimit == decorated.WeeklyRateLimit)
                return previous.Output;
            _cache[snapshot.ThreadId] = (snapshot, quota, decorated);
            return decorated;
        }
    }

    internal static async Task<AccountQuotaState?> FetchAsync(string executable, CancellationToken stop)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var token = deadline.Token;
        using var child = new Process { StartInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        } };
        child.StartInfo.ArgumentList.Add("app-server");
        try
        {
            if (!child.Start()) return null;
            // Drain, but never record or display configuration/authentication diagnostics.
            child.ErrorDataReceived += (_, _) => { };
            child.BeginErrorReadLine();
            await SendAsync(child, new { id = 1, method = "initialize", @params = new
            {
                clientInfo = new { name = "codex_statusbar_quota", version = "1.0" },
                capabilities = new { experimentalApi = true }
            } }, token).ConfigureAwait(false);
            var initialized = false;
            while (!token.IsCancellationRequested)
            {
                var line = await child.StandardOutput.ReadLineAsync(token).ConfigureAwait(false);
                if (line is null) return null;
                using var document = JsonDocument.Parse(line);
                var message = document.RootElement;
                if (!message.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number
                    || !id.TryGetInt32(out var number)) continue;
                if (message.TryGetProperty("error", out _)) return null;
                if (number == 1 && !initialized)
                {
                    initialized = true;
                    await SendAsync(child, new { method = "initialized" }, token).ConfigureAwait(false);
                    await SendAsync(child, new { id = 2, method = "account/rateLimits/read" }, token).ConfigureAwait(false);
                }
                else if (number == 2 && message.TryGetProperty("result", out var result))
                    return AccountQuotaState.Parse(result, DateTime.UtcNow);
            }
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or InvalidOperationException
            or JsonException or System.ComponentModel.Win32Exception or UnauthorizedAccessException) { }
        finally
        {
            try
            {
                if (child.Id > 0 && !child.HasExited)
                {
                    child.StandardInput.Close();
                    if (!child.WaitForExit(250)) child.Kill(); // Only the helper this method started.
                }
            }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        return null;
    }

    private static async Task SendAsync(Process child, object value, CancellationToken stop)
    {
        await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(value).AsMemory(), stop).ConfigureAwait(false);
        await child.StandardInput.FlushAsync(stop).ConfigureAwait(false);
    }

    public void Dispose()
    {
        _stop?.Cancel();
        try { _runner?.Wait(TimeSpan.FromSeconds(1)); } catch (AggregateException) { }
        _runner = null;
        _stop?.Dispose(); _stop = null;
        Volatile.Write(ref _latest, null);
        lock (_cache) _cache.Clear();
    }
}
