using Sol.Core.Profiles;
using Sol.Core.Routing;

namespace Sol.Core.Connections;

public enum CaptureMode { SystemProxy, Tun, LocalOnly }
public enum ConnectionPhase { Disconnected, Connecting, Connected, Disconnecting, Faulted }
public sealed record ConnectionSnapshot(ConnectionPhase Phase, string? ActiveProfileId = null, string? ActiveName = null, string? Error = null,
    CaptureMode? Capture = null, bool? Global = null, bool StateKnown = true);
public sealed record ProxyRuntime(string Id, string? SelectedId, int? DelayMs, bool? Alive);
public sealed record ControllerAccess(int Port, string Secret)
{
    public override string ToString() => $"ControllerAccess {{ Port = {Port}, Secret = [redacted] }}";
}
public sealed record ConnectionRequest(IReadOnlyList<ProxyProfile> Profiles, string SelectedId, CaptureMode Capture,
    bool Global, bool PreferVpn, bool ZapretRunning, IReadOnlyList<RouteRule> Rules, IReadOnlyList<DomainSet> DomainSets,
    IReadOnlyList<ProxyGroup>? Groups = null, string? SelectedGroupId = null, IReadOnlyList<RuleProvider>? RuleProviders = null);
public interface IConnectionService : IAsyncDisposable
{
    ConnectionSnapshot Snapshot { get; }
    event Action<ConnectionSnapshot>? Changed;
    bool HasProxyConflict { get; }
    bool HasProxyRecovery { get; }
    ControllerAccess? Controller { get; }
    Task ConnectAsync(ConnectionRequest request, bool allowProxyReplacement, CancellationToken cancellationToken);
    Task SwitchAsync(ConnectionRequest request, CancellationToken cancellationToken);
    Task ReconnectAsync(ConnectionRequest request, CancellationToken cancellationToken);
    Task DisconnectAsync(CancellationToken cancellationToken = default);
    Task RestoreAsync(CancellationToken cancellationToken = default);
    IReadOnlyList<string> RecentLogs { get; }
    Task<IReadOnlyList<ProxyRuntime>> ReadProxyRuntimeAsync(CancellationToken cancellationToken);
}
public interface IMihomoControl
{
    Task<IReadOnlyList<ProxyRuntime>> ReadProxyRuntimeAsync(int port, string secret, CancellationToken cancellationToken);
    Task VerifyListenersAsync(int port, string secret, int mixedPort, bool tun, CancellationToken cancellationToken);
    Task SelectAsync(int port, string secret, string engineName, CancellationToken cancellationToken);
    Task SetTunAsync(int port, string secret, bool enabled, CancellationToken cancellationToken);
    Task ReloadAsync(int port, string secret, string configuration, CancellationToken cancellationToken);
    Task SelectGroupAsync(int port, string secret, string groupName, string memberName, CancellationToken cancellationToken);
    Task VerifyRuleProvidersAsync(int port, string secret, IReadOnlyList<string> names, CancellationToken cancellationToken);
    Task<int> DelayAsync(int port, string secret, string engineName, string url, int timeoutMs, CancellationToken cancellationToken);
}
