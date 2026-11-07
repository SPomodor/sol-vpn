using System.Diagnostics;
using Sol.Core.Connections;
using Sol.Core.Profiles;
using Sol.Core.Routing;
using Sol.Core.Settings;
using Sol.Infrastructure.Mihomo;
using Sol.Infrastructure.Profiles;
using Sol.Infrastructure.Windows;

namespace Sol.Infrastructure;

public sealed class DesktopServices : IAsyncDisposable
{
    private readonly MihomoDiagnostics _diagnostics = new();
    private readonly MihomoControl _control = new();
    private readonly HttpsSubscriptionSource _subscriptions = new();
    private readonly MihomoEngine? _engine;
    private readonly Agent.AgentSession? _agent;
    public bool UsesAgent => _agent is not null;
    public string? StartupNotice { get; }
    public IReadOnlyList<string> AgentLogs => _agent?.State.Logs.Select(log => log.Text).ToArray() ?? [];
    public string AgentStatus => UsesAgent ? Agent.AgentInstallation.Status : "Локальное управление · служба не подключена";
    public Sol.Core.Diagnostics.IMihomoDiagnostics Diagnostics => _agent is { } session ? new Agent.AgentDiagnostics(session) : _diagnostics;
    private readonly SubscriptionUpdater _updater;
    private readonly CancellationTokenSource _backgroundCancellation = new();
    private readonly SemaphoreSlim _backgroundWake = new(0, 1);
    public void RequestPreferencesSync() { try { _backgroundWake.Release(); } catch (SemaphoreFullException) { } }
    private Task? _background;
    private int _disposed;
    private readonly Func<UserPreferences> _preferences;
    private readonly string _dataDirectory;
    private readonly bool _migrateUserData;
    public event Action<string>? Notice;
    public ProfileCatalog Profiles { get; }
    public RuleBook Routing { get; }
    public IConnectionService Connection { get; }
    public Sol.Core.Diagnostics.ILatencyProbe Probe { get; }
    public IGeoDataCatalog Geo { get; }
    public Geo.DomainDiscovery Domains { get; } = new();
    public Sol.Core.Diagnostics.ITelegramProxy Telegram { get; }
    public Sol.Core.Zapret.IZapretService Zapret { get; }

    public DesktopServices(string dataDirectory, string binaryDirectory, Func<UserPreferences> preferences, bool useAgent = false, bool migrateUserData = true)
    {
        _preferences = preferences;
        _dataDirectory = dataDirectory;
        _migrateUserData = migrateUserData;
        Profiles = new(new ProtectedProfileCatalogStore(dataDirectory), new ProxyImporter(), _subscriptions);
        Routing = new(new ProtectedRoutingStore(dataDirectory), new RuleDocumentCodec(() => Profiles.State.Groups, () => Profiles.State.Profiles, () => Profiles.State.Subscriptions));
        using var process = Process.GetCurrentProcess();
        var owner = new ProxyOwner(Guid.NewGuid(), process.Id, process.StartTime.ToUniversalTime());
        var proxy = new SystemProxyCoordinator(new WinInetProxySettings(), new ProtectedProxyJournal(dataDirectory), owner, IsAlive);
        if (useAgent)
        {
            _agent = new();_agent.Log += text => Notice?.Invoke(text);
            _agent.Unavailable += text => Notice?.Invoke(text);
            if (migrateUserData && _agent.State.InstanceId != Guid.Empty)
            {
                try { Agent.AgentMigration.MigrateCatalogsAsync(_agent, dataDirectory).GetAwaiter().GetResult(); }
                catch (Exception error) { StartupNotice = "Перенос стратегий в службу не завершён; исходные данные сохранены: " + error.Message; }
            }
            Connection = new Agent.AgentConnection(_agent, proxy, preferences);
            Geo = new Agent.AgentGeoCatalog(_agent);
            Zapret = new Agent.AgentZapret(_agent);
            Telegram = new Agent.AgentTelegram(_agent);
            Probe = new Agent.AgentLatencyProbe(_agent);
            _updater = new(Profiles, preferences, text => Notice?.Invoke(text));
            return;
        }
        var runtimeDirectory = Path.Combine(dataDirectory, "runtime", process.Id.ToString());
        _engine = new(Path.Combine(binaryDirectory, "engines", "mihomo.exe"), runtimeDirectory, _diagnostics);
        var localGeo = new Geo.GeoDataCatalog(Path.Combine(dataDirectory, "geo"));Geo = localGeo;
        Zapret = new Zapret.ZapretService(Path.Combine(binaryDirectory, "engines", "zapret2"), Path.Combine(dataDirectory, "zapret"), Geo, ApplicationLauncher.IsElevated);
        Connection = new MihomoConnectionService(_engine, _control, proxy, preferences, ApplicationLauncher.IsElevated,
            (request, token) => localGeo.PrepareAsync(runtimeDirectory, request, token), () => NetworkSessionLease.Acquire(dataDirectory));
        Probe = new LatencyProbe(Path.Combine(binaryDirectory, "engines", "mihomo.exe"), dataDirectory, _diagnostics, _control, () => Connection.Controller);
        _updater = new(Profiles, preferences, text => Notice?.Invoke(text));
        Telegram = new Telegram.TelegramProxyService();
        Telegram.Configure(preferences().TelegramPort, preferences().TelegramSecret);
    }
    public void StartBackground()
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        _background ??= Task.Run(RunBackgroundAsync);
    }
    private async Task RunBackgroundAsync()
    {
        var token = _backgroundCancellation.Token;
        if (_agent is not null && _migrateUserData)
        {
            try { await Agent.AgentMigration.RunAsync(_agent, _dataDirectory, token).ConfigureAwait(false); }
            catch (Exception error) when (!token.IsCancellationRequested) { Notice?.Invoke("Перенос данных в службу не завершён; исходные данные сохранены: " + error.Message); }
        }
        do
        {
            if (_agent is not null)
            {
                try { await _agent.Client.CallAsync<bool>(Agent.AgentOperation.Preferences, _preferences(), token).ConfigureAwait(false); }
                catch (Exception error) when (!token.IsCancellationRequested) { Notice?.Invoke("Служба SOL: " + error.Message); }
            }
            else await ((Zapret.ZapretService)Zapret).RefreshDueCatalogsAsync(_preferences(), token).ConfigureAwait(false);
            await _updater.RefreshDueAsync(DateTimeOffset.UtcNow, token).ConfigureAwait(false);
            await _backgroundWake.WaitAsync(TimeSpan.FromMinutes(1), token).ConfigureAwait(false);
        }
        while (!token.IsCancellationRequested);
    }
    private static bool IsAlive(ProxyOwner owner)
    {
        try { using var process = Process.GetProcessById(owner.ProcessId); return !process.HasExited && Math.Abs((process.StartTime.ToUniversalTime() - owner.StartedAt.UtcDateTime).TotalSeconds) < 1; }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return true; }
    }
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _backgroundCancellation.Cancel();
        try
        {
            if (_background is not null)
            {
                try { await _background.ConfigureAwait(false); }
                catch (OperationCanceledException) { }
            }
        }
        finally
        {
            if (_agent is not null && _background is not null)
            {
                using var flush = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await _agent.Client.CallAsync<bool>(Agent.AgentOperation.Preferences, _preferences(), flush.Token).ConfigureAwait(false); }
                catch (Exception error) { Notice?.Invoke("Настройки службы не подтверждены при выходе: " + error.Message); }
            }
            try
            {
                Telegram.Dispose();Domains.Dispose();
                try { await Zapret.DisposeAsync().ConfigureAwait(false); }
                finally { await Connection.DisposeAsync().ConfigureAwait(false); }
            }
            finally
            {
                try { if (_engine is not null) await _engine.DisposeAsync().ConfigureAwait(false);if (_agent is not null) await _agent.DisposeAsync().ConfigureAwait(false); }
                finally
                {
                    _control.Dispose();_diagnostics.Dispose();_subscriptions.Dispose();(Geo as IDisposable)?.Dispose();
                    _backgroundCancellation.Dispose();
                    _backgroundWake.Dispose();
                }
            }
        }
    }
}
