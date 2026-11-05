using System.Text.Json;
using Sol.Core.Routing;
using Sol.Core.Zapret;
using Sol.Infrastructure.Mihomo;
using Sol.Infrastructure.Profiles;
using Sol.Infrastructure.Zapret;

namespace Sol.Foundation.Tests;

public sealed class ZapretFoundationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "SOL.Zapret.Tests", Guid.NewGuid().ToString("N"));
    private sealed class Geo : IGeoDataCatalog
    {
        public Task<IReadOnlyList<string>> GetTagsAsync(bool ip, bool update, CancellationToken token) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyList<GeoDomainEntry>> GetDomainsAsync(string tag, CancellationToken token) => Task.FromResult<IReadOnlyList<GeoDomainEntry>>([]);
    }

    [Fact]
    public void CombinedRulesKeepTheirIndividualGroupOrServerWhenVpnIsPreferredOrZapretIsOff()
    {
        var imported = new ProxyImporter().Parse("socks5://127.0.0.1:9#test")[0];
        Sol.Core.Profiles.ProxyProfile[] profiles = [new("one", "source", "One", imported.Parameters), new("two", "source", "Two", imported.Parameters)];
        Sol.Core.Profiles.ProxyGroup[] groups = [new("sub", "SUB", Sol.Core.Profiles.ProxyGroupKind.Select, ["one", "two"])];
        RouteRule[] rules = [new("proxy", RouteKind.Domain, "proxy.example", RouteAction.Proxy, UseZapret: true),
            new("group", RouteKind.Domain, "group.example", RouteAction.Group, TargetId: "sub", UseZapret: true),
            new("server", RouteKind.Domain, "server.example", RouteAction.Group, TargetId: "two", UseZapret: true),
            new("ip", RouteKind.Ip, "10.0.0.0/8", RouteAction.Group, TargetId: "two", UseZapret: true),
            new("plain", RouteKind.Domain, "plain.example", RouteAction.Group, TargetId: "sub")];
        foreach (var tun in new[] { false, true })
        foreach (var preferVpn in new[] { false, true })
        foreach (var running in new[] { false, true })
        {
            using var config = JsonDocument.Parse(MihomoConfiguration.Compose(profiles, "one", new(17891, 17890, new string('a', 64), tun, false, preferVpn, running), rules, [], groups));
            var lines = config.RootElement.GetProperty("rules").EnumerateArray().Select(r => r.GetString()).ToArray();
            var useDpi = !preferVpn && running;
            Assert.Equal("DOMAIN-SUFFIX,proxy.example," + (useDpi ? "DIRECT" : "PROXY"), lines[0]);
            Assert.Equal("DOMAIN-SUFFIX,group.example," + (useDpi ? "DIRECT" : "SOL-G-sub"), lines[1]);
            Assert.Equal("DOMAIN-SUFFIX,server.example," + (useDpi ? "DIRECT" : "SOL-two"), lines[2]);
            Assert.Equal("IP-CIDR,10.0.0.0/8,SOL-two,no-resolve", lines[3]);
            Assert.Equal("DOMAIN-SUFFIX,plain.example,SOL-G-sub", lines[4]);
        }
    }

    [Fact]
    public void AllBundledCatalogsBuildTypedArgumentsWithoutExecutingAnything()
    {
        var community = new CommunityZapret(_directory);
        var presets = new ZapretPresets(community);
        var profiles = community.Profiles.ToArray();
        Assert.True(profiles.Length > 60);
        // Parsing only: stand-in files allow checking every selector and expansion without a driver/binary.
        var bundle = Path.Combine(_directory, "assets");
        using var manifestStream = typeof(CommunityZapret).Assembly.GetManifestResourceStream("SOL.zapret2.json")!;
        using var manifest = JsonDocument.Parse(manifestStream);
        var knownFiles = manifest.RootElement.GetProperty("files").EnumerateArray().Select(entry => entry.GetProperty("file").GetString()!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var relative in knownFiles)
        {
            var file = Path.Combine(bundle, relative);Directory.CreateDirectory(Path.GetDirectoryName(file)!);File.WriteAllText(file, "test");
        }
        foreach (var argument in profiles.SelectMany(p => p.Arguments).Where(a => a.Contains("{ROOT}")))
        {
            var relative = argument[(argument.IndexOf("{ROOT}", StringComparison.Ordinal) + 6)..].TrimStart('/');
            Assert.Contains(relative, knownFiles);
        }
        foreach (var preset in profiles.Select(p => p.Id))
        foreach (var quic in new[] { false, true })
        {
            var arguments = presets.BuildArguments(bundle, new(preset, quic, false));
            Assert.NotEmpty(arguments);
            Assert.DoesNotContain(arguments, a => a.Contains("{ROOT}") || a.Contains('%') || a.StartsWith("--dpi-desync"));
        }
        Assert.Throws<InvalidOperationException>(() => presets.BuildArguments(bundle, new("--lua-init=arbitrary")));
    }

    [Fact]
    public async Task NonAdministratorCannotStartDriverOrAutoCheck()
    {
        await using var service = new ZapretService("does-not-exist", _directory, new Geo(), () => false);
        var request = new ZapretRequest(new("split"), false, [], []);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartAsync(request, CancellationToken.None));
        Assert.Contains("администратора", error.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.AutoCheckAsync(["split"], request, ProbeScope.Both, true, _ => { }, _ => { }, CancellationToken.None));
        Assert.False(service.Snapshot.Running);
        Assert.False(Directory.Exists(Path.Combine(_directory, "runtime")));
    }

    [Fact]
    public void AutoOnIpAndProcessDoesNotBypassVpnWhenZapretCannotExpressCondition()
    {
        var imported = Assert.Single(new ProxyImporter().Parse("socks5://127.0.0.1:9#test"));
        var profile = new Sol.Core.Profiles.ProxyProfile("test", "local", imported.Name, imported.Parameters);
        using var document = JsonDocument.Parse(MihomoConfiguration.Compose([profile], profile.Id,
            new(17891, 17890, new string('a', 64), PreferVpn: false, ZapretRunning: true),
            [new("ip", RouteKind.Ip, "10.0.0.0/8", RouteAction.Auto), new("process", RouteKind.Process, "browser.exe", RouteAction.Auto)]));
        var rules = document.RootElement.GetProperty("rules").EnumerateArray().Select(r => r.GetString()).ToArray();
        Assert.Contains("IP-CIDR,10.0.0.0/8,PROXY,no-resolve", rules);
        Assert.Contains("PROCESS-NAME,browser.exe,PROXY", rules);
    }
    [Theory]
    [InlineData(false, "REJECT")]
    [InlineData(true, "DIRECT")]
    public void ExplicitZapretRouteIsBlockedWhenItsEngineIsUnavailable(bool running, string expected)
    {
        var imported = new ProxyImporter().Parse("socks5://127.0.0.1:9#test")[0];
        var profile = new Sol.Core.Profiles.ProxyProfile("test", "local", imported.Name, imported.Parameters);
        using var document = JsonDocument.Parse(MihomoConfiguration.Compose([profile], profile.Id,
            new(17891, 17890, new string('a', 64), ZapretRunning: running),
            [new("site", RouteKind.Domain, "example.org", RouteAction.Zapret)]));
        Assert.Equal("DOMAIN-SUFFIX,example.org," + expected, document.RootElement.GetProperty("rules")[0].GetString());
    }
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
}
