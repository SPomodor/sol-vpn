using Sol.Core.Profiles;
using Sol.Core.Connections;
using Sol.Presentation.Collections;

namespace Sol.Presentation;

public sealed partial class ShellViewModel
{
    private bool _mergeSubscriptions;
    public bool MergeSubscriptions { get => _mergeSubscriptions;set { Set(ref _mergeSubscriptions, value);RefreshViews(); } }
    public ServerProfile[] ScopedProfiles => Profiles.Where(p => MergeSubscriptions || p.SubscriptionId == SelectedSubscriptionId).ToArray();
    public ProxyGroup[] ScopedProxyGroups => ProxyGroups.Where(g => g.SubscriptionId is not null && (MergeSubscriptions || g.SubscriptionId == SelectedSubscriptionId)).ToArray();
    private void EnsureSelectedSubscription()
    {
        if (Subscriptions.Any(s => s.Id == SelectedSubscriptionId)) return;
        var groupSource = ProxyGroups.FirstOrDefault(g => g.Id == SelectedGroupId)?.SubscriptionId;
        SelectedSubscriptionId = Subscriptions.FirstOrDefault(s => s.Id == (groupSource ?? Selected?.SubscriptionId))?.Id ?? Subscriptions.FirstOrDefault()?.Id;
    }
    public BulkObservableCollection<ProxyGroup> ProxyGroups { get; } = [];
    public string? SelectedGroupId => _catalog?.State.PrimaryGroupId();
    private readonly Dictionary<string, ProxyRuntime> _proxyRuntime = [];
    private bool _readingProxyRuntime;
    private int _proxyRuntimeRevision;
    public string ProxyRuntimeStatus { get; private set; } = "";
    public string ServerProtocol(string id)
    {
        var profile = _catalog?.State.Profiles.FirstOrDefault(p => p.Id == id);
        if (profile is null) return _demo ? "VLESS" : "";
        return profile.Parameters.TryGetProperty("type", out var type) ? type.GetString() == "wireguard" ? "WireGuard" : type.GetString() ?? "" : "";
    }
    public string? CurrentGroupMember(string? id)
    {
        if (id is null) return SelectedGroupId ?? Selected?.Id;
        var group = ProxyGroups.FirstOrDefault(g => g.Id == id);
        if (group is null) return null;
        if (group.Kind == ProxyGroupKind.Select) return group.SelectedMemberId ?? group.Members.FirstOrDefault();
        return Connected && _proxyRuntime.TryGetValue(id, out var state) ? state.SelectedId : null;
    }
    public string GroupCurrentLabel(string? id)
    {
        if (id is not null && ProxyGroups.FirstOrDefault(g => g.Id == id)?.Kind == ProxyGroupKind.LoadBalance) return "Распределение подключений";
        var selected = CurrentGroupMember(id);
        if (selected is null) return Connected ? "Ожидание состояния ядра" : "Автовыбор после подключения";
        var label = TargetName(selected);var visited = new HashSet<string>();
        while (visited.Add(selected) && ProxyGroups.Any(g => g.Id == selected) && CurrentGroupMember(selected) is { } child)
        { label += " → " + TargetName(child);selected = child; }
        return label;
    }
    public string GroupMemberPing(string id) => _pings.TryGetValue(id, out var value) ? value :
        Connected && _proxyRuntime.TryGetValue(id, out var state) && state.DelayMs is { } delay ? delay + " мс" : "—";
    public async Task RefreshProxyRuntimeAsync(CancellationToken token)
    {
        if (_readingProxyRuntime || !Connected || _connection is null) return;
        _readingProxyRuntime = true;
        var revision = _proxyRuntimeRevision;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        try
        {
            var state = await _connection.ReadProxyRuntimeAsync(request.Token);
            if (request.IsCancellationRequested || !Connected || revision != _proxyRuntimeRevision) return;
            _proxyRuntime.Clear();foreach (var proxy in state) _proxyRuntime[proxy.Id] = proxy;
            ProxyRuntimeStatus = "";Changed(nameof(CurrentGroupMember));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || _lifetime.IsCancellationRequested) { }
        catch (Exception) when (revision == _proxyRuntimeRevision && Connected)
        { _proxyRuntime.Clear();ProxyRuntimeStatus = "Состояние групп временно недоступно";Changed(nameof(ProxyRuntimeStatus)); }
        catch (Exception) { /* A completed request for an older connection has no authority over the current page. */ }
        finally { _readingProxyRuntime = false; }
    }
    public string[] GroupProfileIds(string? id)
    {
        if (id is null) return Profiles.Select(p => p.Id).ToArray();
        var groups = ProxyGroups.ToDictionary(g => g.Id);var profiles = Profiles.Select(p => p.Id).ToHashSet();
        var result = new HashSet<string>();var visited = new HashSet<string>();
        void Visit(string member)
        {
            if (!visited.Add(member)) return;
            if (profiles.Contains(member)) result.Add(member);
            else if (groups.TryGetValue(member, out var group)) foreach (var child in group.Members) Visit(child);
        }
        Visit(id);return result.ToArray();
    }
    public string TargetName(string id) => ProxyGroups.FirstOrDefault(g => g.Id == id)?.Name ?? Profiles.FirstOrDefault(p => p.Id == id)?.Name ?? id;
    public RuleActionChoice[] GroupRuleActions(string? existing = null, string? sourceId = null)
    {
        var target = existing?.StartsWith("group:", StringComparison.Ordinal) == true ? existing[6..] : null;
        sourceId ??= ProxyGroups.FirstOrDefault(g => g.Id == target)?.SubscriptionId ?? Profiles.FirstOrDefault(p => p.Id == target)?.SubscriptionId ?? SelectedSubscriptionId;
        var choices = ProxyGroups.Where(g => g.SubscriptionId is not null && (MergeSubscriptions || g.SubscriptionId == sourceId)).Select(g => new RuleActionChoice("group:" + g.Id, g.Name, true))
            .Concat(Profiles.Where(p => MergeSubscriptions || p.SubscriptionId == sourceId).Select(p => new RuleActionChoice("group:" + p.Id, p.Name))).ToList();
        if (existing?.StartsWith("group:", StringComparison.Ordinal) == true && !choices.Any(c => c.Value == existing))
            choices.Add(new(existing, TargetName(existing[6..]), ProxyGroups.Any(g => g.Id == existing[6..])));
        return choices.ToArray();
    }
    public RuleActionChoice[] RuleTargetChoices(string? existing = null, string? sourceId = null)
    {
        var targets = GroupRuleActions(existing, sourceId);
        var ordered = targets.Where(t => t.Emphasized).OrderBy(t => t.Label.Equals("PROXY", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .Concat(new RuleEditorModel(null).ActionChoices).Concat(targets.Where(t => !t.Emphasized)).ToArray();
        var duplicates = ordered.GroupBy(t => t.Label, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return ordered.Select(choice =>
        {
            var label = choice.Label;
            if (duplicates.Contains(label) && choice.Value.StartsWith("group:", StringComparison.Ordinal))
            {
                var id = choice.Value[6..];var source = ProxyGroups.FirstOrDefault(g => g.Id == id)?.SubscriptionId ?? Profiles.FirstOrDefault(p => p.Id == id)?.SubscriptionId;
                label += " · " + (Subscriptions.FirstOrDefault(s => s.Id == source)?.Name ?? (choice.Emphasized ? "Локальная группа" : "Сервер"));
            }
            var candidate = label;var number = 2;while (!used.Add(candidate)) candidate = label + " (" + number++ + ")";
            return choice with { Label = candidate };
        }).ToArray();
    }
    public string? DefaultRuleTarget(string? sourceId)
    {
        if (sourceId is null) return SelectedGroupId ?? Selected?.Id;
        return ProxyGroups.FirstOrDefault(g => g.SubscriptionId == sourceId && g.Name.Equals("PROXY", StringComparison.OrdinalIgnoreCase))?.Id
            ?? ProxyGroups.FirstOrDefault(g => g.Id == SelectedGroupId && g.SubscriptionId == sourceId)?.Id
            ?? (Selected?.SubscriptionId == sourceId ? Selected.Id : null)
            ?? Profiles.FirstOrDefault(p => p.SubscriptionId == sourceId)?.Id;
    }
    private readonly HashSet<string> _zapretRuleTargets = [];
    private bool _defaultTargetUsesZapret;
    public bool TargetUsesZapret(string id) => _ruleBook is not null
        ? _zapretRuleTargets.Contains(id) || _defaultTargetUsesZapret && (SelectedGroupId ?? Selected?.Id) == id
        : _rules.Values.Any(rule => rule.Enabled && (rule.UseZapret || rule.Direction == "vpn-zapret") && (rule.Direction == "group:" + id || rule.Direction is "vpn" or "vpn-zapret" && (SelectedGroupId ?? Selected?.Id) == id));
    public bool IsNativeRule(string id) => _ruleBook?.State.Rules.Any(r => r.Id == id && r.Kind == Sol.Core.Routing.RouteKind.Native) == true;
    private string RuleDisplayValue(Sol.Core.Routing.RouteRule rule)
    {
        var value = rule.Value == "MATCH" ? "Весь оставшийся трафик" : rule.Value;
        foreach (var provider in _catalog?.State.RuleProviders ?? []) value = value.Replace(provider.EngineName, provider.Name, StringComparison.Ordinal);
        return value;
    }
    private void ReconcileImportedRules(bool fail = false)
    {
        if (_catalog is null || _ruleBook is null) return;
        try { _ruleBook.ReconcileImportedRules(_catalog.State.ImportedRules, _catalog.State.Subscriptions.Select(s => s.Id).ToHashSet(),
            _catalog.State.Profiles.Select(p => p.Id).Concat(_catalog.State.Groups.Select(g => g.Id)).Concat(["DIRECT", "REJECT", "REJECT-DROP", "PASS", "COMPATIBLE"]).ToHashSet(),
            _catalog.State.RuleProviders.Select(p => p.EngineName).ToHashSet()); }
        catch (Exception error) when (!fail) { ReportError(error); }
    }
    public async Task SaveProxyGroupAsync(ProxyGroup group)
    {
        if (_catalog is null || !CanConfigure) throw new InvalidOperationException("Группы сейчас недоступны для изменения.");
        await RunLiveAsync(() => _catalog.SaveGroupAsync(group, _lifetime.Token));
        Notice("Группа сохранена.");
    }
    public async Task DeleteProxyGroupAsync(string id)
    {
        if (_catalog is null || !CanConfigure) return;
        if (_ruleBook?.State.Rules.Any(r => r.TargetId == id) == true) throw new InvalidOperationException("Группа используется правилами.");
        if (Connected && _catalog.State.SelectedGroupId == id) throw new InvalidOperationException("Сначала выберите другую группу или сервер.");
        await RunLiveAsync(() => _catalog.DeleteGroupAsync(id, _lifetime.Token));
    }
    public async Task ChooseProxyGroupAsync(string id)
    {
        if (_catalog is null || !CanConfigure) return;
        var previousGroup = _catalog.State.SelectedGroupId;var previousProfile = _catalog.State.SelectedId;
        await RunLiveAsync(async () =>
        {
            await _catalog.SelectGroupAsync(id, _lifetime.Token);
            try { if (Connected) await _connection!.SwitchAsync(BuildRequest(), _lifetime.Token); }
            catch
            {
                if (previousGroup is not null) await _catalog.SelectGroupAsync(previousGroup, _lifetime.Token);
                else if (previousProfile is not null) await _catalog.SelectAsync(previousProfile, _lifetime.Token);
                throw;
            }
        });
    }
    public async Task ChooseGroupMemberAsync(string groupId, string memberId)
    {
        if (_catalog is null || !CanConfigure) return;
        var previous = _catalog.State.Groups.First(g => g.Id == groupId).SelectedMemberId;
        var previousGroup = _catalog.State.SelectedGroupId;var previousProfile = _catalog.State.SelectedId;
        await RunLiveAsync(async () =>
        {
            await _catalog.SelectGroupMemberAsync(groupId, memberId, _lifetime.Token);
            var group = _catalog.State.Groups.First(g => g.Id == groupId);var source = group.SubscriptionId;
            var activeSource = _catalog.State.Groups.FirstOrDefault(g => g.Id == SelectedGroupId)?.SubscriptionId ?? Selected?.SubscriptionId;
            if (source is not null && source != activeSource && (!MergeSubscriptions || group.Name.Equals("PROXY", StringComparison.OrdinalIgnoreCase)))
                await _catalog.SelectGroupAsync(groupId, _lifetime.Token);
            try { if (Connected) await _connection!.SwitchAsync(BuildRequest(), _lifetime.Token); }
            catch
            {
                if (previous is not null) await _catalog.SelectGroupMemberAsync(groupId, previous, _lifetime.Token);
                if (previousGroup is not null) await _catalog.SelectGroupAsync(previousGroup, _lifetime.Token);
                else if (previousProfile is not null) await _catalog.SelectAsync(previousProfile, _lifetime.Token);
                throw;
            }
        });
    }
}
