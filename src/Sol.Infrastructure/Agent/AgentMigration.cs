using System.Security.Cryptography;
using Sol.Infrastructure.Geo;
using Sol.Infrastructure.Zapret;

namespace Sol.Infrastructure.Agent;

internal static class AgentMigration
{
    public static async Task MigrateCatalogsAsync(AgentSession session, string directory, CancellationToken token = default)
    {
        var migration = LegacyCatalogMigration.Read(Path.Combine(directory, "zapret"));
        foreach (var catalog in migration.Catalogs)
            await session.CommandAsync(AgentOperation.MigrateCatalogs, new AgentCatalogMigration([catalog], null, migration.IncludeBundled, false), token).ConfigureAwait(false);
        if (migration.FlowsealCache is { } flowseal)
            await session.CommandAsync(AgentOperation.MigrateCatalogs, new AgentCatalogMigration([], flowseal, migration.IncludeBundled, false), token).ConfigureAwait(false);
        await session.CommandAsync(AgentOperation.MigrateCatalogs, new AgentCatalogMigration([], null, migration.IncludeBundled), token).ConfigureAwait(false);
    }
    public static async Task RunAsync(AgentSession session, string directory, CancellationToken token)
    {
        var marker = Path.Combine(directory, "agent-migration.v1");if (File.Exists(marker)) return;
        await MigrateCatalogsAsync(session, directory, token).ConfigureAwait(false);
        var geoDirectory = Path.Combine(directory, "geo");
        using var geo = new GeoDataCatalog(geoDirectory);
        foreach (var ip in new[] { false, true })
        {
            var remote = await session.Client.CallAsync<System.Text.Json.JsonElement>(AgentOperation.GeoCached, ip, token).ConfigureAwait(false);
            if (remote.ValueKind != System.Text.Json.JsonValueKind.Null || await geo.GetCachedTagsAsync(ip, token).ConfigureAwait(false) is null) continue;
            var path = Path.Combine(geoDirectory, ip ? "geoip.dat" : "geosite.dat");
            await using var file = File.OpenRead(path);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(file, token).ConfigureAwait(false));file.Position = 0;
            var bytes = new byte[1048576];int count;long offset = 0;
            while ((count = await file.ReadAsync(bytes, token).ConfigureAwait(false)) > 0)
            {
                await session.Client.CallAsync<bool>(AgentOperation.ImportGeoChunk, new AgentGeoChunk(ip, offset, file.Length, hash, bytes.AsSpan(0, count).ToArray()), token).ConfigureAwait(false);
                offset += count;
            }
        }
        File.WriteAllText(marker, "1");
    }
}
