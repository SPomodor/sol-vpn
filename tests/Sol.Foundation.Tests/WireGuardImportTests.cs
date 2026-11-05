using Sol.Core.Profiles;
using Sol.Infrastructure.Profiles;

namespace Sol.Foundation.Tests;

public sealed class WireGuardImportTests
{
    public const string Configuration = """
        warp-common: &warp-common
          type: wireguard
          ip: 172.16.0.2
          private-key: eCtXsJZ27+4PbhDkHnB923tkUn2Gj59wZw5wFA75MnU=
          mtu: 1280
          udp: true
          peers:
            - server: 127.0.0.1
              port: 51820
              public-key: Cr8hWlKvtDt7nrvf+f0brNQQzabAqrjfBvas9pmowjo=
              pre-shared-key: AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=
              allowed-ips: ['0.0.0.0/0']
              reserved: [1, 2, 3]
        proxies:
          - <<: *warp-common
            name: RU FAST
            mtu: 1400
        proxy-groups:
          - {name: PROXY, type: select, proxies: [RU FAST]}
        rules:
          - MATCH,PROXY
        """;

    [Fact]
    public void WireGuardTemplateMergePreservesPeersKeysAndExplicitOverrides()
    {
        var policy = new ProxyImporter().ParseConfiguration(Configuration);
        var proxy = Assert.Single(policy.Proxies);Assert.Equal("RU FAST", proxy.Name);
        Assert.Equal("wireguard", proxy.Parameters.GetProperty("type").GetString());
        Assert.Equal(1400, proxy.Parameters.GetProperty("mtu").GetInt32());
        Assert.False(proxy.Parameters.TryGetProperty("<<", out _));
        var peer = proxy.Parameters.GetProperty("peers")[0];Assert.Equal(51820, peer.GetProperty("port").GetInt32());
        Assert.Equal("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=", peer.GetProperty("pre-shared-key").GetString());
        Assert.Equal(ProxyGroupKind.Select, Assert.Single(policy.Groups).Kind);
    }

    [Fact]
    public void WireGuardSimplifiedSyntaxKeepsPresharedKey()
    {
        var node = Assert.Single(new ProxyImporter().Parse("proxies:\n- {name: WG, type: wireguard, server: 127.0.0.1, port: 51820, private-key: test, public-key: peer, pre-shared-key: '0000'}"));
        Assert.Equal("0000", node.Parameters.GetProperty("pre-shared-key").GetString());
        Assert.Throws<InvalidOperationException>(() => new ProxyImporter().Parse("proxies:\n- {name: Bad, type: wireguard, peers: []}"));
    }
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public void YamlWithUrlsAndWindowsTextBoxLineEndingsIsNotMisclassifiedAsUriList(string newline)
    {
        var text = ("# Template: https://example.invalid/template\nexternal-ui-url: https://example.invalid/ui\n" + Configuration).ReplaceLineEndings(newline);
        var policy = new ProxyImporter().ParseConfiguration(text);
        Assert.Equal("RU FAST", Assert.Single(policy.Proxies).Name);
        Assert.Equal(ProxyGroupKind.Select, Assert.Single(policy.Groups).Kind);Assert.Single(policy.Rules);
    }
}
