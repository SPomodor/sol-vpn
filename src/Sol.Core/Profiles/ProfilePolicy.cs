using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Sol.Core.Routing;

namespace Sol.Core.Profiles;

public sealed partial class ProfileCatalog
{
    private static string PolicyId(string subscription, string kind, string value) => subscription + "-" + kind + "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..24];

    private static (ProxyGroup[] Groups, RouteRule[] Rules, RuleProvider[] RuleProviders) ResolvePolicy(string subscription,
        ImportedConfiguration document, IReadOnlyList<ImportedProxy> imported, ProxyProfile[] profiles,
        Dictionary<string, ImportedProxy[]> providers, ProxyGroup[] oldGroups, ProxyProfile[] previousProfiles)
    {
        var targets = new Dictionary<string, string>(StringComparer.Ordinal);
        var byParameters = profiles.ToDictionary(p => Fingerprint(p.Parameters), p => p.Id);
        foreach (var proxy in imported)
        {
            var id = byParameters[Fingerprint(proxy.Parameters)];
            if (targets.TryGetValue(proxy.Name, out var previous) && previous != id) throw new InvalidOperationException("Имена серверов в конфигурации должны быть однозначными.");
            targets[proxy.Name] = id;
        }
        foreach (var group in document.Groups)
            if (group.Name is "DIRECT" or "REJECT" || !targets.TryAdd(group.Name, PolicyId(subscription, "g", group.Name)))
                throw new InvalidOperationException("Имя группы конфликтует с сервером или встроенным действием.");
        string Resolve(string value) => value is "DIRECT" or "REJECT" ? value : targets.GetValueOrDefault(value)
            ?? throw new InvalidOperationException("Группа или правило ссылается на отсутствующий сервер/группу.");
        var memberBudget = 100000;
        var started = System.Diagnostics.Stopwatch.StartNew();
        var groups = document.Groups.Select(group =>
        {
            var candidates = group.Use.SelectMany(name => providers.TryGetValue(name, out var list) ? list :
                throw new InvalidOperationException("Группа ссылается на отсутствующий источник серверов.")).Select(p => p.Name);
            if (group.IncludeAll) candidates = candidates.Concat(document.Proxies.Select(p => p.Name));
            if (group.IncludeAllProviders) candidates = candidates.Concat(providers.Values.SelectMany(p => p).Select(p => p.Name));
            bool Match(string? pattern, string name)
            {
                if (started.Elapsed > TimeSpan.FromSeconds(2)) throw new InvalidOperationException("Фильтры групп слишком сложны.");
                return string.IsNullOrWhiteSpace(pattern) || Regex.IsMatch(name, pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
            }
            var members = group.Members.Concat(candidates.Where(name => Match(group.Filter, name) &&
                (string.IsNullOrWhiteSpace(group.ExcludeFilter) || !Match(group.ExcludeFilter, name)))).Select(Resolve).Distinct().ToArray();
            if ((memberBudget -= members.Length) < 0) throw new InvalidOperationException("Слишком много участников групп в конфигурации.");
            var id = targets[group.Name];var old = oldGroups.FirstOrDefault(g => g.Id == id);
            var selected = old?.SelectedMemberId;
            if (selected is not null && !members.Contains(selected) && previousProfiles.FirstOrDefault(p => p.Id == selected) is { } previous)
            {
                var replacement = profiles.Where(p => p.Name == previous.Name).ToArray();
                if (replacement.Length == 1) selected = replacement[0].Id;
            }
            if (selected is null || !members.Contains(selected)) selected = group.SelectedMember is { } preferred ? Resolve(preferred) : members.FirstOrDefault();
            return new ProxyGroup(id, group.Name, old?.SourceKind is not null ? old.Kind : group.Kind, members, subscription, selected,
                group.Url, group.IntervalSeconds, group.ToleranceMs, group.Strategy, old?.SourceKind is not null ? group.Kind : null);
        }).ToArray();
        var ruleProviders = (document.RuleProviders ?? []).Select(p =>
        {
            var parameters = System.Text.Json.Nodes.JsonNode.Parse(p.Parameters.GetRawText())!.AsObject();
            if (parameters["proxy"] is { } fetch)
            {
                var name = fetch.ToString();
                if (name == "DIRECT") parameters["proxy"] = "DIRECT";
                else if (name is "PROXY" or "GLOBAL" && !targets.ContainsKey(name)) parameters["proxy"] = "PROXY";
                else
                {
                    var target = Resolve(name);
                    parameters["proxy"] = groups.FirstOrDefault(g => g.Id == target)?.EngineName ?? profiles.FirstOrDefault(server => server.Id == target)?.EngineName
                        ?? throw new InvalidOperationException("Не найден прокси для загрузки набора правил.");
                }
            }
            return new RuleProvider(PolicyId(subscription, "rp", p.Name), subscription, p.Name, System.Text.Json.JsonSerializer.SerializeToElement(parameters));
        }).ToArray();
        var providerMap = ruleProviders.ToDictionary(p => p.Name, p => p.EngineName);
        var occurrences = new Dictionary<string, int>();
        var rules = document.Rules.Select(rule =>
        {
            var value = rule.Value;
            if (rule.Kind == RouteKind.Native)
                value = Regex.Replace(value, @"RULE-SET,([^,)]+)", match => "RULE-SET," +
                    (providerMap.GetValueOrDefault(match.Groups[1].Value.Trim()) ?? throw new InvalidOperationException("Правило ссылается на отсутствующий источник правил.")));
            var target = rule.Target;
            var action = target switch { "DIRECT" => RouteAction.Direct, "REJECT" or "BLOCK" => RouteAction.Reject,
                "PROXY" or "GLOBAL" when !targets.ContainsKey(target) => RouteAction.Proxy, _ => RouteAction.Group };
            var targetId = action == RouteAction.Group ? target is "REJECT-DROP" or "PASS" or "COMPATIBLE" ? target : Resolve(target) : null;
            var key = rule.Kind + ":" + rule.Value + ":" + rule.NoResolve;
            var ordinal = occurrences.GetValueOrDefault(key);occurrences[key] = ordinal + 1;
            return new RouteRule(PolicyId(subscription, "r", key + ":" + ordinal), rule.Kind, value, action, TargetId: targetId, SubscriptionId: subscription, NoResolve: rule.NoResolve);
        }).ToArray();
        return (groups, rules, ruleProviders);
    }

    public Task SelectGroupAsync(string id, CancellationToken token = default) => UpdateAsync(state =>
        state.Groups.Any(g => g.Id == id) ? state with { SelectedGroupId = id } : throw new InvalidOperationException("Группа больше не существует."), token);
    public Task SelectGroupMemberAsync(string id, string member, CancellationToken token = default) => UpdateAsync(state =>
    {
        var group = state.Groups.FirstOrDefault(g => g.Id == id) ?? throw new InvalidOperationException("Группа больше не существует.");
        if (group.Kind != ProxyGroupKind.Select || !group.Members.Contains(member)) throw new InvalidOperationException("Выбор недоступен для этой группы.");
        return state with { Groups = state.Groups.Select(g => g.Id == id ? g with { SelectedMemberId = member } : g).ToArray() };
    }, token);
    public Task SetGroupKindAsync(string id, ProxyGroupKind? kind, CancellationToken token = default) => UpdateAsync(state =>
    {
        var group = state.Groups.FirstOrDefault(g => g.Id == id) ?? throw new InvalidOperationException("Группа больше не существует.");
        var replacement = kind is { } chosen ? group with { Kind = chosen, SourceKind = group.SubscriptionId is null ? null : group.SourceKind ?? group.Kind }
            : group with { Kind = group.SourceKind ?? group.Kind, SourceKind = null };
        return state with { Groups = state.Groups.Select(g => g.Id == id ? replacement : g).ToArray() };
    }, token);
    public Task SaveGroupAsync(ProxyGroup group, CancellationToken token = default) => UpdateAsync(state =>
    {
        if (group.SubscriptionId is not null || state.Groups.Any(g => g.Id == group.Id && g.SubscriptionId is not null))
            throw new InvalidOperationException("Для редактирования группы подписки сохраните собственную копию.");
        return state with { Groups = state.Groups.Where(g => g.Id != group.Id).Append(group).ToArray() };
    }, token);
    public Task DeleteGroupAsync(string id, CancellationToken token = default) => UpdateAsync(state =>
    {
        if (state.Groups.Any(g => g.Id == id && g.SubscriptionId is not null)) throw new InvalidOperationException("Эта группа управляется подпиской.");
        if (state.Groups.Any(g => g.Members.Contains(id))) throw new InvalidOperationException("Группа используется другой группой.");
        return state with { Groups = state.Groups.Where(g => g.Id != id).ToArray(), SelectedGroupId = state.SelectedGroupId == id ? null : state.SelectedGroupId };
    }, token);
}
