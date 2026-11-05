using Sol.Infrastructure.Geo;
using Sol.Infrastructure.Zapret;

namespace Sol.Foundation.Tests;

public sealed class StrategyClearTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "SOL.StrategyClear.Tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task ClearRemovesSavedAndGeneratedStrategiesAndKeepsBundledDisabledAfterRestart()
    {
        using var geo = new GeoDataCatalog(Path.Combine(_directory, "geo"));
        var data = Path.Combine(_directory, "zapret");
        await using (var service = new ZapretService("not-used", data, geo, () => false))
        {
            Assert.True(service.Presets.Count > 60);
            service.SaveArguments("community.combo.recommended", string.Join('\n', service.GetArguments("community.combo.recommended")));
            Assert.Contains(service.Presets, p => p.Id.StartsWith("generated.sol."));
            foreach (var file in new[] { "flowseal-catalog.json", "asterlike-catalog.json", "community-catalog.json" }) File.WriteAllText(Path.Combine(data, file), "{}");
            File.WriteAllText(Path.Combine(data, "unrelated.txt"), "keep");
            await service.ClearAllStrategiesAsync(default);
            Assert.Empty(service.Presets);
        }
        await using var reopened = new ZapretService("not-used", data, geo, () => false);
        Assert.Empty(reopened.Presets);
        foreach (var file in new[] { "flowseal-catalog.json", "asterlike-catalog.json", "community-catalog.json", "generated-catalog.json" }) Assert.False(File.Exists(Path.Combine(data, file)));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(data, "unrelated.txt")));
        reopened.RestoreBundledStrategies();
        Assert.True(reopened.Presets.Count > 60);Assert.DoesNotContain(reopened.Presets, p => p.Id.StartsWith("generated.sol."));
        Assert.False(Directory.Exists(Path.Combine(data, "runtime")));
    }

    [Fact]
    public async Task InterruptedDeletionStaysEmptyAndCompletesBeforeExplicitRestore()
    {
        using var geo = new GeoDataCatalog(Path.Combine(_directory, "geo"));var data = Path.Combine(_directory, "zapret");
        await using var service = new ZapretService("not-used", data, geo, () => false);
        service.SaveArguments("community.combo.recommended", string.Join('\n', service.GetArguments("community.combo.recommended")));
        var path = Path.Combine(data, "generated-catalog.json");
        using (var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await Assert.ThrowsAsync<IOException>(() => service.ClearAllStrategiesAsync(default));
            Assert.Empty(service.Presets);Assert.Empty(new ZapretPresets(new CommunityZapret(data)).All);
        }
        service.RestoreBundledStrategies();
        Assert.False(File.Exists(path));Assert.DoesNotContain(service.Presets, p => p.Id.StartsWith("generated.sol."));Assert.True(service.Presets.Count > 60);
    }
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
}
