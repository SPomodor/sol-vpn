using System.Diagnostics;
using System.Security.Principal;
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
    private readonly MihomoEngine _engine;
    private readonly SubscriptionUpdater _updater;
    private readonly CancellationTokenSource _backgroundCancellation = new();
    private Task? _background;
    private int _disposed;
    private readonly Func<UserPreferences> _preferences;
    public event Action<string>? Notice;
    public ProfileCatalog Profiles { get; }
    public RuleBook Routing { get; }
    public IConnectionService Connection { get; }
    public Sol.Core.Diagnostics.ILatencyProbe Probe { get; }
    public Geo.GeoDataCatalog Geo { get; }
    public Geo.DomainDiscovery Domains { get; } = new();
    public Telegram.TelegramProxyService Telegram { get; } = new();
    public Sol.Core.Zapret.IZapretService Zapret { get; }

    public DesktopServices(string dataDirectory, string binaryDirectory, Func<UserPreferences> preferences)
    {
        _preferences = preferences;
        Profiles = new(new ProtectedProfileCatalogStore(dataDirectory), new ProxyImporter(), _subscriptions);
        Routing = new(new ProtectedRoutingStore(dataDirectory), new RuleDocumentCodec());
        using var process = Process.GetCurrentProcess();
        var owner = new ProxyOwner(Guid.NewGuid(), process.Id, process.StartTime.ToUniversalTime());
        var proxy = new SystemProxyCoordinator(new WinInetProxySettings(), new ProtectedProxyJournal(dataDirectory), owner, IsAlive);
        var runtimeDirectory = Path.Combine(dataDirectory, "runtime", process.Id.ToString());
        _engine = new(Path.Combine(binaryDirectory, "engines", "mihomo.exe"), runtimeDirectory, _diagnostics);
        Geo = new(Path.Combine(dataDirectory, "geo"));
        Zapret = new Zapret.ZapretService(Path.Combine(binaryDirectory, "engines", "zapret2"), Path.Combine(dataDirectory, "zapret"), Geo, IsAdministrator);
        Connection = new MihomoConnectionService(_engine, _control, proxy, preferences, IsAdministrator,
            (request, token) => Geo.PrepareAsync(runtimeDirectory, request, token), () => NetworkSessionLease.Acquire(dataDirectory));
        Probe = new LatencyProbe(Path.Combine(binaryDirectory, "engines", "mihomo.exe"), dataDirectory, _diagnostics, _control, () => Connection.Controller);
        _updater = new(Profiles, preferences, text => Notice?.Invoke(text));
        Telegram.Configure(preferences().TelegramPort, preferences().TelegramSecret);
    }
    public void StartBackground()
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        _background ??= Task.Run(RunBackgroundAsync);
    }
    private async Task RunBackgroundAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        var token = _backgroundCancellation.Token;
        do
        {
            await _updater.RefreshDueAsync(DateTimeOffset.UtcNow, token).ConfigureAwait(false);
            await ((Zapret.ZapretService)Zapret).RefreshDueCatalogsAsync(_preferences(), token).ConfigureAwait(false);
        }
        while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false));
    }
    private static bool IsAlive(ProxyOwner owner)
    {
        try { using var process = Process.GetProcessById(owner.ProcessId); return !process.HasExited && Math.Abs((process.StartTime.ToUniversalTime() - owner.StartedAt.UtcDateTime).TotalSeconds) < 1; }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return true; }
    }
    private static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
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
            try
            {
                Telegram.Dispose();Domains.Dispose();
                try { await Zapret.DisposeAsync().ConfigureAwait(false); }
                finally { await Connection.DisposeAsync().ConfigureAwait(false); }
            }
            finally
            {
                try { await _engine.DisposeAsync().ConfigureAwait(false); }
                finally
                {
                    _control.Dispose();_diagnostics.Dispose();_subscriptions.Dispose();Geo.Dispose();
                    _backgroundCancellation.Dispose();
                }
            }
        }
    }
}
