namespace Sol.Core.Routing;

public enum RouteKind { Domain, FullDomain, Keyword, Ip, Geosite, Geoip, Process, CustomSet, Native }
public enum RouteAction { Proxy, Direct, Zapret, Auto, Reject, Group }
public sealed record RouteRule(string Id, RouteKind Kind, string Value, RouteAction Action, bool Enabled = true,
    string? TargetId = null, string? SubscriptionId = null, bool Modified = false, bool NoResolve = false, bool UseZapret = false)
{
    // Auto remains readable for existing protected stores and YAML documents.
    [System.Text.Json.Serialization.JsonIgnore] public bool CombinesZapret => UseZapret || Action == RouteAction.Auto;
    [System.Text.Json.Serialization.JsonIgnore] public bool SupportsZapret => Kind is RouteKind.Domain or RouteKind.FullDomain or RouteKind.Geosite or RouteKind.CustomSet;
}
public sealed record DomainSet(string Name, string[] Domains);
public sealed record RoutingState
{
    public RouteRule[] Rules { get; init; } = [];
    public DomainSet[] DomainSets { get; init; } = [];
    public string[] IgnoredImportedRuleIds { get; init; } = [];
    public void Validate()
    {
        if (Rules is null || DomainSets is null || IgnoredImportedRuleIds is null || Rules.Length > 10000 || DomainSets.Length > 1000 || IgnoredImportedRuleIds.Length > 20000)
            throw new InvalidDataException("Недопустимое количество правил или наборов.");
        if (Rules.Any(rule => rule is null || string.IsNullOrWhiteSpace(rule.Id) || !Enum.IsDefined(rule.Kind) || !Enum.IsDefined(rule.Action) ||
            string.IsNullOrWhiteSpace(rule.Value) || rule.Value.Length > 2048 || (rule.Kind != RouteKind.Native && rule.Value.Contains(',')) || rule.Value.Any(char.IsControl) ||
            (rule.Action == RouteAction.Group && string.IsNullOrWhiteSpace(rule.TargetId))))
            throw new InvalidDataException("Правило содержит недопустимое условие.");
        if (Rules.Select(r => r.Id).Distinct().Count() != Rules.Length) throw new InvalidDataException("Повторяющиеся идентификаторы правил.");
        foreach (var rule in Rules.Where(r => r.Kind == RouteKind.Native)) RuleInput.NormalizeValue(rule.Kind, rule.Value);
        if (Rules.Any(r => r.UseZapret && r.Action is not (RouteAction.Proxy or RouteAction.Group or RouteAction.Auto)))
            throw new InvalidDataException("Совместная работа с zapret доступна для прокси, группы или сервера.");
        if (Rules.Any(r => r.Action == RouteAction.Zapret && r.Kind is not (RouteKind.Domain or RouteKind.FullDomain or RouteKind.Geosite or RouteKind.CustomSet)))
            throw new InvalidDataException("ZAPRET поддерживает только доменные условия.");
        if (DomainSets.Any(set => set is null || string.IsNullOrWhiteSpace(set.Name) || set.Name.Length > 80 || set.Name.Any(char.IsControl) || set.Domains is null || set.Domains.Length > 50000 ||
            set.Domains.Any(domain => string.IsNullOrWhiteSpace(domain) || domain.Any(char.IsControl) || domain.Contains(','))))
            throw new InvalidDataException("Недопустимый набор доменов.");
        if (DomainSets.Select(s => s.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != DomainSets.Length)
            throw new InvalidDataException("Повторяющиеся имена наборов.");
    }
}
public sealed record RoutingSnapshot(Guid Revision, RoutingState Value);
public interface IRoutingStore
{
    RoutingSnapshot Load();
    RoutingSnapshot Save(RoutingState value, Guid expectedRevision);
}
public interface IRuleDocumentCodec
{
    IReadOnlyList<RouteRule> Parse(string text, string? subscriptionId = null);
    string Export(IReadOnlyList<RouteRule> rules, string? subscriptionId = null);
}
