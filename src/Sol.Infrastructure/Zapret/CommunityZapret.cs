using System.Text.Json;
using Sol.Infrastructure.Settings;
namespace Sol.Infrastructure.Zapret;

public sealed record CommunityProfile(string Id, string Name, string Source, string Description, string[] Arguments);
public sealed class CommunityZapret
{
    private readonly string dataDirectory;
    private readonly ProtectedJsonStore<CatalogVisibility> _visibility;
    private StoredDocument<CatalogVisibility> _visibilityState;
    private sealed record CatalogVisibility(bool IncludeBundled = true, bool ClearPending = false);
    public CommunityZapret(string dataDirectory)
    {
        this.dataDirectory = dataDirectory;
        _visibility = new(dataDirectory, "catalog-visibility", "SOL.zapret.catalog.v1", () => new(), _ => { });
        _visibilityState = _visibility.Load();
    }
    public bool IncludeBundled => _visibilityState.Value.IncludeBundled && !ClearPending;
    internal bool ClearPending => _visibilityState.Value.ClearPending;
    internal void BeginClear() => _visibilityState = _visibility.Save(new(false, true), _visibilityState.Revision);
    internal void CompleteClear() => _visibilityState = _visibility.Save(new(false, false), _visibilityState.Revision);
    internal void RestoreBundled() => _visibilityState = _visibility.Save(new(), _visibilityState.Revision);
    internal void ImportVisibility(bool includeBundled) => _visibilityState = _visibility.Save(new(includeBundled), _visibilityState.Revision);
    public string NoobPath => Path.Combine(dataDirectory, "community-catalog.json");
    public string AsterlikePath => Path.Combine(dataDirectory, "asterlike-catalog.json");
    public string GeneratedPath => Path.Combine(dataDirectory, "generated-catalog.json");
    public string FlowsealPath => Path.Combine(dataDirectory, "flowseal-catalog.json");
    public string FlowsealAssets => Path.Combine(dataDirectory, "flowseal-assets");
    public string HostListDirectory => Path.Combine(dataDirectory, "rule-hostlists");
    internal static readonly CommunityProfile[] EmbeddedProfiles = Load();
    private static readonly Lazy<CommunityProfile[]> SnapshotProfiles = new(LoadSnapshots);
    public IEnumerable<CommunityProfile> Profiles => ClearPending ? [] : (IncludeBundled ? EmbeddedProfiles : [])
        .Concat(FlowsealCatalog.Read(FlowsealPath, FlowsealAssets))
        .Concat(IncludeBundled ? SnapshotProfiles.Value : [])
        .Concat(OnlineZapretCatalog.Read(AsterlikePath).Profiles)
        .Concat(OnlineZapretCatalog.Read(NoobPath).Profiles)
        .Concat(OnlineZapretCatalog.Read(GeneratedPath).Profiles)
        .DistinctBy(p => p.Id);
    public CommunityProfile? Find(string id) => Profiles.FirstOrDefault(p => p.Id == id);
    private static CommunityProfile[] Load()
    {
        using var stream = typeof(CommunityZapret).Assembly.GetManifestResourceStream("Sol.Core.Community.profiles.json")!;
        using var flowseal = typeof(CommunityZapret).Assembly.GetManifestResourceStream("Sol.Core.Community.flowseal-profiles.json")!;
        return JsonSerializer.Deserialize<CommunityProfile[]>(stream, CatalogFormat.JsonOptions)!
            .Concat(JsonSerializer.Deserialize<CommunityProfile[]>(flowseal, CatalogFormat.JsonOptions)!).ToArray();
    }
    private static CommunityProfile[] LoadSnapshots()
    {
        var profiles = new List<CommunityProfile>();
        foreach (var source in new[] { "asterlike", "noob" })
        {
            using var stream = typeof(CommunityZapret).Assembly.GetManifestResourceStream($"Sol.Core.Community.{source}-snapshot.json")!;
            var snapshot = JsonSerializer.Deserialize<OnlineCatalogSnapshot>(stream, CatalogFormat.JsonOptions)
                ?? throw new InvalidDataException("Не удалось прочитать локальный снимок стратегий.");
            if (snapshot.Profiles.Any(p => !OnlineZapretCatalog.ValidProfile(p)))
                throw new InvalidDataException("Несовместимый локальный снимок стратегий.");
            profiles.AddRange(snapshot.Profiles);
        }
        return profiles.ToArray();
    }
    public IEnumerable<ZapretPreset> Presets => Profiles.Select(p => new ZapretPreset(p.Id, p.Name, p.Description, p.Source, p.Arguments.Any(a => a.Contains("tcp_ts"))));
    public bool Contains(string id) => Profiles.Any(p => p.Id == id);
    public string[] Build(string directory, ZapretOptions options, bool vpnConnected = false)
    {
        var profile = Profiles.Single(p => p.Id == options.PresetId);
        return BuildProfile(directory, options, profile, vpnConnected);
    }
    public string[] BuildImported(string directory, ZapretOptions options, CommunityProfile profile)
    {
        if (!OnlineZapretCatalog.ValidProfile(profile) || profile.Id != options.PresetId) throw new InvalidOperationException("Некорректный онлайн-пресет.");
        return BuildProfile(directory, options, profile);
    }
    private string[] BuildProfile(string directory, ZapretOptions options, CommunityProfile profile, bool vpnConnected = false)
    {
        string Expand(string argument)
        {
            var expanded = argument.Replace("{ROOT}", Path.GetFullPath(directory)).Replace("{FLOWSEAL}", Path.GetFullPath(FlowsealAssets));
            if (expanded.Contains('{') || expanded.Contains('%')) throw new InvalidOperationException("Неизвестная зависимость пользовательского пресета.");
            // All paths belong to bundled dependencies; imported profiles are validated on disk read.
            if (argument.Contains("{ROOT}"))
            {
                var file = expanded[(expanded.IndexOf(Path.GetFullPath(directory), StringComparison.Ordinal))..];
                if (!File.Exists(file)) throw new InvalidOperationException("Не найден файл пресета: " + Path.GetFileName(file));
            }
            if (argument.Contains("{FLOWSEAL}"))
            {
                var file = expanded[expanded.IndexOf(Path.GetFullPath(FlowsealAssets), StringComparison.Ordinal)..];
                if (!File.Exists(file)) throw new InvalidOperationException("Не найден файл Flowseal: " + Path.GetFileName(file));
            }
            return expanded;
        }
        var globals = profile.Arguments.Where(a => a.StartsWith("--wf-") || a.StartsWith("--lua-init=") || a.StartsWith("--blob=") || a.StartsWith("--lua-gc=") || a.StartsWith("--ctrack-") || a.StartsWith("--ipcache-")).ToArray();
        var result = new List<string>(globals.Select(Expand));
        var sections = new List<List<string>> { new() };
        foreach (var arg in profile.Arguments.Where(a => !globals.Contains(a))) { if (arg == "--new") sections.Add(new());else sections[^1].Add(arg); }
        var added = false;
        foreach (var section in sections)
        {
            var udp = section.Any(a => a.StartsWith("--filter-udp="));
            var voice = section.Any(a => a.StartsWith("--filter-l7=") && (a.Contains("discord") || a.Contains("stun")));
            if (udp && ((voice && !options.DiscordVoice) || (!voice && !options.Quic))) continue;
            if (section.Count == 0) continue;
            if (!profile.Id.StartsWith("community.flowseal.") && !profile.Id.StartsWith("online.flowseal.") && !udp && section.Any(a => a.StartsWith("--filter-tcp=")) && !section.Any(a => a.StartsWith("--hostlist=")))
                section.Add("--hostlist={ROOT}/sol-hosts.txt");
            if (added) result.Add("--new");added = true;
            result.AddRange(section.Select(Expand));
        }
        return ZapretScope.Apply(result, options, vpnConnected, HostListDirectory);
    }
}
