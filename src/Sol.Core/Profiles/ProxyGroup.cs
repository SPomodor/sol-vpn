using System.Text.Json;
using Sol.Core.Routing;

namespace Sol.Core.Profiles;

public enum ProxyGroupKind { Select, UrlTest, Fallback, LoadBalance }
public sealed record ProxyGroup(string Id, string Name, ProxyGroupKind Kind, string[] Members,
    string? SubscriptionId = null, string? SelectedMemberId = null,
    string Url = "https://www.gstatic.com/generate_204", int IntervalSeconds = 300, int ToleranceMs = 50,
    string Strategy = "consistent-hashing", ProxyGroupKind? SourceKind = null)
{
    public string EngineName => "SOL-G-" + Id;
    public static void ValidateAll(IReadOnlyList<ProxyGroup> groups, IReadOnlyList<ProxyProfile> profiles)
    {
        if (groups.Count > 1000 || groups.Sum(g => (long)(g.Members?.Length ?? 0)) > 100000 || groups.Select(g => g.Id).Distinct().Count() != groups.Count) throw new InvalidDataException("Недопустимый список групп.");
        var map = groups.ToDictionary(g => g.Id);
        if (profiles.Any(p => map.ContainsKey(p.Id))) throw new InvalidDataException("Идентификаторы серверов и групп должны различаться.");
        var targets = profiles.Select(p => p.Id).Concat(map.Keys).Concat(["DIRECT", "REJECT"]).ToHashSet(StringComparer.Ordinal);
        foreach (var g in groups)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(g.Id, "^[A-Za-z0-9-]{1,160}$") || string.IsNullOrWhiteSpace(g.Name) || g.Name.Length > 128 || g.Name.Any(char.IsControl) ||
                !Enum.IsDefined(g.Kind) || (g.SourceKind is { } sourceKind && (!Enum.IsDefined(sourceKind) || g.SubscriptionId is null)) || g.Members is null || g.Members.Length is 0 or > 10000 || g.Members.Any(m => !targets.Contains(m)) ||
                g.Members.Distinct().Count() != g.Members.Length || (g.SelectedMemberId is not null && !g.Members.Contains(g.SelectedMemberId)) ||
                !Uri.TryCreate(g.Url, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https") || url.UserInfo.Length > 0 ||
                g.IntervalSeconds is < 10 or > 86400 || g.ToleranceMs is < 0 or > 10000 || g.Strategy is not ("consistent-hashing" or "round-robin" or "sticky-sessions"))
                throw new InvalidDataException("Недопустимые параметры или участники группы.");
        }
        var visited = new HashSet<string>();var visiting = new HashSet<string>();
        void Visit(string id)
        {
            if (visited.Contains(id)) return;
            if (!visiting.Add(id)) throw new InvalidDataException("Обнаружен цикл вложенных групп.");
            if (visiting.Count > 32) throw new InvalidDataException("Слишком глубокая вложенность групп.");
            foreach (var member in map[id].Members.Where(map.ContainsKey)) Visit(member);
            visiting.Remove(id);visited.Add(id);
        }
        foreach (var g in groups) Visit(g.Id);
    }
    public override string ToString() => $"ProxyGroup {{ Id = {Id}, Kind = {Kind}, Url = [redacted] }}";
}
public sealed record RuleProvider(string Id, string SubscriptionId, string Name, JsonElement Parameters)
{
    public string EngineName => "SOL-RP-" + Id;
    public override string ToString() => $"RuleProvider {{ Id = {Id}, Parameters = [redacted] }}";
    public void Validate()
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(Id, "^[A-Za-z0-9-]{1,160}$") || string.IsNullOrWhiteSpace(Name) || Name.Length > 128 || Name.Any(char.IsControl) || Parameters.ValueKind != JsonValueKind.Object ||
            Parameters.EnumerateObject().Any(p => p.Name is not ("type" or "behavior" or "format" or "url" or "interval" or "payload" or "proxy")))
            throw new InvalidDataException("Недопустимый источник правил.");
        string Field(string key) => Parameters.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
        if (Field("behavior") is not ("domain" or "ipcidr" or "classical") || Field("format") is not ("yaml" or "text" or "mrs")) throw new InvalidDataException("Недопустимый формат источника правил.");
        if (Field("proxy") is { Length: > 0 } fetch && !System.Text.RegularExpressions.Regex.IsMatch(fetch, "^(?:PROXY|DIRECT|SOL-[A-Za-z0-9-]{1,170})$"))
            throw new InvalidDataException("Недопустимый прокси источника правил.");
        if (Field("type") == "http")
        {
            if (!Uri.TryCreate(Field("url"), UriKind.Absolute, out var url) || url.Scheme != "https" || url.UserInfo.Length > 0)
                throw new InvalidDataException("Источник правил должен использовать HTTPS.");
        }
        else if (Field("type") != "inline" || !Parameters.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Array ||
            payload.GetArrayLength() > 50000 || payload.EnumerateArray().Any(p => p.ValueKind != JsonValueKind.String || p.GetString()!.Any(char.IsControl)))
            throw new InvalidDataException("Недопустимый payload источника правил.");
    }
}
public sealed record ImportedGroup(string Name, ProxyGroupKind Kind, string[] Members, string[] Use,
    bool IncludeAll = false, string? Filter = null, string? ExcludeFilter = null,
    string Url = "https://www.gstatic.com/generate_204", int IntervalSeconds = 300, int ToleranceMs = 50,
    string Strategy = "consistent-hashing", string? SelectedMember = null, bool IncludeAllProviders = false);
public sealed record ImportedRule(RouteKind Kind, string Value, string Target, bool NoResolve = false);
public sealed record ImportedProxyProvider(string Name, Uri Url);
public sealed record ImportedRuleProvider(string Name, JsonElement Parameters);
public sealed record ImportedConfiguration(IReadOnlyList<ImportedProxy> Proxies, IReadOnlyList<ImportedGroup> Groups,
    IReadOnlyList<ImportedRule> Rules, IReadOnlyList<ImportedProxyProvider>? ProxyProviders = null,
    IReadOnlyList<ImportedRuleProvider>? RuleProviders = null);
