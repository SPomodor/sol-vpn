using Sol.Core.Routing;
using Sol.Infrastructure.Profiles;

namespace Sol.Foundation.Tests;

public sealed class RuleBookTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "SOL.Routing.Tests", Guid.NewGuid().ToString("N"));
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
