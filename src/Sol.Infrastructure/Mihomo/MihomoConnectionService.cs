using System.Security.Cryptography;
using Sol.Core.Connections;
using Sol.Core.Engines;
using Sol.Core.Settings;

namespace Sol.Infrastructure.Mihomo;

public sealed class MihomoConnectionService : IConnectionService
{
    private readonly IMihomoEngine _engine;
    private readonly IMihomoControl _control;
    private readonly SystemProxyCoordinator _proxy;
    private readonly Func<UserPreferences> _preferences;
    private readonly Func<bool> _isAdministrator;
    private readonly SemaphoreSlim _operations = new(1);
    private ConnectionRequest? _request;
    private bool _disposed;
    private readonly Func<ConnectionRequest, CancellationToken, Task>? _prepareAssets;
    public ControllerAccess? Controller { get; private set; }
    public ConnectionSnapshot Snapshot { get; private set; } = new(ConnectionPhase.Disconnected);
    public event Action<ConnectionSnapshot>? Changed;
    public bool HasProxyConflict => _proxy.HasConflict;
    public bool HasProxyRecovery => _proxy.HasRecovery;
    public IReadOnlyList<string> RecentLogs => _engine.RecentLogs;

    public MihomoConnectionService(IMihomoEngine engine, IMihomoControl control, SystemProxyCoordinator proxy,
        Func<UserPreferences> preferences, Func<bool> isAdministrator, Func<ConnectionRequest, CancellationToken, Task>? prepareAssets = null)
    {
        _engine = engine; _control = control; _proxy = proxy; _preferences = preferences; _isAdministrator = isAdministrator;
        _prepareAssets = prepareAssets;
        _engine.Changed += EngineChanged;
    }

    public async Task ConnectAsync(ConnectionRequest request, bool allowProxyReplacement, CancellationToken cancellationToken)
    {
        await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { await ConnectCoreAsync(request, allowProxyReplacement, cancellationToken).ConfigureAwait(false); }
        finally { _operations.Release(); }
    }

    private async Task ConnectCoreAsync(ConnectionRequest request, bool allowProxyReplacement, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (request.Capture == CaptureMode.Tun && !_isAdministrator())
            throw new InvalidOperationException("Для TUN запустите SOL от имени администратора. Системные настройки не изменены.");
        var preferences = _preferences();
        preferences.Validate();
        var access = new ControllerAccess(preferences.ControllerPort, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
        var configuration = MihomoConfiguration.Compose(request.Profiles, request.SelectedId,
            new(access.Port, preferences.MixedPort, access.Secret, request.Capture == CaptureMode.Tun, request.Global, request.PreferVpn, request.ZapretRunning), request.Rules, request.DomainSets);
        if (_prepareAssets is not null) await _prepareAssets(request, cancellationToken).ConfigureAwait(false);
        // A bad new configuration must not disconnect a working session.
        await _engine.ValidateAsync(configuration, access.Secret, cancellationToken).ConfigureAwait(false);
        if (_request is not null || _engine.Snapshot.Phase == EnginePhase.Running)
            await DisconnectCoreAsync().ConfigureAwait(false);
        Publish(new(ConnectionPhase.Connecting));
        Controller = access;
        _request = request;
        try
        {
            await _engine.StartAsync(configuration, access.Port, access.Secret, cancellationToken).ConfigureAwait(false);
            await _control.SelectAsync(access.Port, access.Secret, request.Profiles.First(p => p.Id == request.SelectedId).EngineName, cancellationToken).ConfigureAwait(false);
            if (request.Capture == CaptureMode.SystemProxy) _proxy.Acquire(preferences.MixedPort, allowProxyReplacement);
            _request = request;
            var selected = request.Profiles.First(p => p.Id == request.SelectedId);
            Publish(new(ConnectionPhase.Connected, selected.Id, selected.Name));
        }
        catch (Exception error)
        {
            string? recoveryError = null;
            try { await DisconnectCoreAsync().ConfigureAwait(false); }
            catch { recoveryError = " Проверьте восстановление сети в диагностике."; }
            Publish(new(ConnectionPhase.Faulted, Error: PublicError(error) + recoveryError));
            throw new InvalidOperationException(Snapshot.Error);
        }
    }

    public async Task SwitchAsync(ConnectionRequest request, CancellationToken cancellationToken)
    {
        await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        var needsReconnect = false;
        try
        {
            if (Snapshot.Phase != ConnectionPhase.Connected || Controller is null || _request is null) return;
            needsReconnect = _request.Capture != request.Capture || _request.Global != request.Global ||
                _request.PreferVpn != request.PreferVpn || _request.ZapretRunning != request.ZapretRunning ||
                !_request.Profiles.Select(p => p.Id).SequenceEqual(request.Profiles.Select(p => p.Id)) ||
                !_request.Rules.SequenceEqual(request.Rules) || !_request.DomainSets.SequenceEqual(request.DomainSets);
            if (!needsReconnect)
            {
                var selected = request.Profiles.FirstOrDefault(p => p.Id == request.SelectedId) ?? throw new InvalidOperationException("Сервер удалён.");
                await _control.SelectAsync(Controller.Port, Controller.Secret, selected.EngineName, cancellationToken).ConfigureAwait(false);
                _request = request;
                Publish(new(ConnectionPhase.Connected, selected.Id, selected.Name));
            }
            if (needsReconnect) await ConnectCoreAsync(request, allowProxyReplacement: true, cancellationToken).ConfigureAwait(false);
        }
        finally { _operations.Release(); }
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Publish(new(ConnectionPhase.Disconnecting));
            await DisconnectCoreAsync().ConfigureAwait(false);
            Publish(new(ConnectionPhase.Disconnected));
        }
        catch (Exception error) { Publish(new(ConnectionPhase.Faulted, Error: PublicError(error))); throw; }
        finally { _operations.Release(); }
    }

    public async Task RestoreAsync(CancellationToken cancellationToken = default)
    {
        await DisconnectAsync(cancellationToken).ConfigureAwait(false);
        _proxy.Restore(); // Explicit user action may recover a dead owner's journal.
    }

    private async Task DisconnectCoreAsync()
    {
        Exception? failure = null;
        if (_request?.Capture == CaptureMode.Tun && Controller is { } access && _engine.Snapshot.Phase == EnginePhase.Running)
        {
            try { await _control.SetTunAsync(access.Port, access.Secret, false, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception error) { failure = error; }
        }
        try { if (_proxy.OwnsLease) _proxy.Restore(); }
        catch (Exception error) { failure = error; }
        try { await _engine.StopAsync().ConfigureAwait(false); }
        finally { _request = null; Controller = null; }
        if (failure is not null) throw new InvalidOperationException("Не удалось полностью восстановить сеть. Используйте диагностику.");
    }

    private void EngineChanged(EngineSnapshot state)
    {
        if (state.Phase != EnginePhase.Faulted || _disposed) return;
        _ = HandleFaultAsync(state.Error);
    }
    private async Task HandleFaultAsync(string? message)
    {
        await _operations.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed || Snapshot.Phase is ConnectionPhase.Disconnected or ConnectionPhase.Faulted) return;
            try { await DisconnectCoreAsync().ConfigureAwait(false); }
            catch { message = "Ядро завершилось; требуется восстановление сети в диагностике."; }
            Publish(new(ConnectionPhase.Faulted, Error: message ?? "Ядро mihomo завершилось."));
        }
        finally { _operations.Release(); }
    }
    private static string PublicError(Exception error) => error is InvalidOperationException ? error.Message :
        error is OperationCanceledException ? "Операция отменена." : "Не удалось выполнить сетевую операцию SOL.";
    private void Publish(ConnectionSnapshot snapshot) { Snapshot = snapshot; Changed?.Invoke(snapshot); }
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _engine.Changed -= EngineChanged;
        await DisconnectAsync().ConfigureAwait(false);
    }
}
