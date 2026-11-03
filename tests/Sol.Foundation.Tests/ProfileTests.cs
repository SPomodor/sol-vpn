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
        Assert.Equal(new[] { "DOMAIN-SUFFIX,example.org,REJECT", "IP-CIDR,10.0.0.0/8,DIRECT,no-resolve", "MATCH,PROXY" }, root.GetProperty("rules").EnumerateArray().Select(x => x.GetString()!).ToArray());
        using var global = JsonDocument.Parse(MihomoConfiguration.Compose([profile], "id", options with { Global = true }, rules));
        Assert.Single(global.RootElement.GetProperty("rules").EnumerateArray());
    }

    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true); }
}
