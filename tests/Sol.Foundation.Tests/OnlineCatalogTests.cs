using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Sol.Core.Zapret;
using Sol.Infrastructure.Zapret;

namespace Sol.Foundation.Tests;

public class OnlineCatalogTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "SOL-catalog-tests-" + Guid.NewGuid().ToString("N"));
    private string Cache => Path.Combine(_directory, "catalog.json");
    private const string Commit = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Source = "--wf-tcp-out\n80,443,2053,2083,2087,2096,8443,%GameFilter%\n--lua-init\n@lua/zapret-lib.lua\n--lua-init\n@lua/zapret-antidpi.lua\n--blob=google_tls:@blobs/tls_clienthello_www_google_com.bin\n--filter-tcp=443\n--filter-l7=tls\n--hostlist=@lists/list-discord.txt\n--payload=tls_client_hello\n--lua-desync=fake:blob=google_tls:tcp_ts=-1000:repeats=8\n";

    [Fact] public void ParsesNativeTwoLineFormatAndNormalizesOnlyKnownPaths()
    {
        var p = OnlineZapretCatalog.Parse("default", Source, Commit);
        Assert.True(OnlineZapretCatalog.ValidProfile(p));
        Assert.Contains("--hostlist={ROOT}/lists/community/list-discord.txt", p.Arguments);
        Assert.DoesNotContain(p.Arguments, a => a.Contains("GameFilter"));
        Assert.Equal(p.Id, OnlineZapretCatalog.Parse("default", Source, new string('b', 40)).Id);
        Assert.NotEqual(p.Id, OnlineZapretCatalog.Parse("default", Source.Replace("repeats=8", "repeats=6"), Commit).Id);
    }
    [Theory]
    [InlineData("--lua-init=os.execute('calc')")]
    [InlineData("--lua-init=@C:/unknown.lua")]
    [InlineData("--hostlist=@lists/../../private.txt")]
    [InlineData("--lua-desync=unknown:eval=anything")]
    [InlineData("--debug=@C:/arbitrary.txt")]
    public void RejectsUnreviewedFlagsScriptsAndPaths(string argument) =>
        Assert.Throws<InvalidDataException>(() => OnlineZapretCatalog.Parse("default", Source + argument, Commit));

    [Fact] public void CacheIsRevalidatedAndTamperedArgumentsAreNotLoaded()
    {
        var p = OnlineZapretCatalog.Parse("default", Source, Commit);
        OnlineZapretCatalog.Save(new(DateTimeOffset.UtcNow, Commit, [p]), Cache);
        Assert.Single(OnlineZapretCatalog.Read(Cache).Profiles);
        File.WriteAllText(Cache, File.ReadAllText(Cache).Replace("zapret-lib.lua", "malicious.lua"));
        Assert.Empty(OnlineZapretCatalog.Read(Cache).Profiles);
        File.WriteAllText(Cache, "{partial");Assert.Empty(OnlineZapretCatalog.Read(Cache).Profiles);
    }

    [Fact] public async Task CompleteDownloadMergesVersionsAndDoesNotReplaceWorkingRevision()
    {
        using var client = Client(Source);
        var first = await OnlineZapretCatalog.UpdateAsync(client, Cache);
        Assert.Equal(1, first.Added);
        var id = OnlineZapretCatalog.Read(Cache).Profiles.Single().Id;
        using var revised = Client(Source.Replace("repeats=8", "repeats=6"));
        var second = await OnlineZapretCatalog.UpdateAsync(revised, Cache);
        Assert.Equal(1, second.Added);
        Assert.Equal(2, OnlineZapretCatalog.Read(Cache).Profiles.Length);
        Assert.Contains(OnlineZapretCatalog.Read(Cache).Profiles, p => p.Id == id);
        var repeat = await OnlineZapretCatalog.UpdateAsync(revised, Cache);Assert.Equal(0, repeat.Added);
    }

    [Theory]
    [InlineData("corrupt")]
    [InlineData("offline")]
    [InlineData("unsupported")]
    public async Task FailedUpdateLeavesLastCompleteSnapshotByteForByte(string failure)
    {
        using var good = Client(Source);await OnlineZapretCatalog.UpdateAsync(good, Cache);
        var old = File.ReadAllBytes(Cache);
        using var broken = Client(failure == "unsupported" ? Source + "--lua-init=unsafe" : Source, failure);
        await Assert.ThrowsAnyAsync<Exception>(() => OnlineZapretCatalog.UpdateAsync(broken, Cache));
        Assert.Equal(old, File.ReadAllBytes(Cache));
    }

    private static HttpClient Client(string text, string? failure = null)
    {
        var payload = Encoding.UTF8.GetBytes(text);
        var sha = Convert.ToHexString(SHA1.HashData(Encoding.ASCII.GetBytes($"blob {payload.Length}\0").Concat(payload).ToArray())).ToLowerInvariant();
        return new(new Handler(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            if (failure == "offline") return new(HttpStatusCode.ServiceUnavailable);
            var body = url.Contains("/commits/") ? JsonSerializer.Serialize(new { sha = Commit }) :
                url.Contains("/git/trees/") ? JsonSerializer.Serialize(new { truncated = false, tree = new[] { new { type = "blob", path = "presets/default.txt", sha = failure == "corrupt" ? new string('0', 40) : sha } } }) : text;
            return new(HttpStatusCode.OK) { Content = new StringContent(body) };
        }));
    }
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(reply(request));
    }
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
}

