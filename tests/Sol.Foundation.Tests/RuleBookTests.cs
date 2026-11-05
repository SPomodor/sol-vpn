using Sol.Core.Routing;
using Sol.Infrastructure.Profiles;

namespace Sol.Foundation.Tests;

public sealed class RuleBookTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "SOL.Routing.Tests", Guid.NewGuid().ToString("N"));
    [Fact]
    public void CombinedProxyGroupAndServerRulesSurviveYamlStorageAndSubscriptionRefresh()
    {
        var codec = new RuleDocumentCodec();var store = new ProtectedRoutingStore(_directory);var book = new RuleBook(store, codec);
        var namedProxy = new RuleDocumentCodec(() => [new("main", "PROXY", Sol.Core.Profiles.ProxyGroupKind.Select, ["DIRECT"])]);
        Assert.Equal(RouteAction.Group, namedProxy.Parse("rules:\n- DOMAIN-SUFFIX,proxy.example,PROXY+ZAPRET").Single().Action);
        RouteRule imported = new("source-rule", RouteKind.Domain, "source.example", RouteAction.Group, TargetId: "sub", SubscriptionId: "source");
        book.ReconcileImportedRules([imported], new HashSet<string> { "source" });
        book.SaveRule(imported with { UseZapret = true });
        book.SaveRule(new("server", RouteKind.FullDomain, "server.example", RouteAction.Group, false, TargetId: "server-id", UseZapret: true));
        book.SaveRule(new("proxy", RouteKind.Domain, "proxy.example", RouteAction.Proxy, UseZapret: true));
        book.SaveRule(new("legacy", RouteKind.Domain, "legacy.example", RouteAction.Auto));
        var original = book.State.Rules;var text = book.Export();
        Assert.Equal(4, codec.Parse(text).Count(r => r.CombinesZapret));
        book.SaveDocument(text, book.Revision);Assert.Equal(original, book.State.Rules);
        book.ReconcileImportedRules([imported], new HashSet<string> { "source" }, new HashSet<string> { "sub", "server-id" });
        Assert.True(book.State.Rules.Single(r => r.Id == imported.Id).UseZapret);
        Assert.Equal(book.State.Rules, new RuleBook(store, codec).State.Rules);
        Assert.Throws<InvalidDataException>(() => codec.Parse("rules:\n- DOMAIN-SUFFIX,invalid.example,REJECT+ZAPRET"));
        book.ReconcileImportedRules([], new HashSet<string>(), new HashSet<string>());
        Assert.All(book.State.Rules.Where(r => r.Id is "source-rule" or "server"), rule => { Assert.Equal(RouteAction.Reject, rule.Action);Assert.False(rule.UseZapret); });
    }

    [Fact]
    public void DisabledRulesAndQuotedProcessesRoundTripWithoutLosingIdentity()
    {
        var codec = new RuleDocumentCodec();
        var store = new ProtectedRoutingStore(_directory);
        var book = new RuleBook(store, codec);
        book.SaveRule(new("a", RouteKind.Domain, "example.org", RouteAction.Proxy));
        book.SaveRule(new("b", RouteKind.Process, "C:\\Apps\\some # tool.exe", RouteAction.Reject, false));
        var original = book.State.Rules;
        var text = book.Export();
        Assert.Equal(2, book.SaveDocument(text, book.Revision));
        Assert.Equal(original, book.State.Rules);
        Assert.Equal(original, new RuleBook(store, codec).State.Rules);
    }
    [Fact]
    public void StaleEditorCannotOverwriteToggleOrPriorityChanges()
    {
        var book = new RuleBook(new ProtectedRoutingStore(_directory), new RuleDocumentCodec());
        book.SaveRule(new("a", RouteKind.Domain, "example.org", RouteAction.Proxy));
        var baseline = book.Revision;
        var text = book.Export();
        book.Toggle("a");
        Assert.Throws<InvalidOperationException>(() => book.SaveDocument(text, baseline));
        Assert.False(book.State.Rules[0].Enabled);
    }
    [Fact]
    public void InvalidYamlCannotReplaceWorkingRules()
    {
        var book = new RuleBook(new ProtectedRoutingStore(_directory), new RuleDocumentCodec());
        book.SaveRule(new("a", RouteKind.Domain, "example.org", RouteAction.Proxy));
        Assert.Throws<InvalidOperationException>(() => book.SaveDocument("rules:\n - BAD,example.org,DIRECT", book.Revision));
        Assert.Equal("a", Assert.Single(book.State.Rules).Id);
    }
    [Fact]
    public void UsedDomainSetCannotBeDeleted()
    {
        var book = new RuleBook(new ProtectedRoutingStore(_directory), new RuleDocumentCodec());
        book.SaveSet("Work", ["example.org"]);
        book.SaveRule(new("a", RouteKind.CustomSet, "Work", RouteAction.Auto));
        Assert.Throws<InvalidOperationException>(() => book.DeleteSet("Work"));
    }
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true); }
}
