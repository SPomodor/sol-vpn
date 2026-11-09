using System.Text.Json;
using Sol.Core.Profiles;
using Sol.Core.Routing;
using Sol.Infrastructure.Profiles;

namespace Sol.Foundation.Tests;

public sealed class RuleTargetNamesTests
{
    [Fact]
    public void YamlUsesPlainRulesAndQuotesOnlyAmbiguousScalars()
    {
        var codec = new RuleDocumentCodec();
        RouteRule[] rules = [new("one", RouteKind.Domain, "example.org", RouteAction.Proxy, UseZapret: true),
            new("two", RouteKind.Process, @"C:/Apps/Telegram.exe", RouteAction.Direct, false),
            new("three", RouteKind.Process, "App: Special.exe", RouteAction.Direct),
            new("four", RouteKind.Process, "App #1.exe", RouteAction.Direct),
            new("five", RouteKind.Ip, "2001:db8::/32", RouteAction.Direct)];
        var yaml = codec.Export(rules);
        Assert.Contains("  - DOMAIN-SUFFIX,example.org,PROXY+ZAPRET\n", yaml);
        Assert.Contains("  # - PROCESS-PATH,C:/Apps/Telegram.exe,DIRECT\n", yaml);
        Assert.Contains("  - IP-CIDR6,2001:db8::/32,DIRECT\n", yaml);
        Assert.Contains("\"PROCESS-NAME,App: Special.exe,DIRECT\"", yaml);
        Assert.Contains("\"PROCESS-NAME,App #1.exe,DIRECT\"", yaml);
        Assert.Equal(rules.Select(r => r with { Id = "" }), codec.Parse(yaml).Select(r => r with { Id = "" }));
    }

    private static readonly JsonElement Parameters = JsonSerializer.SerializeToElement(new { type = "socks5", server = "127.0.0.1", port = 9 });

    [Fact]
    public void ProxyGroupAndServersUseReadableNamesAndLegacyProxyRemainsDistinct()
    {
        ProxyProfile[] profiles = [new("server-id", "source", "RU FAST", Parameters)];
        ProxyGroup[] groups = [new("primary-id", "PROXY", ProxyGroupKind.Select, ["server-id"], "source"), new("sub-id", "SUB", ProxyGroupKind.Select, ["server-id"], "source")];
        var codec = new RuleDocumentCodec(() => groups, () => profiles);
        RouteRule[] rules = [new("primary", RouteKind.Domain, "one.example", RouteAction.Group, TargetId: "primary-id"),
            new("sub", RouteKind.Domain, "two.example", RouteAction.Group, TargetId: "sub-id", UseZapret: true),
            new("server", RouteKind.Domain, "three.example", RouteAction.Group, false, TargetId: "server-id", UseZapret: true),
            new("legacy", RouteKind.Domain, "four.example", RouteAction.Proxy)];
        var text = codec.Export(rules);Assert.DoesNotContain("GROUP:", text);Assert.DoesNotContain("primary-id", text);Assert.Contains("RU FAST+ZAPRET", text);Assert.Contains("SUB+ZAPRET", text);
        var parsed = codec.Parse(text);
        for (var i = 0; i < rules.Length; i++) Assert.Equal(rules[i] with { Id = "" }, parsed[i] with { Id = "" });
        Assert.Equal("primary-id", codec.Parse("rules:\n- DOMAIN-SUFFIX,one.example,PROXY").Single().TargetId);
        Assert.Equal("server-id", codec.Parse("rules:\n- DOMAIN-SUFFIX,one.example,GROUP:server-id").Single().TargetId);
    }

    [Fact]
    public void DuplicateAndReservedNamesAreQualifiedBySourceWithoutLeakingIds()
    {
        ProxyProfile[] profiles = [new("server-one", "one", "Повтор", Parameters), new("server-two", "two", "Повтор", Parameters), new("reserved", "one", "DIRECT", Parameters)];
        ProxyGroup[] groups = [new("group-one", "PROXY", ProxyGroupKind.Select, ["server-one"], "one"), new("group-two", "PROXY", ProxyGroupKind.Select, ["server-two"], "two")];
        Subscription[] sources = [new("one", "Основная", "", DateTimeOffset.UtcNow, null), new("two", "Резерв", "", DateTimeOffset.UtcNow, null)];
        var codec = new RuleDocumentCodec(() => groups, () => profiles, () => sources);
        var ids = groups.Select(g => g.Id).Concat(profiles.Select(p => p.Id)).ToArray();
        var rules = ids.Select((id, index) => new RouteRule(index.ToString(), RouteKind.Domain, $"site{index}.example", RouteAction.Group, TargetId: id)).ToArray();
        var text = codec.Export(rules);Assert.DoesNotContain("GROUP:", text);Assert.Contains("PROXY [Основная", text);Assert.Contains("PROXY [Резерв", text);Assert.Contains("Повтор [Основная", text);
        Assert.Equal(ids, codec.Parse(text).Select(r => r.TargetId));
        Assert.Equal(RouteAction.Direct, codec.Parse("rules:\n- DOMAIN-SUFFIX,one.example,DIRECT").Single().Action);
    }

    [Fact]
    public void NamesWithCommasReservedSuffixesAndAliasCollisionsStillRoundTrip()
    {
        ProxyProfile[] profiles = [new("one", "source", "A,B", Parameters), new("two", "source", "A，B", Parameters), new("three", "source", "Server+ZAPRET", Parameters), new("four", "source", "  Spaced  ", Parameters)];
        var codec = new RuleDocumentCodec(profiles: () => profiles);
        var rules = profiles.Select((p, i) => new RouteRule(i.ToString(), RouteKind.Domain, $"site{i}.example", RouteAction.Group, TargetId: p.Id, UseZapret: true)).ToArray();
        Assert.Equal(profiles.Select(p => p.Id), codec.Parse(codec.Export(rules)).Select(r => r.TargetId));
        Assert.All(codec.Parse(codec.Export(rules)), rule => Assert.True(rule.UseZapret));
    }
}
