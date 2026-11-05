using System.Text.Json;
using Sol.Core.Profiles;
using Sol.Core.Routing;
using Sol.Infrastructure.Profiles;
using Sol.Infrastructure.Mihomo;

namespace Sol.Foundation.Tests;

public sealed class PolicyImportTests : IDisposable
{
    public const string Configuration = """
        proxies:
          - {name: First, type: socks5, server: 127.0.0.1, port: 10001}
          - {name: Second, type: socks5, server: 127.0.0.1, port: 10002}
        proxy-groups:
          - {name: Auto, type: url-test, proxies: [First, Second], interval: 300, tolerance: 50}
          - {name: Reserve, type: fallback, proxies: [First, Second]}
          - {name: Balance, type: load-balance, proxies: [First, Second], strategy: round-robin}
          - {name: Main, type: select, proxies: [Auto, Reserve, Balance, First, DIRECT]}
        rule-providers:
          ads:
            type: inline
            behavior: domain
            payload: ['+.ads.example']
        rules:
          - DOMAIN-SUFFIX,video.example,Auto
          - IP-CIDR,10.0.0.0/8,DIRECT,no-resolve
          - RULE-SET,ads,REJECT
          - MATCH,Main
        """;
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "SOL.Policy.Tests", Guid.NewGuid().ToString("N"));
    private sealed class Source : ISubscriptionSource
    {
        public Dictionary<string, string> Values = [];
        public Task<SubscriptionContent> FetchAsync(Uri uri, CancellationToken token) => Task.FromResult(new SubscriptionContent(Values[uri.AbsoluteUri], null));
    }
    private ProfileCatalog Catalog(Source? source = null) => new(new ProtectedProfileCatalogStore(_directory), new ProxyImporter(), source ?? new());

    [Fact]
    public async Task SourceScopeKeepsOnlyItsPoliciesWithoutChangingStoredRulesOrLegacyGroups()
    {
        var catalog = Catalog();await catalog.ImportAsync(Configuration, "One", null, default);
        var first = catalog.State.Subscriptions.Single().Id;
        await catalog.ImportAsync(Configuration.Replace("10001", "10003"), "Two", null, default);
        var state = catalog.State;var second = state.Subscriptions.Single(s => s.Id != first).Id;
        var foreignGroup = state.Groups.First(g => g.SubscriptionId == second);
        var foreignProfile = state.Profiles.First(p => p.SubscriptionId == second);
        var foreignProvider = state.RuleProviders.Single(p => p.SubscriptionId == second);
        var legacy = new ProxyGroup("legacy", "Legacy", ProxyGroupKind.Select, [foreignProfile.Id], SelectedMemberId: foreignProfile.Id);
        state = state with { Groups = [..state.Groups, legacy] };
        RouteRule global = new("global", RouteKind.Domain, "local.example", RouteAction.Direct);
        RouteRule crossGroup = new("cross-group", RouteKind.Domain, "foreign.example", RouteAction.Group, TargetId: foreignGroup.Id);
        RouteRule crossProvider = new("cross-provider", RouteKind.Native, "RULE-SET," + foreignProvider.EngineName, RouteAction.Reject);
        var rules = state.ImportedRules.Concat([global, crossGroup, crossProvider]).ToArray();
        var scoped = SubscriptionPolicyScope.Create(state, rules, false, first);
        Assert.Equal(2, scoped.Profiles.Length);Assert.All(scoped.Profiles, p => Assert.Equal(first, p.SubscriptionId));
        Assert.Equal(5, scoped.Groups.Length);Assert.Single(scoped.Providers);
        Assert.Equal(5, scoped.Rules.Length);Assert.Contains(global, scoped.Rules);
        Assert.DoesNotContain(scoped.Rules, r => r.SubscriptionId == second || r.Id.StartsWith("cross-"));
        Assert.Equal(new[] { "REJECT" }, scoped.Groups.Single(g => g.Id == "legacy").Members);
        Assert.Equal(foreignProfile.Id, legacy.SelectedMemberId);Assert.Equal(new[] { foreignProfile.Id }, legacy.Members);
        using var config = JsonDocument.Parse(MihomoConfiguration.Compose(scoped.Profiles, scoped.Profiles[0].Id, new(17891, 17890, new string('s', 64)), scoped.Rules, [], scoped.Groups, null, scoped.Providers));
        Assert.Equal(2, config.RootElement.GetProperty("proxies").GetArrayLength());
        var merged = SubscriptionPolicyScope.Create(state, rules, true, first);
        Assert.Same(state.Profiles, merged.Profiles);Assert.Same(rules, merged.Rules);Assert.Same(state.Groups, merged.Groups);
    }

    [Fact]
    public async Task ImportsNamespacesGroupsRulesAndProvidersWithoutImportingSystemOptions()
    {
        var catalog = Catalog();await catalog.ImportAsync(Configuration, "Test", null, default);
        var state = catalog.State;
        Assert.Equal(4, state.Groups.Length);Assert.Equal(4, state.ImportedRules.Length);Assert.Single(state.RuleProviders);
        var auto = state.Groups.Single(g => g.Name == "Auto");Assert.Equal(auto.Id, state.ImportedRules[0].TargetId);
        Assert.True(state.ImportedRules[1].NoResolve);Assert.Equal("MATCH", state.ImportedRules[^1].Value);
        using var config = JsonDocument.Parse(MihomoConfiguration.Compose(state.Profiles, state.SelectedId!, new(17891, 17890, new string('s', 64)),
            state.ImportedRules, [], state.Groups, auto.Id, state.RuleProviders));
        var root = config.RootElement;
        Assert.Equal(5, root.GetProperty("proxy-groups").GetArrayLength());
        Assert.Equal(auto.EngineName, root.GetProperty("proxy-groups")[0].GetProperty("proxies")[0].GetString());
        Assert.Contains(state.RuleProviders[0].EngineName, root.GetProperty("rules")[2].GetString());
        Assert.False(root.GetProperty("tun").GetProperty("enable").GetBoolean());
        var id = state.Subscriptions[0].Id;await catalog.SelectGroupAsync(auto.Id);
        await catalog.ImportAsync(Configuration, "Test", id, default);
        Assert.Equal(4, catalog.State.Groups.Length);Assert.Equal(auto.Id, catalog.State.SelectedGroupId);
        Assert.Equal(state.ImportedRules.Select(r => r.Id), catalog.State.ImportedRules.Select(r => r.Id));
    }

    [Fact]
    public async Task FailedGroupReferencesAndCyclesPreserveProtectedSnapshot()
    {
        var catalog = Catalog();await catalog.ImportAsync(Configuration, "Test", null, default);var original = catalog.State;
        var source = original.Subscriptions[0].Id;
        await Assert.ThrowsAnyAsync<Exception>(() => catalog.ImportAsync(Configuration.Replace("[First, Second]", "[Missing]"), "Test", source, default));
        Assert.Same(original, catalog.State);
        await Assert.ThrowsAnyAsync<Exception>(() => catalog.ImportAsync(Configuration.Replace("[First, Second]", "[Main]"), "Test", source, default));
        Assert.Same(original, catalog.State);
    }

    [Fact]
    public async Task ProxyProvidersAreFetchedThroughBoundedHttpsSourceAndFlattened()
    {
        var source = new Source { Values = { ["https://example.org/nodes"] = "proxies:\n- {name: External, type: socks5, server: 127.0.0.1, port: 10003}" } };
        var catalog = Catalog(source);
        await catalog.ImportAsync("proxy-providers:\n  nodes: {type: http, url: https://example.org/nodes}\nproxy-groups:\n- {name: Imported, type: fallback, use: [nodes]}\nrules:\n- MATCH,Imported", "Test", null, default);
        Assert.Single(catalog.State.Profiles);Assert.Equal(catalog.State.Profiles[0].Id, Assert.Single(catalog.State.Groups).Members[0]);
    }

    [Fact]
    public async Task RuleReconciliationKeepsUserEditsTombstonesAndPriorityAcrossRefresh()
    {
        var catalog = Catalog();await catalog.ImportAsync(Configuration, "Test", null, default);
        var rules = new RuleBook(new ProtectedRoutingStore(_directory), new RuleDocumentCodec());
        rules.SaveRule(new("custom", RouteKind.Domain, "user.example", RouteAction.Direct));
        var subscriptions = catalog.State.Subscriptions.Select(s => s.Id).ToHashSet();
        rules.ReconcileImportedRules(catalog.State.ImportedRules, subscriptions);
        Assert.Equal("custom", rules.State.Rules[0].Id);
        rules.SaveRule(new("new-custom", RouteKind.Domain, "new-user.example", RouteAction.Reject));
        Assert.Equal("new-custom", rules.State.Rules[1].Id);
        var first = catalog.State.ImportedRules[0];rules.Toggle(first.Id);
        var removed = catalog.State.ImportedRules[1];rules.Delete(removed.Id);
        rules.ReconcileImportedRules(catalog.State.ImportedRules, subscriptions);
        Assert.False(rules.State.Rules.Single(r => r.Id == first.Id).Enabled);
        Assert.DoesNotContain(rules.State.Rules, r => r.Id == removed.Id);
        var yaml = rules.Export();var restored = new RuleDocumentCodec().Parse(yaml);
        Assert.Equal(rules.State.Rules.Select(r => (r.Kind, r.Value, r.Action, r.TargetId, r.NoResolve)), restored.Select(r => (r.Kind, r.Value, r.Action, r.TargetId, r.NoResolve)));
        rules.ReconcileImportedRules([], new HashSet<string>());Assert.Equal(2, rules.State.Rules.Length);Assert.Equal("custom", rules.State.Rules[0].Id);
    }

    [Fact]
    public async Task IdenticalNamesFromDifferentSubscriptionsRemainIndependent()
    {
        var catalog = Catalog();await catalog.ImportAsync(Configuration, "One", null, default);
        await catalog.ImportAsync(Configuration, "Two", null, default);
        Assert.Equal(8, catalog.State.Groups.Length);Assert.Equal(8, catalog.State.Groups.Select(g => g.EngineName).Distinct().Count());
    }

    [Fact]
    public async Task CustomGroupFollowsUpdatedNamedServerAndFailsClosedIfItDisappears()
    {
        var catalog = Catalog();await catalog.ImportAsync("socks5://127.0.0.1:10001#Stable", "Test", null, default);
        var source = catalog.State.Subscriptions[0].Id;var old = catalog.State.Profiles[0].Id;
        await catalog.SaveGroupAsync(new("custom", "Custom", ProxyGroupKind.Fallback, [old]));
        await catalog.ImportAsync("socks5://127.0.0.1:10002#Stable", "Test", source, default);
        Assert.NotEqual(old, catalog.State.Groups[0].Members[0]);Assert.Equal(catalog.State.Profiles[0].Id, catalog.State.Groups[0].Members[0]);
        await catalog.ImportAsync("socks5://127.0.0.1:10003#Different", "Test", source, default);
        Assert.Equal(new[] { "REJECT" }, catalog.State.Groups[0].Members);
    }

    [Fact]
    public async Task YamlDeletionOfImportedRuleSurvivesSourceRefresh()
    {
        var catalog = Catalog();await catalog.ImportAsync(Configuration, "Test", null, default);
        var rules = new RuleBook(new ProtectedRoutingStore(_directory), new RuleDocumentCodec());
        var subscriptions = catalog.State.Subscriptions.Select(s => s.Id).ToHashSet();
        rules.ReconcileImportedRules(catalog.State.ImportedRules, subscriptions);
        var keep = rules.State.Rules.Skip(1).ToArray();var codec = new RuleDocumentCodec();
        rules.SaveDocument(codec.Export(keep), rules.Revision);
        rules.ReconcileImportedRules(catalog.State.ImportedRules, subscriptions);
        Assert.Equal(3, rules.State.Rules.Length);Assert.Equal(keep.Select(r => r.Id), rules.State.Rules.Select(r => r.Id));
    }

    [Fact]
    public async Task UpdatingCredentialsPreservesNamedSelectionAndFavoriteIncludingImportedGroupMember()
    {
        var catalog = Catalog();var text = Configuration.Replace("[Auto, Reserve, Balance, First, DIRECT]", "[First, Second]");
        await catalog.ImportAsync(text, "Test", null, default);
        var second = catalog.State.Profiles.Single(p => p.Name == "Second");var group = catalog.State.Groups.Single(g => g.Name == "Main");
        await catalog.SelectAsync(second.Id);await catalog.ToggleFavoriteAsync(second.Id);await catalog.SelectGroupMemberAsync(group.Id, second.Id);
        await catalog.ImportAsync(text.Replace("port: 10002", "port: 10003"), "Test", catalog.State.Subscriptions[0].Id, default);
        var updated = catalog.State.Profiles.Single(p => p.Name == "Second");
        Assert.NotEqual(second.Id, updated.Id);Assert.Equal(updated.Id, catalog.State.SelectedId);Assert.Contains(updated.Id, catalog.State.Favorites);
        Assert.Equal(updated.Id, catalog.State.Groups.Single(g => g.Id == group.Id).SelectedMemberId);
    }
    [Fact]
    public async Task GroupKindCanBeOverriddenWithoutACopyAndRestoredAfterRefresh()
    {
        var catalog = Catalog();await catalog.ImportAsync(Configuration, "Policy", null, default);
        var source = catalog.State.Subscriptions.Single();var group = catalog.State.Groups.Single(g => g.Name == "Auto");
        await catalog.SetGroupKindAsync(group.Id, ProxyGroupKind.Select);
        Assert.Equal(ProxyGroupKind.UrlTest, catalog.State.Groups.Single(g => g.Id == group.Id).SourceKind);
        await catalog.ImportAsync(Configuration.Replace("name: Auto, type: url-test", "name: Auto, type: fallback"), "Policy", source.Id, default);
        Assert.Equal(4, catalog.State.Groups.Length);
        var updated = catalog.State.Groups.Single(g => g.Id == group.Id);
        Assert.Equal(ProxyGroupKind.Select, updated.Kind);Assert.Equal(ProxyGroupKind.Fallback, updated.SourceKind);
        await catalog.SetGroupKindAsync(group.Id, null);
        Assert.Equal(ProxyGroupKind.Fallback, catalog.State.Groups.Single(g => g.Id == group.Id).Kind);
        Assert.Null(catalog.State.Groups.Single(g => g.Id == group.Id).SourceKind);
    }
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
}
