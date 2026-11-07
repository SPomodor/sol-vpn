using Sol.Core.Zapret;

namespace Sol.Infrastructure.Agent;

public sealed class AgentZapret : IZapretService
{
    private readonly AgentSession _session;
    private readonly Action<AgentStatus> _changed;
    private ZapretSnapshot _last;
    private string _catalogKey;
    public AgentZapret(AgentSession session)
    {
        _session = session;_last = Snapshot;_catalogKey = Key();
        _changed = _ =>
        {
            if (_last != Snapshot) { _last = Snapshot;Changed?.Invoke(Snapshot); }
            var key = Key();if (key != _catalogKey) { _catalogKey = key;CatalogChanged?.Invoke(); }
        };
        session.Changed += _changed;
    }
    private string Key() => string.Join('\n', Presets.Select(p => p.Id));
    public ZapretSnapshot Snapshot => _session.State.Zapret;
    public bool NeedsRecovery => _session.State.ZapretRecovery;
    public IReadOnlyList<ZapretPreset> Presets => _session.State.Presets;
    public event Action<ZapretSnapshot>? Changed;
    public event Action? CatalogChanged;
    public event Action<string>? Log { add { } remove { } }
    public string[] GetArguments(string id) => _session.Client.Call<string[]>(AgentOperation.ZapretArguments, id);
    public Task StartAsync(ZapretRequest request, CancellationToken token) => _session.CommandAsync(AgentOperation.ZapretStart, request, token);
    public Task StopAsync() => _session.CommandAsync(AgentOperation.ZapretStop);
    public Task RecoverAsync() => _session.CommandAsync(AgentOperation.ZapretRecover);
    public async Task<CatalogUpdate> UpdateCatalogAsync(string source, CancellationToken token)
    {
        var result = await _session.Client.CallAsync<CatalogUpdate>(AgentOperation.ZapretUpdate, source, token).ConfigureAwait(false);
        await _session.RefreshAsync(token).ConfigureAwait(false);return result;
    }
    public Task ClearAllStrategiesAsync(CancellationToken token) => _session.CommandAsync(AgentOperation.ZapretClear, token: token);
    public void RestoreBundledStrategies() => _session.Command(AgentOperation.ZapretRestore);
    public string SaveArguments(string id, string arguments)
    {
        var result = _session.Client.Call<string>(AgentOperation.ZapretSave, new AgentEdit(id, arguments));_session.RefreshAsync().GetAwaiter().GetResult();return result;
    }
    public string Compose(string discordId, string youtubeId)
    {
        var result = _session.Client.Call<string>(AgentOperation.ZapretCompose, new AgentEdit(discordId, youtubeId));_session.RefreshAsync().GetAwaiter().GetResult();return result;
    }
    public bool CanCompose(string id) => _session.Client.Call<bool>(AgentOperation.ZapretCanCompose, id);
    public async Task<HostProbeResult[]> ProbeAsync(ProbeScope scope, bool fast, IProgress<HostProbeResult>? progress, CancellationToken token)
    {
        var result = await _session.Client.CallAsync<HostProbeResult[]>(AgentOperation.ZapretProbe, new AgentProbeScope(scope, fast), token).ConfigureAwait(false);
        foreach (var row in result) progress?.Report(row);return result;
    }
    public async Task<StrategyResult[]> AutoCheckAsync(string[] ids, ZapretRequest request, ProbeScope scope, bool fast, Action<string> status, Action<StrategyResult> completed, CancellationToken token)
    {
        status("Проверка стратегий выполняется службой SOL…");
        try
        {
            var result = await _session.Client.CallAsync<StrategyResult[]>(AgentOperation.ZapretAuto, new AgentAuto(ids, request, scope, fast), token).ConfigureAwait(false);
            foreach (var row in result) completed(row);return result;
        }
        finally { await _session.RefreshAsync().ConfigureAwait(false); }
    }
    public ValueTask DisposeAsync() { _session.Changed -= _changed;return ValueTask.CompletedTask; }
}
