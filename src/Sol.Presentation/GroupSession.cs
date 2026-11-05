using Sol.Core.Profiles;
using Sol.Presentation.Collections;

namespace Sol.Presentation;

public sealed record GroupTargetChoice(string Id, string Name) { public override string ToString() => Name; }

public sealed partial class ShellViewModel
{
    public BulkObservableCollection<ProxyGroup> ProxyGroups { get; } = [];
    public string? SelectedGroupId => _catalog?.State.SelectedGroupId;
    public string TargetName(string id) => _catalog?.State.Groups.FirstOrDefault(g => g.Id == id)?.Name ??
        _catalog?.State.Profiles.FirstOrDefault(p => p.Id == id)?.Name ?? id;
    public GroupTargetChoice[] GroupMembers(string? excluding = null) =>
        Profiles.Select(p => new GroupTargetChoice(p.Id, p.Name))
            .Concat(ProxyGroups.Where(g => g.Id != excluding).Select(g => new GroupTargetChoice(g.Id, "Группа: " + g.Name)))
            .Concat([new("DIRECT", "Напрямую · DIRECT"), new("REJECT", "Блокировать · REJECT")]).ToArray();
    public RuleActionChoice[] GroupRuleActions(string? existing = null)
    {
        var choices = ProxyGroups.Select(g => new RuleActionChoice("group:" + g.Id, "Группа: " + g.Name)).ToList();
        if (existing?.StartsWith("group:", StringComparison.Ordinal) == true && !choices.Any(c => c.Value == existing))
            choices.Add(new(existing, "Назначение: " + TargetName(existing[6..])));
        return choices.ToArray();
    }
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
        try { _ruleBook.ReconcileImportedRules(_catalog.State.ImportedRules, _catalog.State.Subscriptions.Select(s => s.Id).ToHashSet()); }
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
        await RunLiveAsync(async () =>
        {
            await _catalog.SelectGroupMemberAsync(groupId, memberId, _lifetime.Token);
            try { if (Connected) await _connection!.SwitchAsync(BuildRequest(), _lifetime.Token); }
            catch { if (previous is not null) await _catalog.SelectGroupMemberAsync(groupId, previous, _lifetime.Token);throw; }
        });
    }
}
