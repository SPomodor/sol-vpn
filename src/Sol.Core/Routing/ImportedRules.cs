namespace Sol.Core.Routing;

public sealed partial class RuleBook
{
    public void ReconcileImportedRules(IReadOnlyList<RouteRule> incoming, IReadOnlySet<string> subscriptions,
        IReadOnlySet<string>? targets = null, IReadOnlySet<string>? providers = null)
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
            for (var i = 0; i < result.Count; i++)
            {
                var rule = result[i];
                if (targets is not null && rule.Action == RouteAction.Group && rule.TargetId is { } target && !targets.Contains(target))
                    rule = rule with { Action = RouteAction.Reject, TargetId = null, Modified = true, UseZapret = false };
                if (providers is not null && rule.Kind == RouteKind.Native &&
                    System.Text.RegularExpressions.Regex.Matches(rule.Value, @"(?:^|[,(])RULE-SET,([^,)]+)").Any(m => !providers.Contains(m.Groups[1].Value)))
                    rule = rule with { Enabled = false, Modified = true };
                result[i] = rule;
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
