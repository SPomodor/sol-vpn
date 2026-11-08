using System.Net;
using System.Text;
using System.Text.Json;
using Sol.Core.Profiles;
using Sol.Core.Routing;
using Sol.Infrastructure.Mihomo;
using Sol.Infrastructure.Profiles;

namespace Sol.Foundation.Tests;

public sealed class ProfileTests : IDisposable
{
    private const string Vless = "vless://11111111-1111-4111-8111-111111111111@example.org:443?security=tls&type=ws&host=example.org&path=%2Fvpn#Test";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "SOL.Profile.Tests", Guid.NewGuid().ToString("N"));
    private sealed class Source : ISubscriptionSource
    {
        public Task<SubscriptionContent> FetchAsync(Uri url, CancellationToken token) => throw new InvalidOperationException("offline");
    }
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(send(request));
    }
    [Fact]
    public async Task ChoosingServerAlsoUpdatesSubscriptionsPrimarySelector()
    {
        var catalog = new ProfileCatalog(new ProtectedProfileCatalogStore(_directory), new ProxyImporter(), new Source());
        await catalog.ImportAsync("proxies:\n- {name: One, type: socks5, server: 127.0.0.1, port: 9001}\n- {name: Two, type: socks5, server: 127.0.0.1, port: 9002}\nproxy-groups:\n- {name: PROXY, type: select, proxies: [One, Two]}", "Test", null, default);
        var second = catalog.State.Profiles.Single(profile => profile.Name == "Two");
        await catalog.SelectAsync(second.Id);
        Assert.Equal(second.Id, catalog.State.Groups.Single().SelectedMemberId);
        Assert.Equal(second.Id, catalog.State.SelectedId);
    }

    [Theory]
    [InlineData("000001", "000001")]
    [InlineData("null", "")]
    [InlineData("~", "")]
    public void YamlRealityIdsPreserveTextAndAbsentValues(string input, string expected)
    {
        var proxy = Assert.Single(new ProxyImporter().Parse($"proxies:\n- type: vless\n  server: example.org\n  port: 443\n  password: 'null'\n  reality-opts:\n    short-id: {input}\n"));
        Assert.Equal(expected, proxy.Parameters.GetProperty("reality-opts").GetProperty("short-id").GetString());
        Assert.Equal("null", proxy.Parameters.GetProperty("password").GetString());
    }

    [Fact]
    public async Task SubscriptionTitleRefreshAndRepeatedImportKeepOneIdentity()
    {
        var title = "Моя подписка 🚀";
        using var source = new HttpsSubscriptionSource(new Handler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Vless) };
            response.Headers.Add("profile-title", "base64:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(title)));
            return response;
        }));
        var catalog = new ProfileCatalog(new ProtectedProfileCatalogStore(_directory), new ProxyImporter(), source);
        const string url = "https://example.org/sub/private-token";
        await catalog.ImportAsync(url, "", null, default);
        var original = Assert.Single(catalog.State.Subscriptions);
        Assert.Equal(title, original.Name);Assert.True(original.AutomaticName);
        var selected = catalog.State.SelectedId!;await catalog.ToggleFavoriteAsync(selected);
        title = "Новое имя";
        await catalog.ImportAsync(url, original.Name, original.Id, default);
        Assert.Equal(title, Assert.Single(catalog.State.Subscriptions).Name);
        await Task.WhenAll(catalog.ImportAsync(url, "", null, default), catalog.ImportAsync(url, "", null, default));
        Assert.Equal(original.Id, Assert.Single(catalog.State.Subscriptions).Id);
        Assert.Single(catalog.State.Profiles);Assert.Equal(selected, catalog.State.SelectedId);Assert.Contains(selected, catalog.State.Favorites);
        await catalog.ImportAsync(url, "Своё имя", original.Id, default);
        title = "Ещё новое имя";
        await catalog.ImportAsync(url, "Своё имя", original.Id, default);
        Assert.Equal("Своё имя", Assert.Single(catalog.State.Subscriptions).Name);
    }

    [Fact]
    public async Task BrokenEncodedTitleUsesFilenameWithoutBreakingSubscription()
    {
        using var source = new HttpsSubscriptionSource(new Handler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Vless) };
            response.Headers.Add("profile-title", "base64:broken!");
            response.Content.Headers.ContentDisposition = new("attachment") { FileNameStar = "Subscription" };
            return response;
        }));
        var result = await source.FetchAsync(new Uri("https://example.org/sub"), default);
        Assert.Equal("Subscription", result.Title);Assert.Equal(Vless, result.Text);
    }

    [Fact]
    public async Task RepairingLegacyNullShortIdPreservesExistingIdentityAndFavorite()
    {
        var uri = "vless://11111111-1111-4111-8111-111111111111@example.org:443?security=reality&pbk=test&sid=null#Test";
        var importer = new ProxyImporter();
        var imported = Assert.Single(importer.Parse(uri));
        var parameters = System.Text.Json.Nodes.JsonNode.Parse(imported.Parameters.GetRawText())!;
        parameters["reality-opts"]!["short-id"] = "null";
        var store = new ProtectedProfileCatalogStore(_directory);
        store.Save(new() { Subscriptions = [new("sub", "Test", "", DateTimeOffset.UtcNow, null)],
            Profiles = [new("legacy-id", "sub", "Test", JsonSerializer.SerializeToElement(parameters))],
            Favorites = ["legacy-id"], SelectedId = "legacy-id" }, store.Load().Revision);
        var catalog = new ProfileCatalog(store, importer, new Source());
        await catalog.ImportAsync(uri, "Test", "sub", default);
        Assert.Equal("legacy-id", Assert.Single(catalog.State.Profiles).Id);
        Assert.Equal("legacy-id", catalog.State.SelectedId);Assert.Contains("legacy-id", catalog.State.Favorites);
        Assert.Equal("", catalog.State.Profiles[0].Parameters.GetProperty("reality-opts").GetProperty("short-id").GetString());
    }

    [Fact]
    public void ImportsTlsWebsocketAndBase64Lists()
    {
        var importer = new ProxyImporter();
        var proxy = Assert.Single(importer.Parse(Convert.ToBase64String(Encoding.UTF8.GetBytes(Vless))));
        Assert.Equal("Test", proxy.Name);
        Assert.Equal("vless", proxy.Parameters.GetProperty("type").GetString());
        Assert.True(proxy.Parameters.GetProperty("tls").GetBoolean());
        Assert.False(proxy.Parameters.GetProperty("skip-cert-verify").GetBoolean());
        Assert.Equal("/vpn", proxy.Parameters.GetProperty("ws-opts").GetProperty("path").GetString());
    }

    [Theory]
    [InlineData("trojan://password@example.org:443#Trojan", "trojan")]
    [InlineData("ss://YWVzLTEyOC1nY206cGFzc3dvcmQ=@example.org:443#SS", "ss")]
    [InlineData("hy2://password@example.org:443?sni=example.org#HY2", "hysteria2")]
    [InlineData("socks5://user:password@127.0.0.1:1080#Local", "socks5")]
    [InlineData("tuic://11111111-1111-4111-8111-111111111111:password@example.org:443#Tuic", "tuic")]
    public void ImportsCommonUriSchemes(string uri, string type) => Assert.Equal(type, Assert.Single(new ProxyImporter().Parse(uri)).Parameters.GetProperty("type").GetString());

    [Fact]
    public void RemoteRootAndDangerousProfileOptionsAreNotImported()
    {
        var content = "external-controller: 0.0.0.0:9999\ntun: {enable: true}\nproxies:\n  - name: test\n    type: socks5\n    server: localhost\n    port: 1080\n    interface-name: injected\n    certificate: C:/sensitive-file\n    dialer-proxy: DIRECT\n";
        var data = Assert.Single(new ProxyImporter().Parse(content)).Parameters;
        Assert.False(data.TryGetProperty("certificate", out _));
        Assert.False(data.TryGetProperty("interface-name", out _));
        Assert.False(data.TryGetProperty("dialer-proxy", out _));
    }

    [Theory]
    [InlineData("{\"outbounds\":[{\"protocol\":\"vless\"}]}")]
    [InlineData("vless://11111111-1111-4111-8111-111111111111@example.org:443?type=xhttp")]
    [InlineData("proxies:\n- {type: socks5, server: localhost, port: 0}")]
    public void UnsupportedInputIsRejected(string text) => Assert.Throws<InvalidOperationException>(() => new ProxyImporter().Parse(text));

    [Fact]
    public async Task CatalogIsProtectedAndFailedRefreshPreservesExistingSelectionAndFavorites()
    {
        var store = new ProtectedProfileCatalogStore(_directory);
        var catalog = new ProfileCatalog(store, new ProxyImporter(), new Source());
        await catalog.ImportAsync(Vless, "Local", null, default);
        var profile = Assert.Single(catalog.State.Profiles);
        await catalog.ToggleFavoriteAsync(profile.Id);
        await catalog.ImportAsync(Vless.Replace("#Test", "#Renamed"), "New title", profile.SubscriptionId, default);
        Assert.Equal(profile.Id, Assert.Single(catalog.State.Profiles).Id);
        Assert.Equal(profile.Id, catalog.State.SelectedId);
        Assert.Contains(profile.Id, catalog.State.Favorites);
        var revision = store.Load().Revision;
        await Assert.ThrowsAsync<InvalidOperationException>(() => catalog.ImportAsync("https://example.org/private-token", "", profile.SubscriptionId, default));
        Assert.Equal(revision, store.Load().Revision);
        Assert.Equal(profile.Id, new ProfileCatalog(store, new ProxyImporter(), new Source()).State.SelectedId);
        Assert.DoesNotContain("11111111-1111-4111-8111-111111111111", Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(_directory, "profiles.dat"))));
        await catalog.DeleteAsync(profile.SubscriptionId);
        Assert.Empty(catalog.State.Profiles);
        Assert.Empty(catalog.State.Favorites);
        Assert.Null(catalog.State.SelectedId);
    }

    [Fact]
    public async Task HttpsRedirectCannotDowngradeTransport()
    {
        var requests = 0;
        using var source = new HttpsSubscriptionSource(new Handler(_ =>
        {
            requests++;
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new Uri("http://example.org/private-token");
            return response;
        }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => source.FetchAsync(new Uri("https://example.org/private-token"), default));
        Assert.Equal(1, requests);
    }

    [Fact]
    public void CompilerPreservesRulePriorityAndNeverImportsExternalSystemOptions()
    {
        var imported = Assert.Single(new ProxyImporter().Parse(Vless));
        var profile = new ProxyProfile("id", "sub", imported.Name, imported.Parameters);
        var options = new MihomoConfigurationOptions(17891, 17890, new string('s', 64));
        RouteRule[] rules = [new("a", RouteKind.Domain, "example.org", RouteAction.Reject), new("b", RouteKind.Ip, "10.0.0.0/8", RouteAction.Direct)];
        using var document = JsonDocument.Parse(MihomoConfiguration.Compose([profile], "id", options, rules));
        var root = document.RootElement;
        Assert.Equal("127.0.0.1:17891", root.GetProperty("external-controller").GetString());
        Assert.False(root.GetProperty("tun").GetProperty("enable").GetBoolean());
        Assert.Equal(new[] { "DOMAIN-SUFFIX,example.org,REJECT", "IP-CIDR,10.0.0.0/8,DIRECT,no-resolve", "MATCH,DIRECT" }, root.GetProperty("rules").EnumerateArray().Select(x => x.GetString()!).ToArray());
        using var global = JsonDocument.Parse(MihomoConfiguration.Compose([profile], "id", options with { Global = true }, rules));
        Assert.Single(global.RootElement.GetProperty("rules").EnumerateArray());
    }

    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true); }

    [Theory]
    [InlineData(false, false, true, "DIRECT")]
    [InlineData(true, false, true, "DIRECT")]
    [InlineData(true, true, true, "PROXY")]
    [InlineData(true, false, false, "PROXY")]
    public void RuleModeUsesDirectFallbackAndHonorsAutoZapretPriority(bool tun, bool preferVpn, bool zapret, string expected)
    {
        var profile = Assert.Single(new ProxyImporter().Parse(Vless));
        using var config = JsonDocument.Parse(MihomoConfiguration.Compose([new("one", "sub", profile.Name, profile.Parameters)], "one",
            new(17891, 17890, new string('s', 64), tun, false, preferVpn, zapret), [new("auto", RouteKind.Domain, "example.org", RouteAction.Auto)]));
        var rules = config.RootElement.GetProperty("rules").EnumerateArray().Select(value => value.GetString()).ToArray();
        Assert.Equal(new[] { "DOMAIN-SUFFIX,example.org," + expected, "MATCH,DIRECT" }, rules);
        Assert.True(config.RootElement.GetProperty("sniffer").GetProperty("enable").GetBoolean());
    }
}

