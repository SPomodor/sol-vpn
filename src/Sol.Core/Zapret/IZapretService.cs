using Sol.Core.Routing;

namespace Sol.Core.Zapret;

public sealed record ZapretRequest(ZapretOptions Options, bool VpnConnected, RouteRule[] Rules, DomainSet[] DomainSets);
public sealed record ZapretSnapshot(bool Running = false, string? PresetId = null, string? Error = null, bool Transition = false);
public sealed record CatalogUpdate(int Accepted, int Added, int Skipped, string Commit);
public sealed record StrategyResult(string Id, string Name, HostProbeResult[] Hosts, string? Error = null)
{
    public int Weighted => Hosts.Sum(h => h.Weighted);
    public int Pages => Hosts.Count(h => h.Https.Passed);
    public string Summary => Error ?? $"Страницы: {Pages}/{Hosts.Length} · баллы: {Weighted}/{Hosts.Sum(h => h.Maximum)}";
}
public interface IZapretService : IAsyncDisposable
{
    ZapretSnapshot Snapshot { get; }
    bool NeedsRecovery { get; }
    event Action<ZapretSnapshot>? Changed;
    event Action<string>? Log;
    event Action? CatalogChanged;
    IReadOnlyList<ZapretPreset> Presets { get; }
    string[] GetArguments(string id);
    Task StartAsync(ZapretRequest request, CancellationToken token);
    Task StopAsync();
    Task RecoverAsync();
    Task<CatalogUpdate> UpdateCatalogAsync(string source, CancellationToken token);
    Task ClearAllStrategiesAsync(CancellationToken token);
    void RestoreBundledStrategies();
    string SaveArguments(string id, string arguments);
    string Compose(string discordId, string youtubeId);
    bool CanCompose(string id);
    Task<HostProbeResult[]> ProbeAsync(ProbeScope scope, bool fast, IProgress<HostProbeResult>? progress, CancellationToken token);
    Task<StrategyResult[]> AutoCheckAsync(string[] ids, ZapretRequest request, ProbeScope scope, bool fast,
        Action<string> status, Action<StrategyResult> completed, CancellationToken token);
}
