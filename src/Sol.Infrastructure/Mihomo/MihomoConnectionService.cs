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
    private int _activeMixedPort;
    private SystemProxyState? _approvedProxyBaseline;
    private bool _disposed;
    private readonly Func<ConnectionRequest, CancellationToken, Task>? _prepareAssets;
    private readonly Func<IDisposable>? _acquireNetworkSession;
    private IDisposable? _networkSession;
    private readonly Func<bool> _tunAvailable;
    public ControllerAccess? Controller { get; private set; }
    public ConnectionSnapshot Snapshot { get; private set; } = new(ConnectionPhase.Disconnected);
    public event Action<ConnectionSnapshot>? Changed;
    public bool HasProxyConflict => _proxy.HasConflict;
    public bool HasProxyRecovery => _proxy.HasRecovery;
    public IReadOnlyList<string> RecentLogs => _engine.RecentLogs;

    public async Task<IReadOnlyList<ProxyRuntime>> ReadProxyRuntimeAsync(CancellationToken cancellationToken)
    {
        await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Snapshot.Phase != ConnectionPhase.Connected || Controller is null || _request is null) return [];
            var names = _request.Profiles.ToDictionary(p => p.EngineName, p => p.Id);
            foreach (var group in _request.Groups ?? []) names[group.EngineName] = group.Id;
            names["PROXY"] = "PROXY";names["DIRECT"] = "DIRECT";names["REJECT"] = "REJECT";
            var state = await _control.ReadProxyRuntimeAsync(Controller.Port, Controller.Secret, cancellationToken).ConfigureAwait(false);
            return state.Where(p => names.ContainsKey(p.Id)).Select(p => p with { Id = names[p.Id], SelectedId = p.SelectedId is { } selected ? names.GetValueOrDefault(selected) : null }).ToArray();
        }
        finally { _operations.Release(); }
    }

    public MihomoConnectionService(IMihomoEngine engine, IMihomoControl control, SystemProxyCoordinator proxy,
        Func<UserPreferences> preferences, Func<bool> isAdministrator, Func<ConnectionRequest, CancellationToken, Task>? prepareAssets = null,
        Func<IDisposable>? acquireNetworkSession = null, Func<bool>? tunAvailable = null)
    {
        _engine = engine; _control = control; _proxy = proxy; _preferences = preferences; _isAdministrator = isAdministrator;
        _prepareAssets = prepareAssets;
        _acquireNetworkSession = acquireNetworkSession;
        _tunAvailable = tunAvailable ?? (() => !System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Any(adapter => adapter.Name == "SOL-TUN" && adapter.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up));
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
        _networkSession ??= _acquireNetworkSession?.Invoke();
        try { await ConnectOwnedAsync(request, allowProxyReplacement, cancellationToken).ConfigureAwait(false); }
        finally
        {
            if (_request is null && _engine.Snapshot.Phase == EnginePhase.Stopped)
            { _networkSession?.Dispose();_networkSession = null; }
        }
    }
    private async Task ConnectOwnedAsync(ConnectionRequest request, bool allowProxyReplacement, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (request.Capture == CaptureMode.Tun && !_isAdministrator())
            throw new InvalidOperationException("Для TUN запустите SOL от имени администратора. Системные настройки не изменены.");
        if (request.Capture == CaptureMode.Tun && _request?.Capture != CaptureMode.Tun && !_tunAvailable())
            throw new InvalidOperationException("Адаптер SOL-TUN уже используется. Завершите прежний сеанс перед подключением.");
        var preferences = _preferences();
        preferences.Validate();
        var approvedBaseline = request.Capture == CaptureMode.SystemProxy && allowProxyReplacement
            ? _proxy.OriginalSettings ?? _proxy.CurrentSettings : _approvedProxyBaseline;
        var access = new ControllerAccess(preferences.ControllerPort, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
        var configuration = MihomoConfiguration.Compose(request.Profiles, request.SelectedId,
            new(access.Port, preferences.MixedPort, access.Secret, request.Capture == CaptureMode.Tun, request.Global, request.PreferVpn, request.ZapretRunning), request.Rules, request.DomainSets, request.Groups, request.SelectedGroupId, request.RuleProviders);
        if (_prepareAssets is not null) await _prepareAssets(request, cancellationToken).ConfigureAwait(false);
        // A bad new configuration must not disconnect a working session.
        await _engine.ValidateAsync(configuration, access.Secret, cancellationToken).ConfigureAwait(false);
        if (_request is not null || _engine.Snapshot.Phase == EnginePhase.Running)
            await DisconnectCoreAsync(keepNetworkSession: true).ConfigureAwait(false);
        Publish(new(ConnectionPhase.Connecting));
        Controller = access;
        _request = request;
        try
        {
            // Bring the controller and selected outbound up before Windows starts capturing traffic.
            var startupConfiguration = request.Capture == CaptureMode.Tun
                ? MihomoConfiguration.Compose(request.Profiles, request.SelectedId,
                    new(access.Port, preferences.MixedPort, access.Secret, false, request.Global, request.PreferVpn, request.ZapretRunning), request.Rules, request.DomainSets, request.Groups, request.SelectedGroupId, request.RuleProviders)
                : configuration;
            await _engine.StartAsync(startupConfiguration, access.Port, access.Secret, cancellationToken).ConfigureAwait(false);
            await _control.VerifyListenersAsync(access.Port, access.Secret, preferences.MixedPort, false, cancellationToken).ConfigureAwait(false);
            await ApplySelectionsAsync(request, access, cancellationToken).ConfigureAwait(false);
            if (request.Capture == CaptureMode.Tun)
            {
                await _control.SetTunAsync(access.Port, access.Secret, true, cancellationToken).ConfigureAwait(false);
                await _control.VerifyListenersAsync(access.Port, access.Secret, preferences.MixedPort, true, cancellationToken).ConfigureAwait(false);
            }
            if (request.Capture == CaptureMode.SystemProxy) _proxy.Acquire(preferences.MixedPort, allowProxyReplacement);
            _request = request;
            _activeMixedPort = preferences.MixedPort;
            _approvedProxyBaseline = approvedBaseline;
            var selected = ActiveTarget(request);
            Publish(new(ConnectionPhase.Connected, selected.Id, selected.Name));
        }
        catch (Exception error)
        {
            var nativeError = _engine.RecentLogs.LastOrDefault(line => line.Contains("level=error", StringComparison.Ordinal) &&
                (line.Contains("TUN", StringComparison.OrdinalIgnoreCase) || line.Contains("Mixed", StringComparison.OrdinalIgnoreCase)));
            string? recoveryError = null;
            try { await DisconnectCoreAsync().ConfigureAwait(false); }
            catch { recoveryError = " Проверьте восстановление сети в диагностике."; }
            Publish(new(ConnectionPhase.Faulted, Error: PublicError(error) +
                (nativeError is null ? "" : " " + nativeError[..Math.Min(nativeError.Length, 512)]) + recoveryError));
            throw new InvalidOperationException(Snapshot.Error);
        }
    }

    public async Task SwitchAsync(ConnectionRequest request, CancellationToken cancellationToken)
    {
        await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        var needsReconnect = false;
        try
        {
            if (Snapshot.Phase != ConnectionPhase.Connected || Controller is null || _request is null)
                throw new InvalidOperationException("Смена сервера не выполнена: активная сессия mihomo отсутствует. Подключитесь заново.");
            try { await _control.VerifyListenersAsync(Controller.Port, Controller.Secret, _activeMixedPort, _request.Capture == CaptureMode.Tun, cancellationToken).ConfigureAwait(false); }
            catch (InvalidOperationException)
            {
                var replace = CanReplaceProxyDuringSession(request);
                Publish(new(ConnectionPhase.Connecting, Error: "Локальный захват mihomo не готов. Восстанавливаем сессию перед сменой сервера."));
                try { await ConnectCoreAsync(request, replace, cancellationToken).ConfigureAwait(false); }
                catch (Exception error)
                {
                    var cleanup = "";
                    try { await DisconnectCoreAsync().ConfigureAwait(false); }
                    catch { cleanup = " Требуется восстановление сети в диагностике."; }
                    Publish(new(ConnectionPhase.Faulted, Error: "Не удалось восстановить локальный захват. " + PublicError(error) + cleanup));
                    throw new InvalidOperationException(Snapshot.Error, error);
                }
                return;
            }
            needsReconnect = _request.Capture != request.Capture || _request.Global != request.Global ||
                _request.PreferVpn != request.PreferVpn || _request.ZapretRunning != request.ZapretRunning ||
                !SameProfiles(_request, request) ||
                !SameGroupDefinitions(_request, request) || !(_request.RuleProviders ?? []).SequenceEqual(request.RuleProviders ?? []) ||
                !_request.Rules.SequenceEqual(request.Rules) || !_request.DomainSets.SequenceEqual(request.DomainSets);
            if (!needsReconnect)
            {
                var selected = ActiveTarget(request);
                try { await ApplySelectionsAsync(request, Controller, cancellationToken).ConfigureAwait(false); }
                catch (Exception error)
                {
                    try { await ApplySelectionsAsync(_request, Controller, CancellationToken.None).ConfigureAwait(false); }
                    catch
                    {
                        try { await DisconnectCoreAsync().ConfigureAwait(false); } catch { }
                        Publish(new(ConnectionPhase.Faulted, Error: "Не удалось подтвердить или восстановить выбор сервера/группы. Проверьте диагностику."));
                        throw new InvalidOperationException(Snapshot.Error);
                    }
                    throw new InvalidOperationException("Выбор не изменён. Прежнее назначение восстановлено. " + PublicError(error));
                }
                _request = request;
                Publish(new(ConnectionPhase.Connected, selected.Id, selected.Name));
            }
            if (needsReconnect) await ApplyLiveAsync(request, cancellationToken).ConfigureAwait(false);
        }
        finally { _operations.Release(); }
    }

    private async Task ApplyLiveAsync(ConnectionRequest request, CancellationToken token)
    {
        var previous = _request!;var access = Controller!;var oldSnapshot = Snapshot;
        var preferences = _preferences();preferences.Validate();
        if (preferences.ControllerPort != access.Port || preferences.MixedPort != _activeMixedPort)
            throw new InvalidOperationException("Для смены портов используйте «Переподключить».");
        if (request.Capture == CaptureMode.Tun && !_isAdministrator()) throw new InvalidOperationException("Для TUN нужны права администратора.");
        if (request.Capture == CaptureMode.Tun && previous.Capture != CaptureMode.Tun && !_tunAvailable())
            throw new InvalidOperationException("Адаптер SOL-TUN уже используется другим сеансом.");
        var replaceProxy = request.Capture == CaptureMode.SystemProxy && CanReplaceProxyDuringSession(request);
        string Compose(ConnectionRequest value) => MihomoConfiguration.Compose(value.Profiles, value.SelectedId,
            new(access.Port, _activeMixedPort, access.Secret, value.Capture == CaptureMode.Tun, value.Global, value.PreferVpn, value.ZapretRunning), value.Rules, value.DomainSets, value.Groups, value.SelectedGroupId, value.RuleProviders);
        var configuration = Compose(request);var rollback = Compose(previous);
        if (_prepareAssets is not null) await _prepareAssets(request, token).ConfigureAwait(false);
        await _engine.ValidateAsync(configuration, access.Secret, token).ConfigureAwait(false);
        var onlyCapture = previous.Global == request.Global && previous.PreferVpn == request.PreferVpn && previous.ZapretRunning == request.ZapretRunning &&
            SameProfiles(previous, request) && previous.Rules.SequenceEqual(request.Rules) && previous.DomainSets.SequenceEqual(request.DomainSets) &&
            SameGroupDefinitions(previous, request) && (previous.RuleProviders ?? []).SequenceEqual(request.RuleProviders ?? []);
        var ownedProxy = _proxy.OwnsLease;
        Publish(new(ConnectionPhase.Connecting));
        try
        {
            if (request.Capture == CaptureMode.SystemProxy && !ownedProxy) _proxy.Acquire(_activeMixedPort, replaceProxy, _approvedProxyBaseline);
            if (onlyCapture) await _control.SetTunAsync(access.Port, access.Secret, request.Capture == CaptureMode.Tun, token).ConfigureAwait(false);
            else await _control.ReloadAsync(access.Port, access.Secret, configuration, token).ConfigureAwait(false);
            await _control.VerifyListenersAsync(access.Port, access.Secret, _activeMixedPort, request.Capture == CaptureMode.Tun, token).ConfigureAwait(false);
            await ApplySelectionsAsync(request, access, token).ConfigureAwait(false);
            if (request.Capture != CaptureMode.SystemProxy && _proxy.OwnsLease) _proxy.Restore();
            await _engine.RecordConfigurationAsync(configuration, access.Secret, token).ConfigureAwait(false);
            _request = request;
            var selected = ActiveTarget(request);
            Publish(new(ConnectionPhase.Connected, selected.Id, selected.Name));
        }
        catch (Exception error)
        {
            try
            {
                await _control.ReloadAsync(access.Port, access.Secret, rollback, CancellationToken.None).ConfigureAwait(false);
                await _control.VerifyListenersAsync(access.Port, access.Secret, _activeMixedPort, previous.Capture == CaptureMode.Tun, CancellationToken.None).ConfigureAwait(false);
                await ApplySelectionsAsync(previous, access, CancellationToken.None).ConfigureAwait(false);
                if (!ownedProxy && _proxy.OwnsLease) _proxy.Restore();
                else if (ownedProxy && !_proxy.OwnsLease) _proxy.Acquire(_activeMixedPort, _approvedProxyBaseline == _proxy.CurrentSettings, _approvedProxyBaseline);
                await _engine.RecordConfigurationAsync(rollback, access.Secret, CancellationToken.None).ConfigureAwait(false);
                Publish(oldSnapshot);
            }
            catch
            {
                try { await DisconnectCoreAsync().ConfigureAwait(false); } catch { }
                Publish(new(ConnectionPhase.Faulted, Error: "Не удалось применить настройки и восстановить прежний сеанс. Проверьте диагностику."));
                throw new InvalidOperationException(Snapshot.Error);
            }
            throw new InvalidOperationException("Изменения не применены. Прежний сеанс восстановлен. " + PublicError(error));
        }
    }
    private static bool SameProfiles(ConnectionRequest left, ConnectionRequest right) => left.Profiles.Select(p => (p.Id, p.Parameters.GetRawText())).SequenceEqual(right.Profiles.Select(p => (p.Id, p.Parameters.GetRawText())));
    private static bool SameGroupDefinitions(ConnectionRequest left, ConnectionRequest right) =>
        (left.Groups ?? []).Select(g => (g.Id, g.Kind, Members: string.Join('\n', g.Members), g.Url, g.IntervalSeconds, g.ToleranceMs, g.Strategy))
        .SequenceEqual((right.Groups ?? []).Select(g => (g.Id, g.Kind, Members: string.Join('\n', g.Members), g.Url, g.IntervalSeconds, g.ToleranceMs, g.Strategy)));
    private static (string Id, string Name) ActiveTarget(ConnectionRequest request)
    {
        if (request.SelectedGroupId is { } id)
        {
            var group = request.Groups?.FirstOrDefault(g => g.Id == id) ?? throw new InvalidOperationException("Группа удалена.");
            return (group.Id, "Группа: " + group.Name);
        }
        var profile = request.Profiles.FirstOrDefault(p => p.Id == request.SelectedId) ?? throw new InvalidOperationException("Сервер удалён.");
        return (profile.Id, profile.Name);
    }
    private async Task ApplySelectionsAsync(ConnectionRequest request, ControllerAccess access, CancellationToken token)
    {
        if (!request.Global)
        {
            var required = request.Rules.Where(r => r.Enabled && r.Kind == Sol.Core.Routing.RouteKind.Native)
                .SelectMany(r => System.Text.RegularExpressions.Regex.Matches(r.Value, @"RULE-SET,([^,)]+)")
                    .Select(match => match.Groups[1].Value)).Distinct().ToArray();
            await _control.VerifyRuleProvidersAsync(access.Port, access.Secret, required, token).ConfigureAwait(false);
        }
        string Target(string id) => id is "DIRECT" or "REJECT" ? id : request.Groups?.FirstOrDefault(g => g.Id == id)?.EngineName
            ?? request.Profiles.FirstOrDefault(p => p.Id == id)?.EngineName ?? throw new InvalidOperationException("Участник группы удалён.");
        foreach (var group in (request.Groups ?? []).Where(g => g.Kind == Sol.Core.Profiles.ProxyGroupKind.Select && g.SelectedMemberId is not null))
            await _control.SelectGroupAsync(access.Port, access.Secret, group.EngineName, Target(group.SelectedMemberId!), token).ConfigureAwait(false);
        await _control.SelectAsync(access.Port, access.Secret, Target(request.SelectedGroupId ?? request.SelectedId), token).ConfigureAwait(false);
    }
    public async Task ReconnectAsync(ConnectionRequest request, CancellationToken cancellationToken)
    {
        await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { await ConnectCoreAsync(request, CanReplaceProxyDuringSession(request), cancellationToken).ConfigureAwait(false); }
        finally { _operations.Release(); }
    }
    private bool CanReplaceProxyDuringSession(ConnectionRequest request)
    {
        if (request.Capture != CaptureMode.SystemProxy) return false;
        var owns = _request?.Capture == CaptureMode.SystemProxy && _proxy.OwnsCurrentSettings;
        var approved = _approvedProxyBaseline is not null && _approvedProxyBaseline == _proxy.CurrentSettings;
        if (_proxy.HasConflict && !owns && !approved)
            throw new InvalidOperationException("Прокси/PAC изменён другим приложением. Отключите SOL и подключитесь заново с подтверждением замены.");
        return owns || approved;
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

    private async Task DisconnectCoreAsync(bool keepNetworkSession = false)
    {
        Exception? failure = null;
        if (_request?.Capture == CaptureMode.Tun && Controller is { } access && _engine.Snapshot.Phase == EnginePhase.Running)
        {
            try { await _control.SetTunAsync(access.Port, access.Secret, false, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception error) { failure = error; }
        }
        try { if (_proxy.OwnsLease) _proxy.Restore(); }
        catch (Exception error) { failure = error; }
        try
        {
            await _engine.StopAsync().ConfigureAwait(false);
            if (!keepNetworkSession) { _networkSession?.Dispose();_networkSession = null;_approvedProxyBaseline = null; }
        }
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
