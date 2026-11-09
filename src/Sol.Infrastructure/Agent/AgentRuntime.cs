using System.Diagnostics;
using System.Text.Json;
using Sol.Core.Connections;
using Sol.Core.Diagnostics;
using Sol.Core.Settings;
using Sol.Core.Zapret;
using Sol.Infrastructure.Geo;
using Sol.Infrastructure.Mihomo;
using Sol.Infrastructure.Telegram;
using Sol.Infrastructure.Windows;
using Sol.Infrastructure.Zapret;

namespace Sol.Infrastructure.Agent;

public sealed class AgentRuntime : IAsyncDisposable
{
    private readonly MihomoDiagnostics _diagnostics = new();
    private readonly MihomoControl _control = new();
    private readonly MihomoEngine _engine;
    private readonly MihomoConnectionService _connection;
    private readonly GeoDataCatalog _geo;
    private readonly ZapretService _zapret;
    private readonly TelegramProxyService _telegram = new();
    private readonly LatencyProbe _probe;
    private UserPreferences _preferences = new();
    private CaptureMode _capture = CaptureMode.LocalOnly;
    private bool _global;
    private readonly Guid _instance = Guid.NewGuid();
    private readonly Queue<AgentLog> _logs = new();
    private long _sequence;
    private long _statusRevision;
    private readonly SemaphoreSlim _commands = new(1);
    private readonly Settings.ProtectedPreferencesStore _preferenceStore;
    private Guid _preferenceRevision;
    public AgentRuntime(string directory, string binaryDirectory)
    {
        PrivateDirectory.Create(directory);
        _preferenceStore = new(directory);
        var saved = _preferenceStore.Load();_preferences = saved.Value;_preferenceRevision = saved.Revision;
        var runtime = Path.Combine(directory, "runtime");
        _geo = new(Path.Combine(directory, "geo"));
        _engine = new(Path.Combine(binaryDirectory, "engines", "mihomo.exe"), runtime, _diagnostics);
        using var process = Process.GetCurrentProcess();
        // HKCU proxy settings remain in the interactive client; the service must never modify SYSTEM's HKCU.
        var proxy = new SystemProxyCoordinator(new NoUserProxy(), new MemoryJournal(), new(Guid.NewGuid(), process.Id, process.StartTime), _ => false);
        _connection = new(_engine, _control, proxy, () => _preferences, () => true,
            (request, token) => _geo.PrepareAsync(runtime, request, token), () => NetworkSessionLease.Acquire(directory));
        _zapret = new(Path.Combine(binaryDirectory, "engines", "zapret2"), Path.Combine(directory, "zapret"), _geo, () => true);
        _zapret.Log += Log;_telegram.LogLine += Log;
        _connection.Changed += snapshot => Log("mihomo: " + snapshot.Phase + (snapshot.Error is { } error ? " — " + error : ""));
        _probe = new(Path.Combine(binaryDirectory, "engines", "mihomo.exe"), directory, _diagnostics, _control, () => _connection.Controller);
    }
    private void Log(string text)
    {
        lock (_logs) { _logs.Enqueue(new(++_sequence, text));while (_logs.Count > 1000) _logs.Dequeue(); }
    }
    private AgentStatus Status()
    {
        var revision = Interlocked.Increment(ref _statusRevision);
        AgentLog[] logs;lock (_logs) logs = _logs.ToArray();
        return new(_connection.Snapshot, _zapret.Snapshot, _zapret.NeedsRecovery, _zapret.Presets.ToArray(),
            _telegram.IsRunning, _telegram.Port, _telegram.SecretHex, _telegram.StartError, _connection.RecentLogs.ToArray(), logs,
            _instance, _capture, _preferences.MixedPort, revision, _global);
    }
    public async Task<JsonElement> ExecuteAsync(AgentOperation operation, JsonElement payload, CancellationToken token)
    {
        if (operation == AgentOperation.Status) return AgentProtocol.Pack(Status());
        if (operation == AgentOperation.ZapretArguments) return AgentProtocol.Pack(_zapret.GetArguments(AgentProtocol.Unpack<string>(payload)));
        if (operation == AgentOperation.ZapretCanCompose) return AgentProtocol.Pack(_zapret.CanCompose(AgentProtocol.Unpack<string>(payload)));
        // One authoritative writer. Status remains available during slow mutations.
        await _commands.WaitAsync(token).ConfigureAwait(false);
        try { return AgentProtocol.Pack(await ExecuteCoreAsync(operation, payload, token).ConfigureAwait(false)); }
        finally { _commands.Release(); }
    }
    private async Task<object?> ExecuteCoreAsync(AgentOperation operation, JsonElement payload, CancellationToken token)
    {
        T Read<T>() => AgentProtocol.Unpack<T>(payload);
        switch (operation)
        {
            case AgentOperation.MigrateCatalogs: _zapret.ImportLegacyCatalogs(Read<AgentCatalogMigration>());return Status();
            case AgentOperation.ImportGeoChunk:
            {
                var p = Read<AgentGeoChunk>();await _geo.ImportChunkAsync(p.Ip, p.Offset, p.Total, p.Sha256, p.Bytes, token).ConfigureAwait(false);return true;
            }
            case AgentOperation.Preferences:
            {
                var prefs = Read<UserPreferences>();prefs.Validate();
                prefs = prefs with { ControllerSecret = "", TelegramSecret = "" };
                if (prefs != _preferences)
                {
                    var saved = _preferenceStore.Save(prefs, _preferenceRevision);_preferenceRevision = saved.Revision;_preferences = saved.Value;
                }
                return true;
            }
            case AgentOperation.Connect:
            case AgentOperation.Switch:
            case AgentOperation.Reconnect:
            {
                var command = Read<AgentConnect>();command.Preferences.Validate();
                var request = AgentInputPolicy.Normalize(command.Request);
                var previous = _preferences;_preferences = command.Preferences;
                var actual = request with { Capture = request.Capture == CaptureMode.SystemProxy ? CaptureMode.LocalOnly : request.Capture };
                Log($"VPN: {operation}; захват {request.Capture}; цель {request.SelectedGroupId ?? request.SelectedId}.");
                try
                {
                    if (operation == AgentOperation.Switch) await _connection.SwitchAsync(actual, token).ConfigureAwait(false);
                    else if (operation == AgentOperation.Reconnect) await _connection.ReconnectAsync(actual, token).ConfigureAwait(false);
                    else await _connection.ConnectAsync(actual, false, token).ConfigureAwait(false);
                    _capture = request.Capture;
                    _global = request.Global;
                    Log($"VPN: {operation} подтверждён; состояние {_connection.Snapshot.Phase}.");
                }
                catch (Exception error) { _preferences = previous;Log("VPN: команда не выполнена: " + Core.Diagnostics.DiagnosticRedactor.Sanitize(error.Message, []));throw; }
                return Status();
            }
            case AgentOperation.Disconnect: await _connection.DisconnectAsync(token).ConfigureAwait(false);return Status();
            case AgentOperation.Recover: await _connection.RestoreAsync(token).ConfigureAwait(false);await _zapret.RecoverAsync().ConfigureAwait(false);return Status();
            case AgentOperation.Runtime: return await _connection.ReadProxyRuntimeAsync(token).ConfigureAwait(false);
            case AgentOperation.Probe:
            {
                var p = Read<AgentProbe>();new UserPreferences { PingUrl = p.Url, PingTimeoutMs = p.Timeout, PingMode = p.Mode }.Validate();
                var normalized = AgentInputPolicy.Normalize(new(p.Profiles, p.Profiles.First().Id, CaptureMode.LocalOnly, false, true, false, [], []));
                var results = new List<ProfileLatency>();
                await _probe.ProbeAsync(normalized.Profiles, p.Mode, p.Url, p.Timeout, new ImmediateProgress<ProfileLatency>(r => { lock (results) results.Add(r); }), token).ConfigureAwait(false);
                return results.ToArray();
            }
            case AgentOperation.CheckHttps: return await _probe.CheckHttpsAsync(token).ConfigureAwait(false);
            case AgentOperation.EngineCheck:
                return _connection.Controller is { } access ? await _diagnostics.CheckAsync(access.Port, access.Secret, token).ConfigureAwait(false)
                    : new EngineReadiness(EngineReadinessStatus.Unavailable);
            case AgentOperation.TelegramConfigure:
            {
                var p = Read<AgentTelegramSettings>();new UserPreferences { TelegramPort = p.Port, TelegramSecret = p.Secret ?? "" }.Validate();
                _telegram.Configure(p.Port, p.Secret);return Status();
            }
            case AgentOperation.TelegramStart: _telegram.Start();return Status();
            case AgentOperation.TelegramStop: _telegram.Stop();return Status();
            case AgentOperation.TelegramCheck: return await _telegram.CheckAsync(Read<bool>(), token).ConfigureAwait(false);
            case AgentOperation.ZapretStart:
            {
                var request = Read<ZapretRequest>();AgentInputPolicy.Validate(request);await _zapret.StartAsync(request, token).ConfigureAwait(false);return Status();
            }
            case AgentOperation.ZapretStop: await _zapret.StopAsync().ConfigureAwait(false);return Status();
            case AgentOperation.ZapretRecover: await _zapret.RecoverAsync().ConfigureAwait(false);return Status();
            case AgentOperation.ZapretArguments: return _zapret.GetArguments(Read<string>());
            case AgentOperation.ZapretUpdate: return await _zapret.UpdateCatalogAsync(Read<string>(), token).ConfigureAwait(false);
            case AgentOperation.ZapretClear: await _zapret.ClearAllStrategiesAsync(token).ConfigureAwait(false);return Status();
            case AgentOperation.ZapretRestore: _zapret.RestoreBundledStrategies();return Status();
            case AgentOperation.ZapretSave: { var edit = Read<AgentEdit>();return _zapret.SaveArguments(edit.Id, edit.Text); }
            case AgentOperation.ZapretCompose: { var edit = Read<AgentEdit>();return _zapret.Compose(edit.Id, edit.Text); }
            case AgentOperation.ZapretCanCompose: return _zapret.CanCompose(Read<string>());
            case AgentOperation.ZapretProbe:
            {
                var p = Read<AgentProbeScope>();return await _zapret.ProbeAsync(p.Scope, p.Fast, null, token).ConfigureAwait(false);
            }
            case AgentOperation.ZapretAuto:
            {
                var p = Read<AgentAuto>();AgentInputPolicy.Validate(p.Request);
                return await _zapret.AutoCheckAsync(p.Ids, p.Request, p.Scope, p.Fast, Log, r => Log($"zapret2: {r.Name}: {r.Error ?? r.Weighted.ToString()}"), token).ConfigureAwait(false);
            }
            case AgentOperation.GeoCached: return await _geo.GetCachedTagsAsync(Read<bool>(), token).ConfigureAwait(false);
            case AgentOperation.GeoTags: { var p = Read<AgentGeo>();return await _geo.GetTagsAsync(p.Ip, p.Update, token).ConfigureAwait(false); }
            case AgentOperation.GeoDomains: return await _geo.GetDomainsAsync(Read<string>(), token).ConfigureAwait(false);
            default: throw new InvalidDataException("Неизвестная команда службы SOL.");
        }
    }
    public async Task InitializeAsync() { if (_zapret.NeedsRecovery) await _zapret.RecoverAsync().ConfigureAwait(false); }
    public async Task RunBackgroundAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
        {
            await _commands.WaitAsync(token).ConfigureAwait(false);
            try { await _zapret.RefreshDueCatalogsAsync(_preferences, token).ConfigureAwait(false); }
            catch (Exception error) when (!token.IsCancellationRequested) { Log("zapret2: обновление каталога: " + error.Message); }
            finally { _commands.Release(); }
        }
    }
    public async ValueTask DisposeAsync()
    {
        _telegram.Dispose();await _zapret.DisposeAsync().ConfigureAwait(false);await _connection.DisposeAsync().ConfigureAwait(false);
        await _engine.DisposeAsync().ConfigureAwait(false);_geo.Dispose();_control.Dispose();_diagnostics.Dispose();
    }
    private sealed class NoUserProxy : ISystemProxySettings
    {
        public SystemProxyState Read() => new(1, "", "", "");
        public void Write(SystemProxyState state) => throw new InvalidOperationException("Системным прокси управляет пользовательская сессия.");
    }
    private sealed class MemoryJournal : IProxyJournalStore
    {
        private ProxyJournalSnapshot _state = new(Guid.Empty, new());
        public ProxyJournalSnapshot Load() => _state;
        public ProxyJournalSnapshot Save(ProxyJournal value, Guid expectedRevision) => _state = new(Guid.NewGuid(), value);
    }
}

internal sealed class ImmediateProgress<T>(Action<T> action) : IProgress<T> { public void Report(T value) => action(value); }
