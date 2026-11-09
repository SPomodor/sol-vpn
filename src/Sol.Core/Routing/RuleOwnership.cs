using Sol.Core.Profiles;

namespace Sol.Core.Routing;

public sealed partial class RuleBook
{
    // One-time conversion of old shared rules into independent source-owned copies.
    public void AssignUnscopedRules(ProfileCatalogState catalog)
    {
        lock (_gate)
        {
            if (catalog.Subscriptions.Length == 0 || !State.Rules.Any(r => r.SubscriptionId is null)) return;
            var result = new List<RouteRule>();
            foreach (var rule in State.Rules)
            {
                if (rule.SubscriptionId is not null) { result.Add(rule);continue; }
                var targetSource = catalog.Groups.FirstOrDefault(g => g.Id == rule.TargetId)?.SubscriptionId
                    ?? catalog.Profiles.FirstOrDefault(p => p.Id == rule.TargetId)?.SubscriptionId;
                var sources = catalog.Subscriptions.Where(s => targetSource is null || s.Id == targetSource).ToArray();
                for (var i = 0; i < sources.Length; i++)
                    result.Add(rule with { Id = i == 0 ? rule.Id : Guid.NewGuid().ToString("N"), SubscriptionId = sources[i].Id, Modified = true });
            }
            Commit(State with { Rules = result.ToArray() });
        }
    }
}
