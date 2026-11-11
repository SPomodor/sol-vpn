using Sol.Core.Connections;
using Sol.Core.Diagnostics;
using Sol.Core.Profiles;
using Sol.Core.Settings;

namespace Sol.Infrastructure.Agent;

public sealed class AgentConnection : IConnectionService
{
    private readonly AgentSession _session;
    private readonly SystemProxyCoordinator _proxy;
    private readonly Func<UserPreferences> _preferences;
    private readonly SemaphoreSlim _operations = new(1);
    private readonly Action<AgentStatus> _changed;
    private readonly Action<string> _unavailable;
    private bool _ownsProxy;
    private ConnectionRequest? _lastRequest;
    private ConnectionSnapshot _snapshot;
    public ConnectionSnapshot Snapshot => _snapshot;
    public event Action<ConnectionSnapshot>? Changed;
    public bool HasProxyConflict => _proxy.HasConflict;
    public bool HasProxyRecovery => _proxy.HasRecovery;
    public ControllerAccess? Controller => null; // Privileged mihomo controller credentials never leave the service.
    public IReadOnlyList<string> RecentLogs => _session.State.EngineLogs;
    public AgentConnection(AgentSession session, SystemProxyCoordinator proxy, Func<UserPreferences> preferences)
    {
        _session = session;_proxy = proxy;_preferences = preferences;_snapshot = SnapshotFor(session.State);
        if (session.State.Connection.Phase == ConnectionPhase.Connected && session.State.Capture == CaptureMode.SystemProxy)
            _ownsProxy = proxy.AdoptOrphanedLease(session.State.MixedPort);
        _changed = state => { var next = SnapshotFor(state);if (_snapshot == next) return;_snapshot = next;Changed?.Invoke(_snapshot); };
        _unavailable = message => { var next = new ConnectionSnapshot(ConnectionPhase.Faulted, Error: message, StateKnown: false);if (_snapshot == next) return;_snapshot = next;Changed?.Invoke(_snapshot); };
        session.Changed += _changed;session.Unavailable += _unavailable;
    }
    private static ConnectionSnapshot SnapshotFor(AgentStatus state) => state.Connection with { Capture = state.Capture, Global = state.Global };
    private void EnsureProxyOwnership()
    {
        if (_proxy.HasLiveForeignOwner) throw new InvalidOperationException("Прокси управляется другим открытым экземпляром SOL. Используйте его для изменения подключения.");
    }
    public Task ConnectAsync(ConnectionRequest request, bool allowProxyReplacement, CancellationToken token) => ApplyAsync(AgentOperation.Connect, request, allowProxyReplacement, token);
    public Task SwitchAsync(ConnectionRequest request, CancellationToken token) => ApplyAsync(AgentOperation.Switch, request, false, token);
    public Task ReconnectAsync(ConnectionRequest request, CancellationToken token) => ApplyAsync(AgentOperation.Reconnect, request, false, token);
    private async Task ApplyAsync(AgentOperation operation, ConnectionRequest request, bool allowReplace, CancellationToken token)
    {
        await _operations.WaitAsync(token).ConfigureAwait(false);
        var owned = _ownsProxy;
        try
        {
            EnsureProxyOwnership();
            await _session.RefreshAsync(token).ConfigureAwait(false);
            var state = _session.State;
            if (state.Connection.Phase == ConnectionPhase.Connected && state.Capture == CaptureMode.SystemProxy)
                owned = _ownsProxy = _proxy.PrepareForAgentSession(true, state.MixedPort);
            else if (state.Connection.Phase is ConnectionPhase.Disconnected or ConnectionPhase.Faulted)
            {
                owned = _ownsProxy = _proxy.PrepareForAgentSession(false, state.MixedPort);
                if (operation == AgentOperation.Switch) operation = AgentOperation.Connect;
            }
            var prefs = _preferences();
            var baseline = _proxy.CurrentSettings;
            if (request.Capture == CaptureMode.SystemProxy && owned && (!_proxy.OwnsCurrentSettings || baseline.Server != $"127.0.0.1:{prefs.MixedPort}"))
                throw new InvalidOperationException("Системный прокси или порт изменился. Отключитесь и подключитесь снова с подтверждением замены.");
            if (request.Capture == CaptureMode.SystemProxy && !owned)
            {
                if (_proxy.HasRecovery)
                    throw new InvalidOperationException($"Запись SOL о системном прокси не совпадает с настройками Windows или портом агента. Состояние агента: {state.Connection.Phase}. Проверьте восстановление сети в диагностике.");
                if (baseline.IsConfigured && !allowReplace)
                    throw new InvalidOperationException($"В Windows включён прокси или PAC без записи SOL (флаги: {baseline.Flags}). Для замены подключитесь вручную и подтвердите её.");
            }
            var applied = false;
            try
            {
                await _session.CommandAsync(operation, new AgentConnect(request, prefs), token).ConfigureAwait(false);
                applied = true;
                // The service confirms listeners before Windows starts sending traffic to them.
                if (request.Capture == CaptureMode.SystemProxy && !owned) { _proxy.Acquire(prefs.MixedPort, allowReplace, baseline);_ownsProxy = true; }
                if (request.Capture != CaptureMode.SystemProxy && _ownsProxy) { _proxy.Restore();_ownsProxy = false; }
                _lastRequest = request;
            }
            catch
            {
                if (!owned && _proxy.OwnsLease) { _proxy.Restore();_ownsProxy = false; }
                if (applied)
                {
                    if (_lastRequest is { } previous) await _session.CommandAsync(AgentOperation.Switch, new AgentConnect(previous, prefs), CancellationToken.None).ConfigureAwait(false);
                    else await _session.CommandAsync(AgentOperation.Disconnect).ConfigureAwait(false);
                }
                throw;
            }
        }
        finally { _operations.Release(); }
    }
    public async Task DisconnectAsync(CancellationToken token = default)
    {
        await _operations.WaitAsync(token).ConfigureAwait(false);
        try
        {
            EnsureProxyOwnership();
            try { await _session.CommandAsync(AgentOperation.Disconnect, token: token).ConfigureAwait(false); }
            finally { if (_proxy.HasRecovery) _proxy.Restore();_ownsProxy = false;_lastRequest = null; }
        }
        finally { _operations.Release(); }
    }
    public async Task RestoreAsync(CancellationToken token = default)
    {
        EnsureProxyOwnership();
        try { await _session.CommandAsync(AgentOperation.Recover, token: token).ConfigureAwait(false); }
        finally { _proxy.Restore();_ownsProxy = false; }
    }
    public async Task<IReadOnlyList<ProxyRuntime>> ReadProxyRuntimeAsync(CancellationToken token)
        => await _session.Client.CallAsync<ProxyRuntime[]>(AgentOperation.Runtime, token: token).ConfigureAwait(false);
    public ValueTask DisposeAsync()
    {
        _session.Changed -= _changed;_session.Unavailable -= _unavailable;
        return ValueTask.CompletedTask; // UI disposal detaches; only an explicit disconnect stops the service-owned session.
    }
}

public sealed class AgentLatencyProbe(AgentSession session) : ILatencyProbe
{
    public async Task ProbeAsync(IReadOnlyList<ProxyProfile> profiles, ServerPingMode mode, string url, int timeoutMs, IProgress<ProfileLatency> progress, CancellationToken token)
    {
        if (profiles.Count == 0) return;
        foreach (var result in await session.Client.CallAsync<ProfileLatency[]>(AgentOperation.Probe, new AgentProbe(profiles.ToArray(), mode, url, timeoutMs), token).ConfigureAwait(false)) progress.Report(result);
    }
    public Task<bool> CheckHttpsAsync(CancellationToken token) => session.Client.CallAsync<bool>(AgentOperation.CheckHttps, token: token);
}
