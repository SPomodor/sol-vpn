using System.Text.Json.Nodes;
using Sol.Core.Profiles;
using Sol.Core.Routing;

namespace Sol.Infrastructure.Mihomo;

public sealed record MihomoConfigurationOptions(int ControllerPort, int MixedPort, string Secret,
    bool Tun = false, bool Global = false, bool PreferVpn = true, bool ZapretRunning = false)
{
    public override string ToString() => $"MihomoConfigurationOptions {{ ControllerPort = {ControllerPort}, MixedPort = {MixedPort}, Secret = [redacted] }}";
}

public static class MihomoConfiguration
{
    public static string Compose(IReadOnlyList<ProxyProfile> profiles, string selectedId, MihomoConfigurationOptions options,
        IReadOnlyList<RouteRule>? rules = null, IReadOnlyList<DomainSet>? sets = null,
        IReadOnlyList<ProxyGroup>? groups = null, string? selectedGroupId = null, IReadOnlyList<RuleProvider>? ruleProviders = null)
    {
        if (profiles.Count == 0 || !profiles.Any(p => p.Id == selectedId)) throw new InvalidOperationException("Выберите существующий сервер.");
        if (options.ControllerPort is < 1 or > 65535 || options.MixedPort is < 1 or > 65535 ||
            options.ControllerPort == options.MixedPort || options.Secret.Length < 32 || options.Secret.Any(char.IsControl))
            throw new ArgumentException("Недопустимые порты или ключ ядра.");
        var proxies = new JsonArray();
        foreach (var profile in profiles)
        {
            var proxy = JsonNode.Parse(profile.Parameters.GetRawText())!.AsObject();
            // Older imports and some URI providers encode an absent optional short ID as "null".
            if (proxy["reality-opts"] is JsonObject reality &&
                (reality["short-id"] is null || string.Equals(reality["short-id"]?.ToString(), "null", StringComparison.OrdinalIgnoreCase)))
                reality["short-id"] = "";
            proxy["name"] = profile.EngineName;
            proxies.Add(proxy);
        }
        groups ??= [];ruleProviders ??= [];
        ProxyGroup.ValidateAll(groups, profiles);
        string Target(string id) => id is "DIRECT" or "REJECT" or "REJECT-DROP" or "PASS" or "COMPATIBLE" ? id :
            groups.FirstOrDefault(g => g.Id == id)?.EngineName ?? profiles.FirstOrDefault(p => p.Id == id)?.EngineName ??
            throw new InvalidOperationException("Правило или группа ссылается на удалённый сервер/группу.");
        var selectedTarget = Target(selectedGroupId ?? selectedId);
        var names = new[] { selectedTarget }.Concat(profiles.Select(p => p.EngineName)).Concat(groups.Select(g => g.EngineName)).Distinct().Select(n => (JsonNode?)JsonValue.Create(n)).ToArray();
        var groupNodes = new JsonArray(new JsonObject { ["name"] = "PROXY", ["type"] = "select", ["proxies"] = new JsonArray(names) });
        foreach (var group in groups)
        {
            var members = group.Kind == ProxyGroupKind.Select && group.SelectedMemberId is { } member
                ? new[] { member }.Concat(group.Members.Where(m => m != member)) : group.Members;
            var node = new JsonObject { ["name"] = group.EngineName,
                ["type"] = group.Kind switch { ProxyGroupKind.Select => "select", ProxyGroupKind.UrlTest => "url-test", ProxyGroupKind.Fallback => "fallback", _ => "load-balance" },
                ["proxies"] = new JsonArray(members.Select(m => (JsonNode?)JsonValue.Create(Target(m))).ToArray()) };
            if (group.Kind != ProxyGroupKind.Select)
            {
                node["url"] = group.Url;node["interval"] = group.IntervalSeconds;node["lazy"] = true;node["timeout"] = 5000;
                if (group.Kind == ProxyGroupKind.UrlTest) node["tolerance"] = group.ToleranceMs;
                if (group.Kind == ProxyGroupKind.LoadBalance) node["strategy"] = group.Strategy;
            }
            groupNodes.Add(node);
        }
        var providerNodes = new JsonObject();
        foreach (var provider in ruleProviders)
        {
            provider.Validate();
            var node = JsonNode.Parse(provider.Parameters.GetRawText())!.AsObject();
            if (node["type"]?.ToString() == "http")
            {
                node["path"] = "rule-providers/" + provider.Id + "." + node["format"];
                node["size-limit"] = 20 * 1024 * 1024;
            }
            providerNodes[provider.EngineName] = node;
        }
        var routeLines = new List<string>();
        if (!options.Global && rules is not null)
        {
            foreach (var rule in rules.Where(r => r.Enabled))
            {
                if (string.IsNullOrWhiteSpace(rule.Value) || (rule.Kind != RouteKind.Native && rule.Value.Contains(',')) || rule.Value.Any(char.IsControl))
                    throw new InvalidOperationException("Условие правила содержит недопустимые символы.");
                if (rule.Action == RouteAction.Zapret && rule.Kind is not (RouteKind.Domain or RouteKind.FullDomain or RouteKind.Geosite or RouteKind.CustomSet))
                    throw new InvalidOperationException("ZAPRET поддерживает только доменные условия.");
                var action = rule.Action switch
                {
                    RouteAction.Direct => "DIRECT",
                    RouteAction.Zapret => options.ZapretRunning ? "DIRECT" : "REJECT",
                    RouteAction.Reject => "REJECT",
                    RouteAction.Group => Target(rule.TargetId ?? throw new InvalidOperationException("Не задана целевая группа.")),
                    RouteAction.Auto when !options.PreferVpn && options.ZapretRunning && rule.Kind is (RouteKind.Domain or RouteKind.FullDomain or RouteKind.CustomSet or RouteKind.Geosite) => "DIRECT",
                    _ => "PROXY"
                };
                if (rule.Kind == RouteKind.Native)
                {
                    var condition = RuleInput.NormalizeValue(rule.Kind, rule.Value);
                    if (condition.StartsWith("RULE-SET,", StringComparison.Ordinal) && !providerNodes.ContainsKey(condition[9..]))
                        throw new InvalidOperationException("Не найден источник правил подписки.");
                    routeLines.Add(condition + "," + action + (rule.NoResolve ? ",no-resolve" : ""));
                }
                else if (rule.Kind == RouteKind.CustomSet)
                {
                    var set = sets?.FirstOrDefault(s => s.Name.Equals(rule.Value, StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidOperationException("Не найден пользовательский набор доменов.");
                    foreach (var domain in set.Domains)
                    {
                        if (string.IsNullOrWhiteSpace(domain) || domain.Contains(',') || domain.Any(char.IsControl)) throw new InvalidOperationException("Недопустимый домен в наборе.");
                        var full = domain.StartsWith("full:", StringComparison.OrdinalIgnoreCase);
                        var value = RuleInput.NormalizeValue(full ? RouteKind.FullDomain : RouteKind.Domain, domain);
                        routeLines.Add($"{(full ? "DOMAIN" : "DOMAIN-SUFFIX")},{value},{action}");
                    }
                }
                else
                {
                    var kind = rule.Kind switch { RouteKind.Domain => "DOMAIN-SUFFIX", RouteKind.FullDomain => "DOMAIN", RouteKind.Keyword => "DOMAIN-KEYWORD",
                        RouteKind.Ip => rule.Value.Contains(':') ? "IP-CIDR6" : "IP-CIDR", RouteKind.Geosite => "GEOSITE", RouteKind.Geoip => "GEOIP", RouteKind.Process => rule.Value.Contains('/') || rule.Value.Contains('\\') ? "PROCESS-PATH" : "PROCESS-NAME", _ => throw new InvalidOperationException("Неизвестный тип правила.") };
                    routeLines.Add($"{kind},{rule.Value},{action}" + (rule.Kind == RouteKind.Ip || rule.NoResolve ? ",no-resolve" : ""));
                }
            }
        }
        routeLines.Add(options.Global ? "MATCH,PROXY" : "MATCH,DIRECT");
        var root = new JsonObject
        {
            ["mixed-port"] = options.MixedPort, ["bind-address"] = "127.0.0.1", ["allow-lan"] = false,
            ["external-controller"] = $"127.0.0.1:{options.ControllerPort}", ["secret"] = options.Secret,
            // Global UI mode means one catch-all policy; rule mode preserves the ordered overrides.
            ["mode"] = "rule", ["log-level"] = "info", ["ipv6"] = false, ["find-process-mode"] = "strict",
            ["geodata-mode"] = true,
            ["sniffer"] = new JsonObject { ["enable"] = true, ["parse-pure-ip"] = true, ["force-dns-mapping"] = true,
                ["override-destination"] = false, ["sniff"] = new JsonObject {
                    ["HTTP"] = new JsonObject { ["ports"] = new JsonArray("80", "8080-8880") },
                    ["TLS"] = new JsonObject { ["ports"] = new JsonArray("443", "8443") },
                    ["QUIC"] = new JsonObject { ["ports"] = new JsonArray("443", "8443") } } },
            ["proxies"] = proxies,
            ["proxy-groups"] = groupNodes, ["rule-providers"] = providerNodes,
            ["rules"] = new JsonArray(routeLines.Select(line => (JsonNode?)JsonValue.Create(line)).ToArray()),
            ["profile"] = new JsonObject { ["store-selected"] = false, ["store-fake-ip"] = false },
            ["tun"] = new JsonObject { ["enable"] = options.Tun, ["stack"] = "gvisor", ["device"] = "SOL-TUN", ["mtu"] = 1500, ["auto-route"] = true,
                ["auto-detect-interface"] = true, ["strict-route"] = true, ["dns-hijack"] = new JsonArray("any:53", "tcp://any:53") },
            ["dns"] = new JsonObject { ["enable"] = true, ["ipv6"] = false, ["enhanced-mode"] = "fake-ip", ["fake-ip-range"] = "198.18.0.1/16",
                ["default-nameserver"] = new JsonArray("1.1.1.1", "9.9.9.9"),
                ["proxy-server-nameserver"] = new JsonArray("https://1.1.1.1/dns-query"),
                ["nameserver"] = new JsonArray("https://1.1.1.1/dns-query", "https://dns.google/dns-query") }
        };
        return root.ToJsonString();
    }
}
