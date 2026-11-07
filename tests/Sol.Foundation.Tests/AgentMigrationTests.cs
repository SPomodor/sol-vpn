using System.Security.Cryptography;
using Sol.Infrastructure.Geo;
using Sol.Infrastructure.Zapret;

namespace Sol.Foundation.Tests;

public sealed class AgentMigrationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "SOL-migration-test-" + Guid.NewGuid().ToString("N"));
    [Fact]
    public async Task ChunkedGeoMigrationPreservesUsableCacheWithoutDownload()
    {
        using var geo = new GeoDataCatalog(_directory);
        byte[] data = [10, 4, 10, 2, (byte)'r', (byte)'u'];var hash = Convert.ToHexString(SHA256.HashData(data));
        await geo.ImportChunkAsync(false, 0, data.Length, hash, data[..3], default);
        Assert.Null(await geo.GetCachedTagsAsync(false, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => geo.ImportChunkAsync(false, 5, data.Length, hash, data[5..], default));
        await geo.ImportChunkAsync(false, 3, data.Length, hash, data[3..], default);
        Assert.Equal(new[] { "ru" }, await geo.GetCachedTagsAsync(false, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => geo.ImportChunkAsync(false, 0, data.Length, new string('0',64), data, default));
        Assert.Equal(new[] { "ru" }, await geo.GetCachedTagsAsync(false, default));
    }
    [Fact]
    public void CatalogMigrationRetainsValidatedLocalStrategyAndNeverCopiesExecutableInput()
    {
        var original = new CommunityZapret(_directory);
        var source = original.Profiles.First(profile => profile.Arguments.Contains("--lua-init=@{ROOT}/lua/zapret-lib.lua") && profile.Arguments.Contains("--lua-init=@{ROOT}/lua/zapret-antidpi.lua"));
        var edited = StrategyEdits.Create(source, string.Join('\n', source.Arguments));
        OnlineZapretCatalog.Save(new(DateTimeOffset.UtcNow, new string('0',40), [edited], OnlineZapretCatalog.GeneratedRepository), original.GeneratedPath);
        var migration = LegacyCatalogMigration.Read(_directory);
        var imported = Assert.Single(Assert.Single(migration.Catalogs).Profiles);
        Assert.Equal(edited.Id, imported.Id);Assert.True(OnlineZapretCatalog.ValidProfile(imported));
        Assert.Throws<InvalidOperationException>(() => StrategyEdits.Create(source, "--lua-init=@C:/evil.lua\n--lua-desync=anything"));
        Assert.True(File.Exists(original.GeneratedPath));
    }
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
}
