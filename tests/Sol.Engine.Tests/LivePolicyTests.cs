using System.Net.Http.Headers;
using System.Text.Json;
using Sol.Core.Connections;
using Sol.Core.Engines;
using Sol.Core.Profiles;
using Sol.Core.Routing;
using Sol.Core.Settings;
using Sol.Infrastructure.Mihomo;
using Sol.Infrastructure.Profiles;

namespace Sol.Engine.Tests;

public sealed partial class EngineLifecycleTests
{
    [Fact]
    public async Task RealCoreAppliesCombinedGroupAndServerRulesWithoutRestartOrSystemAccess()
    {
        var settings = new UserPreferences { ControllerPort = FreePort(), MixedPort = FreePort() };
        while (settings.ControllerPort == settings.MixedPort) settings = settings with { MixedPort = FreePort() };
        var data = JsonSerializer.SerializeToElement(new { type = "socks5", server = "127.0.0.1", port = 9 });
        ProxyProfile[] profiles = [new("one", "source", "One", data), new("two", "source", "Two", data)];
        ProxyGroup[] groups = [new("sub", "SUB", ProxyGroupKind.Select, ["one", "two"], "source"),
            new("main", "PROXY", ProxyGroupKind.Select, ["sub", "one"], "source")];
        var state = new ProfileCatalogState { Profiles = profiles, Groups = groups, SelectedId = "one" };
        var rule = new RouteRule("site", RouteKind.Domain, "combined.example", RouteAction.Group, TargetId: "sub", UseZapret: true);
        var request = new ConnectionRequest(profiles, "one", CaptureMode.LocalOnly, false, true, true, [rule], [], groups, state.PrimaryGroupId());
        using var diagnostics = new MihomoDiagnostics();using var control = new MihomoControl();
        await using var engine = new MihomoEngine(Binary, _directory, diagnostics);
        var proxy = new SystemProxyCoordinator(new NoSystemAccess(), new EmptyJournal(), new(Guid.NewGuid(), 0, DateTimeOffset.UtcNow), _ => false);
        await using var connection = new MihomoConnectionService(engine, control, proxy, () => settings, () => false);
        await connection.ConnectAsync(request, false, default);var pid = engine.Snapshot.ProcessId;
        var access = connection.Controller!;
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", access.Secret);
        using (var primary = JsonDocument.Parse(await http.GetStringAsync($"http://127.0.0.1:{access.Port}/proxies/PROXY")))
            Assert.Equal("SOL-G-main", primary.RootElement.GetProperty("now").GetString());
        foreach (var target in new[] { "sub", "two" })
        foreach (var preferVpn in new[] { false, true })
        {
            request = request with { PreferVpn = preferVpn, Rules = [rule with { TargetId = target }] };
            await connection.SwitchAsync(request, default);
            var expected = !preferVpn ? "DIRECT" : target == "sub" ? "SOL-G-sub" : "SOL-two";
            using var table = JsonDocument.Parse(await http.GetStringAsync($"http://127.0.0.1:{access.Port}/rules"));
            var applied = table.RootElement.GetProperty("rules").EnumerateArray().Single(r => r.GetProperty("payload").GetString() == "combined.example");
            Assert.Equal(expected, applied.GetProperty("proxy").GetString());Assert.Equal(pid, engine.Snapshot.ProcessId);
        }
        await connection.DisconnectAsync();
    }

    [Fact]
    public async Task RealCoreReloadsRulesAndGroupSelectionsWithoutChangingPidAndKeepsOldConfigOnFailure()
    {
        var settings = new UserPreferences { ControllerPort = FreePort(), MixedPort = FreePort() };
        while (settings.ControllerPort == settings.MixedPort) settings = settings with { MixedPort = FreePort() };
        var data = JsonSerializer.SerializeToElement(new { type = "socks5", server = "127.0.0.1", port = 9 });
        ProxyProfile[] profiles = [new("one", "sub", "First", data), new("two", "sub", "Second", data)];
        var group = new ProxyGroup("manual", "Manual", ProxyGroupKind.Select, ["one", "two"], SelectedMemberId: "one");
        var request = new ConnectionRequest(profiles, "one", CaptureMode.LocalOnly, false, true, false, [], [], [group], group.Id);
        using var diagnostics = new MihomoDiagnostics();using var control = new MihomoControl();
        await using var engine = new MihomoEngine(Binary, _directory, diagnostics);
        var proxy = new SystemProxyCoordinator(new NoSystemAccess(), new EmptyJournal(), new(Guid.NewGuid(), 0, DateTimeOffset.UtcNow), _ => false);
        await using var connection = new MihomoConnectionService(engine, control, proxy, () => settings, () => false);
        await connection.ConnectAsync(request, false, default);
        var pid = engine.Snapshot.ProcessId;var controller = connection.Controller!;
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", controller.Secret);
        async Task<string?> Selected()
        {
            using var json = JsonDocument.Parse(await http.GetStringAsync($"http://127.0.0.1:{controller.Port}/proxies/{group.EngineName}"));
            return json.RootElement.GetProperty("now").GetString();
        }
        Assert.Equal("SOL-one", await Selected());
        request = request with { Groups = [group with { SelectedMemberId = "two" }] };
        await connection.SwitchAsync(request, default);
        Assert.Equal("SOL-two", await Selected());Assert.Equal(pid, engine.Snapshot.ProcessId);
        var runtime = await connection.ReadProxyRuntimeAsync(default);
        Assert.Equal("two", Assert.Single(runtime, p => p.Id == group.Id).SelectedId);
        Assert.Equal(group.Id, Assert.Single(runtime, p => p.Id == "PROXY").SelectedId);
        Assert.DoesNotContain(runtime, p => p.Id.StartsWith("SOL-", StringComparison.Ordinal));
        request = request with { Rules = [new("policy", RouteKind.FullDomain, "policy.example", RouteAction.Group, TargetId: group.Id)] };
        await connection.SwitchAsync(request, default);
        Assert.Equal(pid, engine.Snapshot.ProcessId);Assert.Equal(controller, connection.Controller);Assert.Equal("SOL-two", await Selected());
        var rules = await http.GetStringAsync($"http://127.0.0.1:{controller.Port}/rules");
        Assert.Contains("policy.example", rules);Assert.Contains(group.EngineName, rules);
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.SwitchAsync(request with { Rules = [new("bad", RouteKind.Domain, "bad.example", RouteAction.Group, TargetId: "missing")] }, default));
        Assert.Equal(ConnectionPhase.Connected, connection.Snapshot.Phase);Assert.Equal(pid, engine.Snapshot.ProcessId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => control.ReloadAsync(controller.Port, controller.Secret, "{broken", default));
        Assert.Equal(rules, await http.GetStringAsync($"http://127.0.0.1:{controller.Port}/rules"));
        using var saved = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(_directory, "config.json")));
        Assert.Contains("policy.example", saved.RootElement.GetProperty("rules")[0].GetString());
    }

    [Fact]
    public async Task RealCoreAcceptsImportedGroupKindsAndInlineRuleProvider()
    {
        const string yaml = """
            proxies:
              - {name: First, type: socks5, server: 127.0.0.1, port: 9}
              - {name: Second, type: socks5, server: 127.0.0.1, port: 10}
            proxy-groups:
              - {name: Auto, type: url-test, proxies: [First, Second]}
              - {name: Reserve, type: fallback, proxies: [First, Second]}
              - {name: Balance, type: load-balance, proxies: [First, Second]}
              - {name: Main, type: select, proxies: [Auto, Reserve, Balance, First]}
            rule-providers:
              ads: {type: inline, behavior: domain, payload: ['+.ads.example']}
            rules:
              - RULE-SET,ads,REJECT
              - MATCH,Main
            """;
        var catalog = new ProfileCatalog(new ProtectedProfileCatalogStore(Path.Combine(_directory, "state")), new ProxyImporter(), new OfflineSource());
        await catalog.ImportAsync(yaml, "Test", null, default);var state = catalog.State;
        var port = FreePort();var mixed = FreePort();while (port == mixed) mixed = FreePort();var secret = new string('s', 64);
        var config = MihomoConfiguration.Compose(state.Profiles, state.SelectedId!, new(port, mixed, secret), state.ImportedRules, [], state.Groups, null, state.RuleProviders);
        using var diagnostics = new MihomoDiagnostics();await using var engine = new MihomoEngine(Binary, Path.Combine(_directory, "runtime"), diagnostics);
        await engine.StartAsync(config, port, secret, default);
        using var control = new MihomoControl();
        await control.VerifyRuleProvidersAsync(port, secret, state.RuleProviders.Select(p => p.EngineName).ToArray(), default);
        Assert.Equal(EnginePhase.Running, engine.Snapshot.Phase);
    }
    [Fact]
    public async Task RealCoreValidatesWireGuardPeersAndYamlMergeWithoutStartingCapture()
    {
        const string yaml = """
            warp-common: &warp-common
              type: wireguard
              ip: 172.16.0.2
              private-key: eCtXsJZ27+4PbhDkHnB923tkUn2Gj59wZw5wFA75MnU=
              peers:
                - {server: 127.0.0.1, port: 51820, public-key: 'Cr8hWlKvtDt7nrvf+f0brNQQzabAqrjfBvas9pmowjo=', allowed-ips: ['0.0.0.0/0']}
            proxies:
              - <<: *warp-common
                name: RU FAST
            proxy-groups:
              - {name: PROXY, type: select, proxies: [RU FAST]}
            rules: ['MATCH,PROXY']
            """;
        var catalog = new ProfileCatalog(new ProtectedProfileCatalogStore(Path.Combine(_directory, "wg-state")), new ProxyImporter(), new OfflineSource());
        await catalog.ImportAsync(yaml, "WG", null, default);
        var state = catalog.State;var secret = new string('s', 64);
        var config = MihomoConfiguration.Compose(state.Profiles, state.SelectedId!, new(19091, 19092, secret), state.ImportedRules, [], state.Groups);
        using var diagnostics = new MihomoDiagnostics();await using var engine = new MihomoEngine(Binary, Path.Combine(_directory, "wg-runtime"), diagnostics);
        await engine.ValidateAsync(config, secret, default);
        Assert.Equal(EnginePhase.Stopped, engine.Snapshot.Phase);
    }
    private sealed class OfflineSource : ISubscriptionSource
    { public Task<SubscriptionContent> FetchAsync(Uri uri, CancellationToken token) => throw new InvalidOperationException("Offline test."); }
}
