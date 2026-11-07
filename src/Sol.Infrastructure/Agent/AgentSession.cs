using Sol.Core.Connections;
using Sol.Core.Diagnostics;
using Sol.Core.Routing;

namespace Sol.Infrastructure.Agent;

// UI-side snapshot cache. Polling never resends mutations after an ambiguous transport failure.
public sealed class AgentSession : IAsyncDisposable
{
    public AgentClient Client { get; } = new();
    public AgentStatus State { get; private set; }
    public event Action<AgentStatus>? Changed;
    public event Action<string>? Log;
    public event Action<string>? Unavailable;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _poll;
    private long _lastSequence;
    private Guid _instance;
    private readonly HashSet<Guid> _retired = [];
    private readonly object _gate = new();
    public AgentSession(AgentStatus? initial = null, bool poll = true)
    {
        try { State = initial ?? Client.Call<AgentStatus>(AgentOperation.Status); }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            State = new(new(ConnectionPhase.Disconnected), new(), false, [], false, 1443, "", null, [], [], Guid.Empty, CaptureMode.LocalOnly, 17890);
        }
        _instance = State.InstanceId;
        _lastSequence = State.Logs.LastOrDefault()?.Sequence ?? 0;
        _poll = poll ? Task.Run(PollAsync) : Task.CompletedTask;
    }
    public void Apply(AgentStatus status)
    {
        AgentLog[] logs;
        lock (_gate)
        {
            if (_retired.Contains(status.InstanceId) || status.InstanceId == _instance && status.Revision < State.Revision) return;
            if (status.InstanceId != _instance) { _retired.Add(_instance);_lastSequence = 0;_instance = status.InstanceId; }
            logs = status.Logs.Where(log => log.Sequence > _lastSequence).ToArray();
            _lastSequence = Math.Max(_lastSequence, status.Logs.LastOrDefault()?.Sequence ?? 0);State = status;
            foreach (var log in logs) Log?.Invoke(log.Text);
            Changed?.Invoke(status);
        }
    }
    public async Task RefreshAsync(CancellationToken token = default) => Apply(await Client.CallAsync<AgentStatus>(AgentOperation.Status, token: token).ConfigureAwait(false));
    public async Task CommandAsync(AgentOperation operation, object? payload = null, CancellationToken token = default)
        => Apply(await Client.CallAsync<AgentStatus>(operation, payload, token).ConfigureAwait(false));
    public void Command(AgentOperation operation, object? payload = null) => Apply(Client.Call<AgentStatus>(operation, payload));
    private async Task PollAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        string? previousError = null;
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);deadline.CancelAfter(TimeSpan.FromSeconds(5));
                await RefreshAsync(deadline.Token).ConfigureAwait(false);
                if (previousError is not null) { previousError = null;Log?.Invoke("Связь со службой SOL восстановлена."); }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { break; }
            catch (Exception error)
            {
                var message = "Нет связи со службой SOL: " + error.Message;
                if (message != previousError) { previousError = message;Unavailable?.Invoke(message); }
            }
            try { if (!await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false)) break; }
            catch (OperationCanceledException) { break; }
        }
    }
    public async ValueTask DisposeAsync() { _stop.Cancel();await _poll.ConfigureAwait(false);_stop.Dispose(); }
}

public sealed class AgentGeoCatalog(AgentSession session) : IGeoDataCatalog
{
    public async Task<IReadOnlyList<string>?> GetCachedTagsAsync(bool ip, CancellationToken token)
    {
        var result = await session.Client.CallAsync<System.Text.Json.JsonElement>(AgentOperation.GeoCached, ip, token).ConfigureAwait(false);
        return result.ValueKind == System.Text.Json.JsonValueKind.Null ? null : AgentProtocol.Unpack<string[]>(result);
    }
    public async Task<IReadOnlyList<string>> GetTagsAsync(bool ip, bool update, CancellationToken token)
        => await session.Client.CallAsync<string[]>(AgentOperation.GeoTags, new AgentGeo(ip, update), token).ConfigureAwait(false);
    public async Task<IReadOnlyList<GeoDomainEntry>> GetDomainsAsync(string tag, CancellationToken token)
        => await session.Client.CallAsync<GeoDomainEntry[]>(AgentOperation.GeoDomains, tag, token).ConfigureAwait(false);
}

public sealed class AgentDiagnostics(AgentSession session) : IMihomoDiagnostics
{
    public async Task<EngineReadiness> CheckAsync(int port, string secret, CancellationToken token)
    {
        try { return await session.Client.CallAsync<EngineReadiness>(AgentOperation.EngineCheck, token: token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return new(EngineReadinessStatus.TimedOut); }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { return new(EngineReadinessStatus.Unavailable); }
    }
}
