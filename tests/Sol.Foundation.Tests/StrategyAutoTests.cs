using System.Net;
using Sol.Core.Zapret;
using Sol.Infrastructure.Zapret;

namespace Sol.Foundation.Tests;

public class StrategyAutoTests
{
    private static ProbeSignal Pass => new(ProbeOutcome.Passed, "ok");
    private static ProbeSignal Fail => new(ProbeOutcome.Failed, "fail");
    [Fact] public async Task WeightsRealPageAboveHandshakeAndAlwaysRestoresOriginal()
    {
        var state = "original";var restored = false;
        var result = await StrategyAutoCheck.RunAsync([new("handshake", "TLS only", ""), new("page", "Page", "")],
            p => { state = p?.Id ?? "baseline";return Task.CompletedTask; }, _ => Task.FromResult(new[] { state == "handshake" ? new HostProbeResult("discord.com", Pass, Pass, Fail) : state == "page" ? new HostProbeResult("discord.com", Fail, Fail, Pass) : new HostProbeResult("discord.com", Fail, Fail, Fail) }),
            () => { state = "original";restored = true;return Task.CompletedTask; }, _ => { }, _ => { }, CancellationToken.None);
        Assert.Equal("page", result.Best!.Id);Assert.True(restored);Assert.Equal("original", state);
    }
    [Fact] public async Task CancellationDuringProbeStillRestores()
    {
        using var ct = new CancellationTokenSource();var restoreCount = 0;var probes = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StrategyAutoCheck.RunAsync([new("x", "x", "")], _ => Task.CompletedTask,
            token => { if (++probes > 1) { ct.Cancel();token.ThrowIfCancellationRequested(); } return Task.FromResult(new[] { new HostProbeResult("discord.com", Fail, Fail, Fail) }); },
            () => { restoreCount++;return Task.CompletedTask; }, _ => { }, _ => { }, ct.Token));
        Assert.Equal(1, restoreCount);
    }
    [Fact] public async Task FailedCandidateDoesNotAbortLaterCandidates()
    {
        var restored = false;
        var result = await StrategyAutoCheck.RunAsync([new("bad", "bad", ""), new("good", "good", "")],
            p => p?.Id == "bad" ? throw new InvalidOperationException("bad strategy") : Task.CompletedTask,
            _ => Task.FromResult(new[] { new HostProbeResult("discord.com", Pass, Pass, Pass) }),
            () => { restored = true;return Task.CompletedTask; }, _ => { }, _ => { }, CancellationToken.None);
        Assert.Equal(2, result.Scores.Length);Assert.Equal("good", result.Best!.Id);Assert.True(restored);
    }
    [Fact] public void UnsupportedTlsDoesNotPenalizeSupportedChecks()
    {
        var row = new HostProbeResult("discord.com", Pass, new(ProbeOutcome.Unsupported, "Windows"), Pass);
        Assert.Equal(4, row.Maximum);Assert.Equal(4, row.Weighted);Assert.True(row.Perfect);
    }
    [Fact] public void CompositionRetainsSeparateServiceBundlesAndIsBrokerCompatible()
    {
        var d = (new CommunityZapret(Path.GetTempPath())).Find("community.combo.vk")!;var y = (new CommunityZapret(Path.GetTempPath())).Find("community.combo.alt10")!;
        var generated = StrategyComposition.Create(d, y);
        Assert.True(OnlineZapretCatalog.ValidProfile(generated));
        Assert.Contains(generated.Arguments, a => a.Contains("hostfakesplit:host=vk.com"));
        Assert.Contains(generated.Arguments, a => a.Contains("blob=tls_google:tcp_ts=-1000:ip_id=zero:repeats=6"));
        var directory = Path.Combine(Path.GetTempPath(), "SOL-generation-test-" + Guid.NewGuid().ToString("N"));
        try { var cache = Path.Combine(directory, "catalog.json");StrategyComposition.Save([generated], cache);Assert.Single(OnlineZapretCatalog.Read(cache).Profiles); }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
    [Theory]
    [InlineData("www.youtube.com", 200, "<html>ytcfg.set({})</html>", true)]
    [InlineData("www.youtube.com", 200, "empty blocked shell", false)]
    [InlineData("discord.com", 403, "captcha", false)]
    [InlineData("discord.com", 200, "discord login page", true)]
    [InlineData("cdn.discordapp.com", 404, "not found", true)]
    [InlineData("discord.com", 200, "discord доступ ограничен", false)]
    public void RealPageMarkerIsRequiredForMainServices(string host, int status, string body, bool success) =>
        Assert.Equal(success, DetailedServiceProbes.ValidatePage(host, status, body).Passed);
    [Fact] public async Task BrowserProbeReadsBodyAndNegotiatesHttp2WithFallback()
    {
        using var client = new HttpClient(new Handler(request =>
        {
            Assert.Equal(HttpVersion.Version20, request.Version);Assert.Equal(HttpVersionPolicy.RequestVersionOrLower, request.VersionPolicy);
            return new(HttpStatusCode.OK) { Content = new StringContent("ytcfg"), Version = HttpVersion.Version20 };
        }));
        var signal = await DetailedServiceProbes.ReadPageAsync(client, "www.youtube.com", "https://www.youtube.com/", CancellationToken.None);
        Assert.True(signal.Passed);Assert.Contains("HTTP/2.0", signal.Detail);
    }
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(reply(request));
    }
}
