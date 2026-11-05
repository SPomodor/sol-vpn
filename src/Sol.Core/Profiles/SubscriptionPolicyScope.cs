using Sol.Core.Routing;
using System.Text.RegularExpressions;

namespace Sol.Core.Profiles;

public sealed record ScopedSubscriptionPolicy(ProxyProfile[] Profiles, ProxyGroup[] Groups, RuleProvider[] Providers, RouteRule[] Rules);

public static class SubscriptionPolicyScope
{
    public static ScopedSubscriptionPolicy Create(ProfileCatalogState state, RouteRule[] rules, bool merge, string subscriptionId)
    {
        if (merge) return new(state.Profiles, state.Groups, state.RuleProviders, rules);
        var profiles = state.Profiles.Where(p => p.SubscriptionId == subscriptionId).ToArray();
        var groups = state.Groups.Where(g => g.SubscriptionId is null || g.SubscriptionId == subscriptionId).ToArray();
        var targets = profiles.Select(p => p.Id).Concat(groups.Select(g => g.Id)).Concat(["DIRECT", "REJECT", "REJECT-DROP", "PASS", "COMPATIBLE"]).ToHashSet();
        groups = groups.Select(group =>
        {
            var members = group.Members.Where(targets.Contains).ToArray();
            if (members.Length == 0) members = ["REJECT"];
            return group with { Members = members, SelectedMemberId = members.Contains(group.SelectedMemberId ?? "") ? group.SelectedMemberId : members[0] };
        }).ToArray();
        var providers = state.RuleProviders.Where(p => p.SubscriptionId == subscriptionId).ToArray();
        var providerNames = providers.Select(p => p.EngineName).ToHashSet();
        var scopedRules = rules.Where(rule => (rule.SubscriptionId is null || rule.SubscriptionId == subscriptionId) &&
            (rule.Action != RouteAction.Group || targets.Contains(rule.TargetId ?? "")) &&
            (rule.Kind != RouteKind.Native || Regex.Matches(rule.Value, @"(?:^|[,(])RULE-SET,([^,)]+)").All(match => providerNames.Contains(match.Groups[1].Value)))).ToArray();
        return new(profiles, groups, providers, scopedRules);
    }
}
