using Sol.Core.Profiles;

namespace Sol.Infrastructure.Profiles;

// Names are for the editable SOL document. Engine configurations continue to use stable IDs.
internal sealed class RuleTargetNames
{
    public Dictionary<string, string> ById { get; } = [];
    public Dictionary<string, string> ByName { get; } = new(StringComparer.Ordinal);
    public RuleTargetNames(IReadOnlyList<ProxyGroup> groups, IReadOnlyList<ProxyProfile> profiles, IReadOnlyList<Subscription> subscriptions)
    {
        var entries = groups.Select(g => (g.Id, g.Name, g.SubscriptionId, Kind: "группа"))
            .Concat(profiles.Select(p => (p.Id, p.Name, SubscriptionId: (string?)p.SubscriptionId, Kind: "сервер"))).ToArray();
        var counts = entries.GroupBy(e => e.Name).ToDictionary(g => g.Key, g => g.Count());
        foreach (var entry in entries)
        {
            static string Clean(string value) => string.Concat(value.Select(c => char.IsControl(c) ? ' ' : c)).Replace(',', '，').Trim();
            var name = Clean(entry.Name);
            var reserved = name.ToUpperInvariant() is "DIRECT" or "ZAPRET" or "AUTO" or "REJECT" or "BLOCK" or "GLOBAL" or "PASS" or "COMPATIBLE" or "REJECT-DROP" or "SOL-DEFAULT-PROXY" ||
                name.StartsWith("GROUP:", StringComparison.OrdinalIgnoreCase) || entry.Kind == "сервер" && name.Equals("PROXY", StringComparison.OrdinalIgnoreCase);
            if (counts[entry.Name] > 1 || reserved || name.EndsWith("+ZAPRET", StringComparison.OrdinalIgnoreCase))
            {
                var source = subscriptions.FirstOrDefault(s => s.Id == entry.SubscriptionId)?.Name;
                name += " [" + (source is null ? entry.Kind : Clean(source) + " · " + entry.Kind) + "]";
            }
            var candidate = name;var number = 2;
            while (ByName.ContainsKey(candidate)) candidate = name + " [" + number++ + "]";
            ById[entry.Id] = candidate;ByName[candidate] = entry.Id;
        }
    }
}
