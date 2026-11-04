using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Sol.Core.Zapret;
using Sol.Infrastructure.Zapret;

namespace Sol.Foundation.Tests;

public class AsterlikeCatalogTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "SOL-asterlike-tests-" + Guid.NewGuid().ToString("N"));
    private string Cache => Path.Combine(_directory, "catalog.json");
    private const string Commit = "e3b88210cd774c5832bee13877ab4c592c2a48b3";
    private static string Presets => AsterlikeSourceAdapter.Baseline("PresetService");
    private static string Candidates => AsterlikeSourceAdapter.Baseline("ComboStrategyCatalog");
    [Fact]
    public void ReviewedBlobExtractionRetainsCompatibleRecipesAndSkipsNewDependencies()
    {
        var result = AsterlikeSourceAdapter.Parse(AsterlikeSourceAdapter.Baseline("20261104-PresetService"),
            AsterlikeSourceAdapter.Baseline("20261104-ComboStrategyCatalog"), "17ac378deb8e37e675ca293efa5eb57f4162dfe8");
        Assert.Equal(37, result.Profiles.Length);Assert.True(result.Skipped >= 5);
        Assert.All(result.Profiles, profile => Assert.True(OnlineZapretCatalog.ValidProfile(profile)));
        Assert.DoesNotContain(result.Profiles.SelectMany(p => p.Arguments), argument => argument.Contains("tls_sochi") || argument.Contains("tls_sferum"));
    }
    [Fact]
    public void ChangedReviewedBuilderStillFailsInsteadOfAcceptingUnknownSemantics()
    {
        var changed = AsterlikeSourceAdapter.Baseline("20261104-PresetService").Replace("--filter-tcp=443-65535", "--filter-tcp=22");
        Assert.Throws<InvalidDataException>(() => AsterlikeSourceAdapter.Parse(changed,
            AsterlikeSourceAdapter.Baseline("20261104-ComboStrategyCatalog"), Commit));
    }

    [Fact] public void ReadsSevenCombosAndThirtyCandidatesWithoutRunningDownloadedCode()
    {
        var result = AsterlikeSourceAdapter.Parse(Presets, Candidates, Commit);
        Assert.True(result.Profiles.Length == 37, string.Join("\n", result.SkippedReasons));Assert.Equal(2, result.Skipped);
        Assert.Equal(37, result.Profiles.Select(p => p.Id).Distinct().Count());
        var recommended = Assert.Single(result.Profiles, p => p.Name == "Комбо (рекомендуемый)");
        Assert.Contains("--lua-desync=hostfakesplit:host=www.google.com:tcp_ts=-1000:tcp_md5:repeats=4", recommended.Arguments);
        Assert.Contains("--lua-desync=fake:blob=tls_google:tcp_md5:tcp_seq=-10000:repeats=6", recommended.Arguments);
        Assert.All(result.Profiles, p => Assert.True(OnlineZapretCatalog.ValidProfile(p), p.Name));
        Assert.DoesNotContain(recommended.Arguments, a => a.Contains("EXCLUDE") || a.Contains("fake_default_tls ="));
        Assert.Equal(2, recommended.Arguments.Count(a => a.StartsWith("--filter-tcp=")));
    }
    [Fact] public void ChangedCompatibleBundleCreatesRevisionAndPreservesOtherPresets()
    {
        var original = AsterlikeSourceAdapter.Parse(Presets, Candidates, Commit);
        var changed = AsterlikeSourceAdapter.Parse(Presets.Replace("host=www.google.com:tcp_ts=-1000:tcp_md5:repeats=4", "host=vk.com:tcp_ts=-1000:tcp_md5:repeats=4"), Candidates, Commit);
        Assert.Equal(37, changed.Profiles.Length);
        Assert.NotEqual(original.Profiles[0].Id, changed.Profiles[0].Id);
        Assert.Equal(original.Profiles[^1].Id, changed.Profiles[^1].Id);
    }
    [Fact] public void StringCommentsAndFormattingAreParsedAsCSharpSyntax()
    {
        var source = Presets.Replace("recommended: true,", "/* Комбо(\"fake\") */ recommended:\n true,");
        var parsed = AsterlikeSourceAdapter.Parse(source, Candidates, Commit);
        Assert.Equal(37, parsed.Profiles.Length);
        Assert.Equal(AsterlikeSourceAdapter.Parse(Presets, Candidates, Commit).Profiles[0].Id, parsed.Profiles[0].Id);
    }
    [Fact] public void ChangedBuilderFailsWholeImportInsteadOfSilentlyMisreadingSemantics() =>
        Assert.Throws<InvalidDataException>(() => AsterlikeSourceAdapter.Parse(Presets.Replace("--filter-tcp=443-65535", "--filter-tcp=22"), Candidates, Commit));
    [Fact] public void DynamicExpressionsAreNotExecutedAndDependentPresetsAreSkipped()
    {
        var source = Presets.Replace("youtubeTls: RecYoutubeTls", "youtubeTls: System.IO.File.ReadAllLines(\"private.txt\")");
        var result = AsterlikeSourceAdapter.Parse(source, Candidates, Commit);
        Assert.Equal(35, result.Profiles.Length);Assert.Equal(4, result.Skipped);
    }
    [Fact] public async Task UpdateDownloadsExactlyOneCommitAndRetainsWorkingRevisions()
    {
        using var client = Client(Presets);var first = await AsterlikeCatalogUpdate.UpdateAsync(client, Cache);
        Assert.Equal(37, first.Accepted);Assert.Equal(OnlineZapretCatalog.AsterlikeRepository, first.Repository);
        var id = OnlineZapretCatalog.Read(Cache).Profiles[0].Id;
        using var changed = Client(Presets.Replace("host=www.google.com:tcp_ts=-1000:tcp_md5:repeats=4", "host=vk.com:tcp_ts=-1000:tcp_md5:repeats=4"));
        var second = await AsterlikeCatalogUpdate.UpdateAsync(changed, Cache);
        Assert.True(second.Added > 0);Assert.Contains(OnlineZapretCatalog.Read(Cache).Profiles, p => p.Id == id);
    }
    [Theory]
    [InlineData("checksum")]
    [InlineData("offline")]
    [InlineData("changed-builder")]
    public async Task FailureDoesNotDamagePreviousCompleteCatalog(string failure)
    {
        using var good = Client(Presets);await AsterlikeCatalogUpdate.UpdateAsync(good, Cache);var previous = File.ReadAllBytes(Cache);
        using var broken = Client(failure == "changed-builder" ? Presets.Replace("--filter-tcp=443-65535", "--filter-tcp=22") : Presets, failure);
        await Assert.ThrowsAnyAsync<Exception>(() => AsterlikeCatalogUpdate.UpdateAsync(broken, Cache));
        Assert.Equal(previous, File.ReadAllBytes(Cache));
    }
    private static HttpClient Client(string source, string? failure = null)
    {
        var bodies = new Dictionary<string, string> { ["Services/Strategies/PresetService.cs"] = source, ["Services/Strategies/ComboStrategyCatalog.cs"] = Candidates };
        string Sha(string body)
        {
            var bytes = Encoding.UTF8.GetBytes(body);
            return Convert.ToHexString(SHA1.HashData(Encoding.ASCII.GetBytes($"blob {bytes.Length}\0").Concat(bytes).ToArray())).ToLowerInvariant();
        }
        return new(new Handler(request =>
        {
            Assert.Contains(OnlineZapretCatalog.AsterlikeRepository, request.RequestUri!.AbsoluteUri);
            if (failure == "offline") return new(HttpStatusCode.ServiceUnavailable);
            var url = request.RequestUri.AbsoluteUri;string body;
            if (url.Contains("/commits/")) body = JsonSerializer.Serialize(new { sha = Commit });
            else if (url.Contains("/git/trees/")) body = JsonSerializer.Serialize(new { truncated = false, tree = bodies.Select(b => new { path = b.Key, type = "blob", sha = failure == "checksum" ? new string('0', 40) : Sha(b.Value) }).ToArray() });
            else { Assert.Contains("/" + Commit + "/", url);body = bodies.Single(b => url.EndsWith(b.Key)).Value; }
            return new(HttpStatusCode.OK) { Content = new StringContent(body) };
        }));
    }
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(reply(request));
    }
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
}

