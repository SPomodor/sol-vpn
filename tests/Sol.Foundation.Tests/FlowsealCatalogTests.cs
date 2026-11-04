using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Sol.Core.Zapret;
using Sol.Infrastructure.Zapret;

namespace Sol.Foundation.Tests;

public class FlowsealCatalogTests
{
    [Theory][InlineData("[]")][InlineData("{\"Revisions\":[]}")][InlineData("{\"Revisions\":null}")]
    public void InvalidCacheIsIgnoredWithoutBreakingApplicationStartup(string json)
    {
        var path=Path.Combine(Path.GetTempPath(),"SOL-invalid-flowseal-"+Guid.NewGuid().ToString("N")+".json");
        File.WriteAllText(path,json);Assert.Empty(FlowsealCatalog.Read(path));
    }
    private static string Source(int position = 2) => """
        @echo off
        start "zapret" /min "%BIN%winws.exe" --wf-tcp=80,443,%GameFilterTCP% --wf-udp=443,%GameFilterUDP% ^
        --filter-tcp=80,443 --hostlist="%LISTS%list-general.txt" --dpi-desync=multisplit --dpi-desync-split-pos=
        """.TrimEnd() + position;
    private static string Sha(byte[] data) => Convert.ToHexString(SHA1.HashData(Encoding.ASCII.GetBytes($"blob {data.Length}\0").Concat(data).ToArray())).ToLowerInvariant();
    private static HttpClient Client(string commit, int position = 2, bool corrupt = false, bool offline = false, bool unsupported = false)
    {
        var files = new Dictionary<string,byte[]>
        {
            ["general.bat"] = Encoding.UTF8.GetBytes(Source(position) + (unsupported ? " --lua-init=untrusted" : "")),
            ["general (ALT3).bat"] = Encoding.UTF8.GetBytes(Source() + " --dpi-desync-hostfakesplit-mod=host=ya.ru,altorder=1"),
            ["lists/list-general.txt"] = Encoding.UTF8.GetBytes("example.org\n")
        };
        return new(new Handler(request =>
        {
            if (offline) return new(HttpStatusCode.ServiceUnavailable);
            var url = request.RequestUri!.AbsolutePath;
            byte[] body;
            if (url.EndsWith("/commits/main")) body = JsonSerializer.SerializeToUtf8Bytes(new { sha=commit });
            else if (url.Contains("/git/trees/")) body = JsonSerializer.SerializeToUtf8Bytes(new { truncated=false,tree=files.Select(f => new { type="blob",path=f.Key,sha=corrupt ? new string('0',40) : Sha(f.Value) }) });
            else body = files.Single(f => Uri.UnescapeDataString(url).EndsWith('/' + f.Key)).Value;
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
        }));
    }
    [Fact] public async Task DownloadsHeadAdaptsAndKeepsOldRevisionsAvailable()
    {
        var root = Path.Combine(Path.GetTempPath(),"SOL-flowseal-"+Guid.NewGuid().ToString("N"));var cache=Path.Combine(root,"cache.json");var assets=Path.Combine(root,"assets");
        using var first=Client(new string('a',40));var initial=await FlowsealCatalog.UpdateAsync(first,cache,assets);
        Assert.Equal(1,initial.Accepted);Assert.Equal(1,initial.Skipped);Assert.Equal(1,initial.Added);
        var original=FlowsealCatalog.Read(cache,assets).Single();
        Assert.Contains("--lua-desync=multisplit:pos=2",original.Arguments);
        Assert.DoesNotContain(original.Arguments,a => a.StartsWith("--dpi-desync") || a.Contains('%'));
        using var second=Client(new string('b',40),3);var updated=await FlowsealCatalog.UpdateAsync(second,cache,assets);
        Assert.Equal(1,updated.Added);var profiles=FlowsealCatalog.Read(cache,assets);Assert.Equal(2,profiles.Length);
        Assert.Contains(profiles,p => p.Id==original.Id);Assert.NotEqual(initial.ProfileIds[0],updated.ProfileIds[0]);
        using var same=Client(new string('b',40),3);Assert.Equal(0,(await FlowsealCatalog.UpdateAsync(same,cache,assets)).Added);
        Assert.Equal(2,FlowsealCatalog.Read(cache,assets).Length);
        File.WriteAllText(Path.Combine(assets,new string('b',40),"lists","list-general.txt"),"tampered");
        Assert.Single(FlowsealCatalog.Read(cache,assets));
    }
    [Theory][InlineData("offline")][InlineData("corrupt")][InlineData("unsupported")]
    public async Task FailedDownloadLeavesPublishedCacheAndDependenciesUntouched(string failure)
    {
        var root=Path.Combine(Path.GetTempPath(),"SOL-flowseal-failure-"+Guid.NewGuid().ToString("N"));var cache=Path.Combine(root,"cache.json");var assets=Path.Combine(root,"assets");
        using var good=Client(new string('a',40));await FlowsealCatalog.UpdateAsync(good,cache,assets);
        var before=File.ReadAllBytes(cache);var ids=FlowsealCatalog.Read(cache,assets).Select(p => p.Id).ToArray();
        using var bad=Client(new string('b',40),corrupt:failure=="corrupt",offline:failure=="offline",unsupported:failure=="unsupported");
        await Assert.ThrowsAnyAsync<Exception>(() => FlowsealCatalog.UpdateAsync(bad,cache,assets));
        Assert.Equal(before,File.ReadAllBytes(cache));Assert.Equal(ids,FlowsealCatalog.Read(cache,assets).Select(p => p.Id));
    }
    [Theory]
    [InlineData(" --lua-init=evil")]
    [InlineData(" --dpi-desync-split-pos=2:lua=evil")]
    [InlineData(" --hostlist=\"%LISTS%../../outside.txt\"")]
    public void AdapterRejectsUnknownCodeAndEscapingPaths(string extra)
        => Assert.Throws<InvalidDataException>(() => FlowsealSourceAdapter.Parse("general.bat",Encoding.UTF8.GetBytes(Source()+extra),new string('a',40),p => "{FLOWSEAL}/"+p));
    private sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> reply):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken) => Task.FromResult(reply(request));
    }
}
