using Sol.Core.Routing;
using System.Text.Json;
using Sol.Core.Connections;
using Sol.Infrastructure.Windows;
using System.Diagnostics;

namespace Sol.Infrastructure.Zapret;

public sealed class ZapretService : IZapretService
{
    private readonly CommunityZapret _community;
    private readonly ZapretPresets _presets;
    private readonly ZapretProcess _process;
    private readonly IGeoDataCatalog _geo;
    private readonly Func<bool> _administrator;
    private readonly SemaphoreSlim _operations = new(1);
    private readonly HttpClient _http = new(new SocketsHttpHandler { UseCookies = false }) { Timeout = TimeSpan.FromMinutes(2) };
    private ZapretRequest? _request;
    private bool _disposed;
    private readonly Dictionary<string, DateTimeOffset> _catalogRetry = [];
    private readonly TcpTimestamps _timestamps;
    private IDisposable? _sessionLease;
    private readonly string _dataDirectory;
    private int _catalogGeneration;
    public bool NeedsRecovery => _timestamps.NeedsRecovery;
    public ZapretSnapshot Snapshot { get; private set; } = new();
    public event Action<ZapretSnapshot>? Changed;
    public event Action<string>? Log;
    public event Action? CatalogChanged;
    public IReadOnlyList<ZapretPreset> Presets => _presets.All;
    public ZapretService(string bundleDirectory, string dataDirectory, IGeoDataCatalog geo, Func<bool> administrator)
    {
        _community = new(dataDirectory);_presets = new(_community);_geo = geo;_administrator = administrator;
        _dataDirectory = dataDirectory;
        using var process = Process.GetCurrentProcess();
        _timestamps = new(dataDirectory, new NetshTcpTimestampBackend(), new(Guid.NewGuid(), process.Id, process.StartTime.ToUniversalTime()), IsOwnerAlive);
        _process = new(bundleDirectory, Path.Combine(dataDirectory, "runtime"));
        _process.Log += text => Log?.Invoke(text);
        _process.Exited += () => _ = HandleExitAsync();
    }
    public string[] GetArguments(string id) => _community.Find(id)?.Arguments.ToArray()
        ?? throw new InvalidOperationException("Редактирование доступно для стратегий каталога.");
    public void ImportLegacyCatalogs(Sol.Infrastructure.Agent.AgentCatalogMigration migration)
    {
        if (Snapshot.Running || Snapshot.Transition) throw new InvalidOperationException("Перенос стратегий доступен при выключенном zapret2.");
        LegacyCatalogMigration.Import(_dataDirectory, _community, migration);CatalogChanged?.Invoke();
    }

    public async Task StartAsync(ZapretRequest request, CancellationToken token)
    {
        await _operations.WaitAsync(token).ConfigureAwait(false);
        var previous = Snapshot.Running ? _request : null;
        try { await StartCoreAsync(request, token).ConfigureAwait(false); }
        catch (Exception original)
        {
            if (previous is not null && !_process.Running)
            {
                try { await StartCoreAsync(previous, CancellationToken.None).ConfigureAwait(false); }
                catch { throw new InvalidOperationException("Новая стратегия и восстановление прежней не запустились. Обход выключен; проверьте журнал.", original); }
                throw new InvalidOperationException("Новая стратегия не запустилась. Прежняя стратегия восстановлена.", original);
            }
            throw;
        }
        finally { ReleaseLeaseIfStopped();_operations.Release(); }
    }
    private async Task StartCoreAsync(ZapretRequest request, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_administrator()) throw new InvalidOperationException("Для zapret2 запустите SOL от имени администратора.");
        _sessionLease ??= NetworkSessionLease.Acquire(_dataDirectory);
        var preset = _presets.Get(request.Options.PresetId);
        var options = await WithRuleHostsAsync(request, token).ConfigureAwait(false);
        var directory = await _process.PrepareAsync(token).ConfigureAwait(false);
        string[] arguments;
        try
        {
            var index = await Sol.Infrastructure.Windows.PhysicalInterface.GetIndexAsync(token).ConfigureAwait(false);
            arguments = ["--wf-iface=" + index, .. _presets.BuildArguments(directory, options, request.VpnConnected)];
        }
        catch { ZapretProcess.DeleteSession(directory);throw; }
        try
        {
            Publish(Snapshot with { Transition = true });
            await _process.StopAsync().ConfigureAwait(false);
            if (preset.RequiresTcpTimestamps) await _timestamps.EnableAsync().ConfigureAwait(false);
            else if (_timestamps.OwnsLease) await _timestamps.RestoreAsync().ConfigureAwait(false);
            await _process.StartAsync(directory, arguments, token).ConfigureAwait(false);
            _request = request;Publish(new(true, preset.Id));
            if (!_process.Running) throw new InvalidOperationException("zapret2 завершился при подключении.");
        }
        catch (Exception startError)
        {
            Exception? cleanupError = null;
            try { await _process.StopAsync().ConfigureAwait(false); }
            catch (Exception error) { cleanupError = error; }
            try { if (_timestamps.OwnsLease) await _timestamps.RestoreAsync().ConfigureAwait(false); }
            catch (Exception error) { cleanupError = error; }
            finally { ZapretProcess.DeleteSession(directory);_request = null;Publish(new(Error: "Не удалось запустить zapret2. Проверьте журнал и восстановление сети.")); }
            if (cleanupError is not null) throw new InvalidOperationException("zapret2 не запущен; восстановление системных настроек не завершено. Используйте диагностику.", startError);
            throw;
        }
    }
    public async Task StopAsync()
    {
        await _operations.WaitAsync().ConfigureAwait(false);
        try
        {
            Publish(Snapshot with { Transition = true });
            try { await _process.StopAsync().ConfigureAwait(false); }
            finally { if (_timestamps.OwnsLease) await _timestamps.RestoreAsync().ConfigureAwait(false); }
            _request = null;Publish(new());
        }
        catch { _request = null;Publish(new(Error: "zapret2 остановлен, но восстановление настроек не завершено. Используйте диагностику."));throw; }
        finally { ReleaseLeaseIfStopped();_operations.Release(); }
    }
    private async Task HandleExitAsync()
    {
        await _operations.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_process.Running || !Snapshot.Running || _disposed) return;
            var message = "Процесс zapret2 завершился. Проверьте журнал.";
            try { if (_timestamps.OwnsLease) await _timestamps.RestoreAsync().ConfigureAwait(false); }
            catch { message += " TCP timestamps требуют восстановления в диагностике."; }
            _request = null;Publish(new(Error: message));
        }
        finally { ReleaseLeaseIfStopped();_operations.Release(); }
    }
    public async Task RecoverAsync()
    {
        await StopAsync().ConfigureAwait(false);
        await _operations.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_timestamps.NeedsRecovery)
            {
                if (!_administrator()) throw new InvalidOperationException("Для восстановления TCP timestamps запустите SOL от администратора.");
                await _timestamps.RestoreAsync().ConfigureAwait(false);
            }
        }
        finally { _operations.Release(); }
    }
    private static bool IsOwnerAlive(ProxyOwner owner)
    {
        try { using var process = Process.GetProcessById(owner.ProcessId);return !process.HasExited && Math.Abs((process.StartTime.ToUniversalTime() - owner.StartedAt.UtcDateTime).TotalSeconds) < 1; }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return true; }
    }
    private async Task<ZapretOptions> WithRuleHostsAsync(ZapretRequest request, CancellationToken token)
    {
        var explicitHosts = new List<string>();var mixedHosts = new List<string>();
        foreach (var rule in request.Rules.Where(r => r.Enabled && (r.Action == RouteAction.Zapret || r.CombinesZapret)))
        {
            // AUTO on IP/process remains a VPN decision; packet host lists cannot express it.
            if (rule.Kind is not (RouteKind.Domain or RouteKind.FullDomain or RouteKind.CustomSet or RouteKind.Geosite))
            { if (rule.Action == RouteAction.Zapret) throw new InvalidOperationException("ZAPRET поддерживает только домены.");continue; }
            var target = rule.Action == RouteAction.Zapret ? explicitHosts : mixedHosts;
            switch (rule.Kind)
            {
                case RouteKind.Domain: target.Add(RuleInput.NormalizeValue(rule.Kind, rule.Value));break;
                case RouteKind.FullDomain: target.Add("^" + RuleInput.NormalizeValue(rule.Kind, rule.Value));break;
                case RouteKind.CustomSet:
                    var set = request.DomainSets.FirstOrDefault(s => s.Name.Equals(rule.Value, StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidOperationException("Не найден доменный набор правила ZAPRET.");
                    foreach (var domain in set.Domains)
                    {
                        var full = domain.StartsWith("full:", StringComparison.OrdinalIgnoreCase);
                        target.Add((full ? "^" : "") + RuleInput.NormalizeValue(full ? RouteKind.FullDomain : RouteKind.Domain, domain));
                    }
                    break;
                case RouteKind.Geosite:
                    var entries = await _geo.GetDomainsAsync(rule.Value, token).ConfigureAwait(false);
                    if (entries.Any(d => d.Type is not (2 or 3))) throw new InvalidOperationException("Для ZAPRET извлеките GEOSITE в собственный набор: regexp/keyword не поддерживаются.");
                    foreach (var entry in entries) target.Add((entry.Type == 3 ? "^" : "") + RuleInput.NormalizeValue(entry.Type == 3 ? RouteKind.FullDomain : RouteKind.Domain, entry.Value));
                    break;
            }
        }
        return request.Options with { RuleHostList = ZapretRuleTargets.Canonical(explicitHosts), MixedHostList = ZapretRuleTargets.Canonical(mixedHosts) };
    }

    public Task<CatalogUpdate> UpdateCatalogAsync(string source, CancellationToken token) => UpdateCatalogAsync(source, token, null);
    private async Task<CatalogUpdate> UpdateCatalogAsync(string source, CancellationToken token, int? generation)
    {
        await _operations.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (generation is { } expected && expected != Volatile.Read(ref _catalogGeneration)) throw new InvalidOperationException("Автообновление отменено после очистки стратегий.");
            if (Snapshot.Running) throw new InvalidOperationException("Перед обновлением каталога выключите zapret2.");
            CompletePendingCatalogClear();
            if (source == "flowseal")
            {
                var result = await FlowsealCatalog.UpdateAsync(_http, _community.FlowsealPath, _community.FlowsealAssets, token).ConfigureAwait(false);
                CatalogChanged?.Invoke();
                return new(result.Accepted, result.Added, result.Skipped, result.Commit);
            }
            var update = source switch
            {
                "asterlike" => await AsterlikeCatalogUpdate.UpdateAsync(_http, _community.AsterlikePath, token).ConfigureAwait(false),
                "noob" => await OnlineZapretCatalog.UpdateAsync(_http, _community.NoobPath, token).ConfigureAwait(false),
                _ => throw new InvalidOperationException("Неизвестный источник каталога.")
            };
            CatalogChanged?.Invoke();return new(update.Accepted, update.Added, update.Skipped, update.Commit);
        }
        finally { _operations.Release(); }
    }
    public async Task ClearAllStrategiesAsync(CancellationToken token)
    {
        await _operations.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (Snapshot.Running) throw new InvalidOperationException("Сначала выключите zapret2.");
            // The durable marker hides every source even if deletion is interrupted.
            _community.BeginClear();Interlocked.Increment(ref _catalogGeneration);CompletePendingCatalogClear();
        }
        finally { _operations.Release();CatalogChanged?.Invoke(); }
    }
    private void CompletePendingCatalogClear()
    {
        if (!_community.ClearPending) return;
        foreach (var path in new[] { _community.FlowsealPath, _community.AsterlikePath, _community.NoobPath, _community.GeneratedPath })
            if (File.Exists(path)) File.Delete(path);
        _community.CompleteClear();
    }
    public void RestoreBundledStrategies()
    {
        if (!_operations.Wait(0)) throw new InvalidOperationException("Сначала завершите операцию zapret2.");
        try { ObjectDisposedException.ThrowIf(_disposed, this);CompletePendingCatalogClear();_community.RestoreBundled(); }
        finally { _operations.Release(); }
        CatalogChanged?.Invoke();
    }
    public string SaveArguments(string id, string arguments)
    {
        var source = _community.Find(id) ?? throw new InvalidOperationException("Стратегия не найдена.");
        var edited = StrategyEdits.Create(source, arguments);
        StrategyComposition.Save(OnlineZapretCatalog.Read(_community.GeneratedPath).Profiles.Append(edited), _community.GeneratedPath);
        return edited.Id;
    }
    public string Compose(string discordId, string youtubeId)
    {
        var discord = _community.Find(discordId) ?? throw new InvalidOperationException("Нет стратегии Discord.");
        var youtube = _community.Find(youtubeId) ?? throw new InvalidOperationException("Нет стратегии YouTube.");
        var profile = StrategyComposition.Create(discord, youtube);
        StrategyComposition.Save(OnlineZapretCatalog.Read(_community.GeneratedPath).Profiles.Append(profile), _community.GeneratedPath);
        return profile.Id;
    }
    public bool CanCompose(string id) => _community.Find(id) is { } profile && StrategyComposition.CanCompose(profile);
    public Task<HostProbeResult[]> ProbeAsync(ProbeScope scope, bool fast, IProgress<HostProbeResult>? progress, CancellationToken token) =>
        DetailedServiceProbes.RunTimedAsync(scope, progress, token, fast ? TimeSpan.FromSeconds(3) : null);

    public async Task RefreshDueCatalogsAsync(Sol.Core.Settings.UserPreferences settings, CancellationToken token)
    {
        var generation = Volatile.Read(ref _catalogGeneration);
        if (Snapshot.Running) return;
        foreach (var (source, enabled, path) in new[] { ("flowseal", settings.AutoUpdateFlowsealCatalog, _community.FlowsealPath),
            ("asterlike", settings.AutoUpdateAsterlikeCatalog, _community.AsterlikePath), ("noob", settings.AutoUpdateNoobCatalog, _community.NoobPath) })
        {
            if (generation != Volatile.Read(ref _catalogGeneration)) return;
            if (!enabled || (File.Exists(path) && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < TimeSpan.FromDays(1)) ||
                (_catalogRetry.TryGetValue(source, out var retry) && retry > DateTimeOffset.UtcNow)) continue;
            try
            {
                var result = await UpdateCatalogAsync(source, token, generation).ConfigureAwait(false);
                _catalogRetry.Remove(source);Log?.Invoke($"Каталог {source} обновлён автоматически: {result.Accepted} стратегий.");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException or JsonException or ArgumentException)
            {
                if (generation != Volatile.Read(ref _catalogGeneration)) return;
                _catalogRetry[source] = DateTimeOffset.UtcNow.AddHours(1);
                Log?.Invoke($"Каталог {source} не обновлён; сохранённая версия доступна. Повтор через час.");
            }
        }
    }

    public async Task<StrategyResult[]> AutoCheckAsync(string[] ids, ZapretRequest request, ProbeScope scope, bool fast,
        Action<string> status, Action<StrategyResult> completed, CancellationToken token)
    {
        await _operations.WaitAsync(token).ConfigureAwait(false);
        var previous = _request;
        try
        {
            var candidates = ids.Distinct().Select(_presets.Get).ToArray();
            if (candidates.Length is 0 or > 256) throw new InvalidOperationException("Выберите от 1 до 256 совместимых стратегий.");
            if (!_administrator()) throw new InvalidOperationException("Для подбора zapret2 запустите SOL от администратора.");
            _sessionLease ??= NetworkSessionLease.Acquire(_dataDirectory);
            var result = await StrategyAutoCheck.RunAsync(candidates,
                async preset =>
                {
                    if (preset is null)
                    {
                        await _process.StopAsync();if (_timestamps.OwnsLease) await _timestamps.RestoreAsync();Publish(new());
                    }
                    else await StartCoreAsync(request with { Options = request.Options with { PresetId = preset.Id } }, token);
                }, ct => ProbeAsync(scope, fast, null, ct),
                async () =>
                {
                    try
                    {
                        await _process.StopAsync();if (_timestamps.OwnsLease) await _timestamps.RestoreAsync();_request = null;Publish(new());
                        if (previous is not null) await StartCoreAsync(previous, CancellationToken.None);
                    }
                    catch (Exception error)
                    {
                        _request = null;Publish(new(Error: "После подбора исходное состояние не восстановлено. Проверьте журнал и восстановление сети."));
                        throw new InvalidOperationException("Восстановление после подбора не завершено. Используйте диагностику.", error);
                    }
                }, status, score => completed(new(score.Id, score.Name, score.Hosts, score.Error)), token).ConfigureAwait(false);
            return result.Scores.Select(score => new StrategyResult(score.Id, score.Name, score.Hosts, score.Error)).ToArray();
        }
        finally { ReleaseLeaseIfStopped();_operations.Release(); }
    }
    private void ReleaseLeaseIfStopped()
    {
        if (!_process.Running && !Snapshot.Transition) { _sessionLease?.Dispose();_sessionLease = null; }
    }
    private void Publish(ZapretSnapshot state) { Snapshot = state;Changed?.Invoke(state); }
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;_disposed = true;
        try { await StopAsync().ConfigureAwait(false); }
        finally { _http.Dispose(); }
    }
}
