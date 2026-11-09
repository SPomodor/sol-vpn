using Sol.Core.Profiles;
using Sol.Core.Routing;
using Sol.Infrastructure.Profiles;
using Sol.Presentation;

namespace Sol.Foundation.Tests;

public sealed partial class PresentationTests
{
    [Fact]
    public async Task SourceOwnedRulesAndYamlStayIndependentAcrossRefreshAndDeletion()
    {
        var catalog = new ProfileCatalog(new ProtectedProfileCatalogStore(_directory), new ProxyImporter(), new Source());
        var codec = new RuleDocumentCodec(() => catalog.State.Groups, () => catalog.State.Profiles, () => catalog.State.Subscriptions);
        var book = new RuleBook(new ProtectedRoutingStore(_directory), codec);
        var connection = new Connection();using var model = new ShellViewModel(false);
        model.AttachLive(catalog, book, connection, new Probe(), a => a(), (_, _) => { });
        const string config = "proxies:\n- {name: Server, type: socks5, server: 127.0.0.1, port: 10001}\nproxy-groups:\n- {name: PROXY, type: select, proxies: [Server]}\nrules:\n- MATCH,PROXY";
        await model.ImportAsync(config, "Alpha");var alpha = model.SelectedSubscriptionId!;
        var groupA = catalog.State.Groups.Single();
        model.SaveSingleConditionRule(null, RuleValueKind.Domain, "alpha.example", "group:" + groupA.Id, useZapret: true);
        var custom = book.State.Rules.Single(r => r.Value == "alpha.example");
        Assert.Equal(alpha, custom.SubscriptionId);Assert.Equal(custom.Id, model.Rules[0].Id);
        await model.ImportAsync(config.Replace("10001", "10002"), "Beta");var beta = model.SelectedSubscriptionId!;
        Assert.Single(model.Rules);Assert.DoesNotContain("alpha.example", model.ExportRulesYaml());
        model.SaveSingleConditionRule(null, RuleValueKind.Domain, "beta.example", "direct");
        var betaRules = book.State.Rules.Where(r => r.SubscriptionId == beta).ToArray();
        model.SelectedSubscriptionId = alpha;
        var yaml = model.ExportRulesYaml();
        Assert.Contains("PROXY+ZAPRET", yaml);Assert.DoesNotContain("[", yaml);Assert.DoesNotContain("Alpha", yaml);Assert.DoesNotContain("GROUP:", yaml);
        var count = model.SaveRulesYaml(yaml.Replace("alpha.example", "edited.example") + "  - DOMAIN-SUFFIX,yaml.example,DIRECT\n", yaml, model.RulesRevision, alpha);
        Assert.Equal(3, count);Assert.Equal(betaRules, book.State.Rules.Where(r => r.SubscriptionId == beta));
        await catalog.ImportAsync(config, "Alpha", alpha, default);
        Assert.Contains(book.State.Rules, r => r.Value == "edited.example" && r.SubscriptionId == alpha);
        Assert.Contains(book.State.Rules, r => r.Value == "yaml.example" && r.SubscriptionId == alpha);
        Assert.Equal(betaRules, book.State.Rules.Where(r => r.SubscriptionId == beta));
        model.SelectedSubscriptionId = alpha;model.ConnectCommand.Execute(null);await model.ConnectCommand.Execution;
        Assert.All(connection.LastRequest!.Rules, r => Assert.Equal(alpha, r.SubscriptionId));
        var baseline = model.ExportRulesYaml();var revision = model.RulesRevision;
        model.SelectedSubscriptionId = beta;
        Assert.Throws<InvalidOperationException>(() => model.SaveRulesYaml(baseline, baseline, revision, alpha));
        Assert.Throws<InvalidOperationException>(() => model.SaveSingleConditionRule(null, RuleValueKind.Domain, "cross.example", "group:" + groupA.Id));
        Assert.Throws<InvalidOperationException>(() => book.ValidateDocument("rules:\n- DOMAIN-SUFFIX,cross.example,GROUP:" + groupA.Id, beta));
        model.DeleteSubscriptionCommand.Execute(model.Subscriptions.Single(s => s.Id == alpha));await model.DeleteSubscriptionCommand.Execution;
        Assert.All(book.State.Rules, r => Assert.Equal(beta, r.SubscriptionId));
        Assert.Equal(betaRules, book.State.Rules);
    }

    [Fact]
    public async Task LegacySharedRulesBecomeIndependentCopiesOnlyOnce()
    {
        var catalog = new ProfileCatalog(new ProtectedProfileCatalogStore(_directory), new ProxyImporter(), new Source());
        await catalog.ImportAsync("socks5://127.0.0.1:10001#Alpha", "Alpha", null, default);
        await catalog.ImportAsync("socks5://127.0.0.1:10002#Beta", "Beta", null, default);
        var book = new RuleBook(new ProtectedRoutingStore(_directory), new RuleDocumentCodec());
        book.SaveRule(new("shared", RouteKind.Domain, "shared.example", RouteAction.Direct));
        book.SaveRule(new("target", RouteKind.Domain, "target.example", RouteAction.Group, TargetId: catalog.State.Profiles[0].Id));
        book.AssignUnscopedRules(catalog.State);var rules = book.State.Rules.ToArray();
        Assert.Equal(3, rules.Length);Assert.All(rules, r => Assert.NotNull(r.SubscriptionId));
        Assert.Equal(catalog.State.Profiles[0].SubscriptionId, rules.Single(r => r.Id == "target").SubscriptionId);
        book.AssignUnscopedRules(catalog.State);Assert.Equal(rules, book.State.Rules);
        var copy = rules.First(r => r.Value == "shared.example");book.Toggle(copy.Id);
        Assert.True(book.State.Rules.Single(r => r.Value == "shared.example" && r.Id != copy.Id).Enabled);
        book.ReconcileImportedRules([], catalog.State.Subscriptions.Select(s => s.Id).ToHashSet());
        Assert.Equal(3, book.State.Rules.Length);Assert.All(book.State.Rules, r => Assert.NotNull(r.SubscriptionId));
    }
}
