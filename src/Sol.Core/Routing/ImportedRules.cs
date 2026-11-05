namespace Sol.Core.Routing;

public sealed partial class RuleBook
{
    public void ReconcileImportedRules(IReadOnlyList<RouteRule> incoming, IReadOnlySet<string> subscriptions)
    {
        lock (_gate)
        {
            var pending = incoming.Where(r => !State.IgnoredImportedRuleIds.Contains(r.Id)).ToDictionary(r => r.Id);
            var result = new List<RouteRule>();
            foreach (var old in State.Rules)
            {
                if (old.SubscriptionId is null) { result.Add(old);continue; }
                if (!subscriptions.Contains(old.SubscriptionId)) continue;
                if (pending.Remove(old.Id, out var current)) result.Add(old.Modified ? old : current);
                else if (old.Modified && !State.IgnoredImportedRuleIds.Contains(old.Id)) result.Add(old with { SubscriptionId = null });
            }
            foreach (var rule in incoming.Where(r => pending.ContainsKey(r.Id)))
            {
                var terminal = result.FindIndex(r => r.SubscriptionId == rule.SubscriptionId && r.Kind == RouteKind.Native && r.Value == "MATCH");
                if (terminal >= 0) result.Insert(terminal, rule); else result.Add(rule);
            }
            if (!State.Rules.SequenceEqual(result)) Commit(State with { Rules = result.ToArray() });
        }
    }
    public void ResetImportedRule(RouteRule source) => Update(state => state with
    {
        Rules = state.Rules.Any(r => r.Id == source.Id) ? state.Rules.Select(r => r.Id == source.Id ? source : r).ToArray() : state.Rules.Append(source).ToArray(),
        IgnoredImportedRuleIds = state.IgnoredImportedRuleIds.Where(id => id != source.Id).ToArray()
    });
}
