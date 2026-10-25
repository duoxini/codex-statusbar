using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text.Json;

namespace CodexStatusbar;

/// <summary>Independent data-only IPC follower. Never issues a turn, ownership, or UI command.</summary>
internal sealed class CloudMetricsMonitor : IDisposable
{
    private readonly CloudMetricsState _state = new();
    private IReadOnlyList<StateThreadRecord> _catalog = [];
    private CancellationTokenSource? _stop;
    private Task? _runner;
    internal AccountQuotaMonitor? AccountQuota { get; set; }
    internal const string UnboundThreadId = "__unbound_header__";
    private readonly TokenSnapshot _waiting = new(UnboundThreadId, "", 0, 0, 0, 0, 0, 0, 0,
        DateTime.UtcNow, Source: "unbound", TpsState: "unbound");
    internal TokenSnapshot GetWaitingSnapshot() => AccountQuota?.Apply(_waiting) ?? _waiting;

    internal IReadOnlyList<StateThreadRecord> GetThreads()
    {
        lock (_state) return _catalog.Concat(_state.GetThreads())
            .GroupBy(thread => thread.Id, StringComparer.Ordinal).Select(group => group.Last()).ToArray();
    }
    internal TokenSnapshot? GetSnapshot(string id)
    {
        TokenSnapshot? snapshot;
        lock (_state) snapshot = _state.GetSnapshot(id);
        return snapshot is null ? null : AccountQuota?.Apply(snapshot) ?? snapshot;
    }

    internal void Start()
    {
        if (_runner is not null) return;
        lock (_state) _catalog = CloudSessionCatalog.Load();
        _stop = new CancellationTokenSource();
        _runner = RunAsync(_stop.Token);
    }

    internal void Stop()
    {
        _stop?.Cancel();
        try { _runner?.Wait(TimeSpan.FromSeconds(1)); } catch (AggregateException) { }
        _runner = null;
        _stop?.Dispose();
        _stop = null;
        lock (_state) _state.Clear();
    }

    private async Task RunAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            using var pipe = new NamedPipeClientStream(".", "codex-ipc", PipeDirection.InOut, PipeOptions.Asynchronous);
            var subscriptions = new HashSet<string>(StringComparer.Ordinal);
            var lastResync = new Dictionary<string, DateTime>(StringComparer.Ordinal);
            string? clientId = null;
            try
            {
                await pipe.ConnectAsync(2500, stop).ConfigureAwait(false);
                await SendAsync(pipe, new { type = "request", requestId = Guid.NewGuid().ToString(),
                    sourceClientId = "codex-statusbar-cloud", version = 0, method = "initialize",
                    @params = new { clientType = "codex-statusbar-cloud" } }, stop).ConfigureAwait(false);
                while (!stop.IsCancellationRequested && pipe.IsConnected)
                {
                    var prefix = new byte[4];
                    await pipe.ReadExactlyAsync(prefix, stop).ConfigureAwait(false);
                    var length = BinaryPrimitives.ReadUInt32LittleEndian(prefix);
                    if (length == 0 || length > 32 * 1024 * 1024) throw new InvalidDataException("Cloud IPC frame size");
                    var payload = new byte[(int)length];
                    await pipe.ReadExactlyAsync(payload, stop).ConfigureAwait(false);
                    using var document = JsonDocument.Parse(payload);
                    var frame = document.RootElement;
                    if (Text(frame, "type") == "response" && Text(frame, "method") == "initialize"
                        && Text(frame, "resultType") == "success" && frame.TryGetProperty("result", out var result))
                    {
                        clientId = Text(result, "clientId");
                        if (clientId is not null)
                        {
                            foreach (var known in _catalog)
                            {
                                subscriptions.Add(known.Id);
                                lastResync[known.Id] = DateTime.UtcNow;
                                await FollowAsync(pipe, clientId, known.Id, true, stop).ConfigureAwait(false);
                            }
                        }
                    }
                    if (clientId is null || Text(frame, "type") != "broadcast"
                        || !frame.TryGetProperty("params", out var parameters)
                        || Text(parameters, "hostId") != "durable") continue;
                    var id = Text(parameters, "conversationId");
                    if (string.IsNullOrWhiteSpace(id)) continue;
                    if (Text(frame, "method") == "thread-stream-following-changed"
                        && Text(frame, "sourceClientId") != clientId
                        && parameters.TryGetProperty("following", out var following) && following.ValueKind == JsonValueKind.True
                        && (subscriptions.Add(id) || !lastResync.TryGetValue(id, out var priorRequest)
                            || DateTime.UtcNow - priorRequest >= TimeSpan.FromSeconds(5)))
                    {
                        lastResync[id] = DateTime.UtcNow;
                        await FollowAsync(pipe, clientId, id, true, stop).ConfigureAwait(false);
                    }
                    if (Text(frame, "method") == "thread-stream-state-changed" && subscriptions.Contains(id))
                    {
                        bool resync;
                        lock (_state) { _state.Process(parameters); resync = _state.NeedsResync(id); }
                        if (resync && (!lastResync.TryGetValue(id, out var requestedAt)
                            || DateTime.UtcNow - requestedAt >= TimeSpan.FromSeconds(5)))
                        {
                            lastResync[id] = DateTime.UtcNow;
                            await FollowAsync(pipe, clientId, id, true, stop).ConfigureAwait(false);
                        }
                    }
                }
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or TimeoutException
                or JsonException or InvalidOperationException or UnauthorizedAccessException) { }
            finally
            {
                // Remove only this connection's followers; never touch another window's subscription.
                if (clientId is not null && pipe.IsConnected)
                {
                    using var cleanup = new CancellationTokenSource(350);
                    foreach (var id in subscriptions)
                    {
                        try { await FollowAsync(pipe, clientId, id, false, cleanup.Token).ConfigureAwait(false); }
                        catch (Exception error) when (error is IOException or OperationCanceledException or InvalidOperationException) { break; }
                    }
                }
                lock (_state) _state.Clear();
            }
            try { await Task.Delay(1500, stop).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private static string? Text(JsonElement value, string name) => value.TryGetProperty(name, out var property)
        && property.ValueKind == JsonValueKind.String ? property.GetString() : null;

    private static Task FollowAsync(Stream pipe, string clientId, string id, bool following, CancellationToken stop) =>
        SendAsync(pipe, new { type = "broadcast", method = "thread-stream-following-changed",
            sourceClientId = clientId, version = 1, @params = new { conversationId = id, hostId = "durable", following } }, stop);

    private static async Task SendAsync(Stream pipe, object message, CancellationToken stop)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(message);
        var prefix = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(prefix, (uint)payload.Length);
        await pipe.WriteAsync(prefix, stop).ConfigureAwait(false);
        await pipe.WriteAsync(payload, stop).ConfigureAwait(false);
        await pipe.FlushAsync(stop).ConfigureAwait(false);
    }

    public void Dispose() => Stop();
}
