namespace Sol.Core.Routing;

public sealed partial class RuleBook
{
    private readonly IRoutingStore _store;
    private readonly IRuleDocumentCodec _codec;
    private readonly object _gate = new();
    private RoutingSnapshot _snapshot;
    public RoutingState State => _snapshot.Value;
    public Guid Revision => _snapshot.Revision;
    public event Action? Changed;
    public RuleBook(IRoutingStore store, IRuleDocumentCodec codec) { _store = store; _codec = codec; _snapshot = store.Load(); }
    public void SaveRule(RouteRule rule) => Update(state =>
    {
        rule = rule with { Value = RuleInput.NormalizeValue(rule.Kind, rule.Value) };
        var list = state.Rules.ToList();
        var index = list.FindIndex(r => r.Id == rule.Id);
        if (index < 0)
        {
            var imported = list.FindIndex(r => r.SubscriptionId is not null);
            if (rule.SubscriptionId is not null)
            {
                rule = rule with { Modified = true };
                var first = list.FindIndex(r => r.SubscriptionId == rule.SubscriptionId);
                if (first >= 0) list.Insert(first, rule); else list.Add(rule);
            }
            else if (imported >= 0) list.Insert(imported, rule); else list.Add(rule);
        }
        else list[index] = rule with { SubscriptionId = list[index].SubscriptionId, Modified = list[index].SubscriptionId is not null || list[index].Modified };
        return state with { Rules = list.ToArray() };
    });
    public void Toggle(string id) => Update(state => state with { Rules = state.Rules.Select(rule => rule.Id == id ? rule with { Enabled = !rule.Enabled, Modified = rule.SubscriptionId is not null || rule.Modified } : rule).ToArray() });
    public void Delete(string id) => Update(state => state with { Rules = state.Rules.Where(rule => rule.Id != id).ToArray(),
        IgnoredImportedRuleIds = state.Rules.Any(r => r.Id == id && r.SubscriptionId is not null) ? state.IgnoredImportedRuleIds.Append(id).Distinct().ToArray() : state.IgnoredImportedRuleIds });
    public void Move(string id, string targetId, bool after) => Update(state =>
    {
        var list = state.Rules.ToList();
        var rule = list.FirstOrDefault(r => r.Id == id);
        var target = list.FirstOrDefault(r => r.Id == targetId);
        if (rule is null || target is null || rule == target) return state;
        list.Remove(rule);
        list.Insert(list.IndexOf(target) + (after ? 1 : 0), rule);
        return state with { Rules = list.ToArray() };
    });
    public string Export(string? source = null) => _codec.Export(State.Rules.Where(r => source is null || r.SubscriptionId == source).ToArray(), source);
    public int ValidateDocument(string text, string? source = null) => _codec.Parse(text, source).Count;
    public int SaveDocument(string text, Guid expectedRevision, string? source = null)
    {
        var parsed = _codec.Parse(text, source);
        lock (_gate)
        {
            if (_snapshot.Revision != expectedRevision) throw new InvalidOperationException("Правила изменены. Перечитайте список перед сохранением.");
            var scoped = State.Rules.Where(r => source is null || r.SubscriptionId == source).ToArray();
            var old = scoped.GroupBy(rule => (rule.Kind, rule.Value, rule.Action)).ToDictionary(g => g.Key, g => new Queue<RouteRule>(g));
            var rules = parsed.Select(rule => old.TryGetValue((rule.Kind, rule.Value, rule.Action), out var matches) && matches.TryDequeue(out var previous)
                ? rule with { Id = previous.Id, SubscriptionId = previous.SubscriptionId, Modified = previous.Modified ||
                    previous.SubscriptionId is not null && (rule.Enabled != previous.Enabled || rule.TargetId != previous.TargetId || rule.NoResolve != previous.NoResolve || rule.UseZapret != previous.UseZapret) } : rule with { SubscriptionId = source, Modified = source is not null }).ToArray();
            var removedSources = scoped.Where(r => r.SubscriptionId is not null && !rules.Any(current => current.Id == r.Id)).Select(r => r.Id);
            var all = source is null ? rules : State.Rules.Where(r => r.SubscriptionId != source).ToArray();
            if (source is not null)
            {
                var list = all.ToList();var position = Array.FindIndex(State.Rules, r => r.SubscriptionId == source);
                list.InsertRange(position < 0 ? list.Count : Math.Min(position, list.Count), rules);all = list.ToArray();
            }
            Commit(State with { Rules = all, IgnoredImportedRuleIds = State.IgnoredImportedRuleIds.Concat(removedSources).Distinct().ToArray() });
            return rules.Length;
        }
    }
    public void SaveSet(string name, string[] domains) => Update(state => state with
    {
        DomainSets = state.DomainSets.Where(set => !set.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            .Append(new(name.Trim(), domains.Where(d => !string.IsNullOrWhiteSpace(d)).Select(RuleInput.NormalizeSetDomain).Distinct().ToArray())).ToArray()
    });
    public void DeleteSet(string name) => Update(state =>
    {
        if (state.Rules.Any(rule => rule.Kind == RouteKind.CustomSet && rule.Value.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Набор используется правилами. Сначала измените или удалите эти правила.");
        return state with { DomainSets = state.DomainSets.Where(set => !set.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray() };
    });
    private void Update(Func<RoutingState, RoutingState> change) { lock (_gate) Commit(change(State)); }
    private void Commit(RoutingState value)
    {
        value.Validate();
        if (value.Rules.Any(rule => rule.Kind == RouteKind.CustomSet && !value.DomainSets.Any(set => set.Name.Equals(rule.Value, StringComparison.OrdinalIgnoreCase))))
            throw new InvalidOperationException("Не найден пользовательский набор доменов.");
        _snapshot = _store.Save(value, _snapshot.Revision);
        Changed?.Invoke();
    }
}
