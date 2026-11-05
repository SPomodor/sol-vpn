using Sol.Core.Routing;
using Sol.Infrastructure.Geo;
using Sol.Infrastructure.Profiles;

namespace Sol.Foundation.Tests;

public sealed class GeoAndRuleInputTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CachedTagsSurviveNewCatalogInstancesWithoutDownloadingOrRewritingFiles(bool ip)
    {
        var directory = Path.Combine(Path.GetTempPath(), "SOL.GeoCache.Tests", Guid.NewGuid().ToString("N"));
        try
        {
            using (var empty = new GeoDataCatalog(directory)) Assert.Null(await empty.GetCachedTagsAsync(ip, default));
            Assert.False(Directory.Exists(directory));
            Directory.CreateDirectory(directory);var name = ip ? "geoip.dat" : "geosite.dat";var path = Path.Combine(directory, name);
            byte[] data = [10, 6, 10, 4, 116, 101, 115, 116];
            File.WriteAllBytes(path, data);
            File.WriteAllText(Path.Combine(directory, "manifest.json"), System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string>
                { [name] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)) }));
            var written = File.GetLastWriteTimeUtc(path);
            for (var i = 0; i < 2; i++)
            {
                using var catalog = new GeoDataCatalog(directory);
                Assert.Equal(new[] { "test" }, await catalog.GetCachedTagsAsync(ip, default));
                Assert.Equal(written, File.GetLastWriteTimeUtc(path));
            }
            File.WriteAllBytes(path, [1, 2, 3]);
            using var corrupted = new GeoDataCatalog(directory);
            Assert.Null(await corrupted.GetCachedTagsAsync(ip, default));Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(path));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData(RouteKind.Domain, "https://ПРИМЕР.РФ/path", "xn--e1afmkfd.xn--p1ai")]
    [InlineData(RouteKind.Domain, "*.Example.org.", "example.org")]
    [InlineData(RouteKind.Ip, "2001:db8::1", "2001:db8::1/128")]
    [InlineData(RouteKind.Process, "C:\\Apps\\Browser.exe", "C:/Apps/Browser.exe")]
    public void ValuesNormalizeForMihomo(RouteKind kind, string input, string expected) =>
        Assert.Equal(expected, RuleInput.NormalizeValue(kind, input));

    [Theory]
    [InlineData(RouteKind.Domain, "127.0.0.1")]
    [InlineData(RouteKind.Ip, "1.2.3.4/33")]
    [InlineData(RouteKind.Process, "../Browser.exe")]
    [InlineData(RouteKind.Geosite, "../../secret")]
    public void InvalidValuesAreRejected(RouteKind kind, string input) =>
        Assert.Throws<InvalidOperationException>(() => RuleInput.NormalizeValue(kind, input));

    [Fact]
    public void ProcessPathUsesMihomoPathCondition()
    {
        var codec = new RuleDocumentCodec();
        var rule = new RouteRule("id", RouteKind.Process, "C:/Apps/Browser.exe", RouteAction.Proxy);
        var yaml = codec.Export([rule]);
        Assert.Contains("PROCESS-PATH,", yaml);
        Assert.Equal(rule.Value, Assert.Single(codec.Parse(yaml)).Value);
    }

    [Fact]
    public void CertificateSearchRejectsOtherDomainsAndNormalizesWildcards()
    {
        var json = """[{"name_value":"*.Example.org\napi.example.org\nevil-example.org\nexample.org.evil.org\n127.0.0.1"}]""";
        Assert.Equal(new[] { "example.org", "api.example.org" }, DomainDiscovery.Parse("example.org", System.Text.Encoding.UTF8.GetBytes(json)));
    }

    [Fact]
    public void ProtobufIndexAndDomainParserAgreeAndRejectTruncation()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".dat");
        // GeoSiteList { entry { country_code: "test", domain { type: RootDomain, value: "example.org" } } }
        byte[] valid = [10, 25, 10, 4, 116, 101, 115, 116, 18, 17, 8, 2, 18, 11, 101, 120, 97, 109, 112, 108, 101, 46, 111, 114, 103, 32, 0];
        try
        {
            File.WriteAllBytes(path, valid);
            Assert.Equal(new[] { "test" }, GeoDataIndex.Read(path));
            var domain = Assert.Single(GeoSiteDomains.Read(path, "test"));
            Assert.Equal(2, domain.Type);Assert.Equal("example.org", domain.Value);
            File.WriteAllBytes(path, valid[..^1]);
            Assert.Throws<InvalidOperationException>(() => GeoDataIndex.Read(path));
            Assert.Throws<InvalidOperationException>(() => GeoSiteDomains.Read(path, "test"));
        }
        finally { File.Delete(path); }
    }
}
