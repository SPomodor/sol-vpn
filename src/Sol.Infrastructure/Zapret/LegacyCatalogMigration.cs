using Sol.Infrastructure.Agent;

namespace Sol.Infrastructure.Zapret;

public static class LegacyCatalogMigration
{
    public static AgentCatalogMigration Read(string directory)
    {
        var community = new CommunityZapret(directory);
        var catalogs = new[] { community.NoobPath, community.AsterlikePath, community.GeneratedPath }
            .Select(OnlineZapretCatalog.Read).Where(snapshot => snapshot.Profiles.Length > 0).ToArray();
        var flowseal = File.Exists(community.FlowsealPath) && new FileInfo(community.FlowsealPath).Length <= 6_000_000 ? File.ReadAllText(community.FlowsealPath) : null;
        return new(catalogs, flowseal, community.IncludeBundled);
    }
    internal static void Import(string directory, CommunityZapret community, AgentCatalogMigration migration)
    {
        var marker = Path.Combine(directory, "agent-migration.v1");if (File.Exists(marker)) return;
        if (migration.Catalogs.Length > 3 || migration.Catalogs.Select(c => c.Repository).Distinct().Count() != migration.Catalogs.Length) throw new InvalidDataException("Некорректные каталоги переноса.");
        foreach (var snapshot in migration.Catalogs)
        {
            var path = snapshot.Repository switch
            {
                OnlineZapretCatalog.Repository => community.NoobPath,
                OnlineZapretCatalog.AsterlikeRepository => community.AsterlikePath,
                OnlineZapretCatalog.GeneratedRepository => community.GeneratedPath,
                _ => throw new InvalidDataException("Неизвестный каталог переноса.")
            };
            // Preserve any newer entries already created in the service.
            var existing = OnlineZapretCatalog.Read(path);
            OnlineZapretCatalog.Save(snapshot with { Profiles = existing.Profiles.Concat(snapshot.Profiles).DistinctBy(p => p.Id).ToArray() }, path);
        }
        if (migration.FlowsealCache is { } flowseal && !File.Exists(community.FlowsealPath)) FlowsealCatalog.Import(flowseal, community.FlowsealPath, community.FlowsealAssets);
        if (migration.Complete) { community.ImportVisibility(migration.IncludeBundled);File.WriteAllText(marker, "1"); }
    }
}
