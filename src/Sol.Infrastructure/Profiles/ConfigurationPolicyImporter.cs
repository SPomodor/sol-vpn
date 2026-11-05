using System.Text.Json;
using System.Text.Json.Nodes;
using Sol.Core.Profiles;
using Sol.Core.Routing;
using YamlDotNet.RepresentationModel;

namespace Sol.Infrastructure.Profiles;

public sealed partial class ProxyImporter
{
    public ImportedConfiguration ParseConfiguration(string content)
    {
        var root = ReadRoot(content);
        if (root is null) return new(Parse(content), [], []);
        if (root["proxy-groups"] is not null and not JsonArray || root["rules"] is not null and not JsonArray ||
            root["proxy-providers"] is not null and not JsonObject || root["rule-providers"] is not null and not JsonObject)
            throw new InvalidOperationException("Неверная структура групп, правил или источников конфигурации.");
        var providers = new List<ImportedProxyProvider>();
        if (root["proxy-providers"] is JsonObject proxyProviders)
            foreach (var entry in proxyProviders)
            {
                if (entry.Value is not JsonObject source || source["type"]?.ToString() != "http" ||
                    !Uri.TryCreate(source["url"]?.ToString(), UriKind.Absolute, out var url) || url.Scheme != "https" || url.UserInfo.Length > 0)
                    throw new InvalidOperationException("Источники серверов должны использовать HTTP-provider с HTTPS URL.");
                providers.Add(new(entry.Key, url));
            }
        if (providers.Count > 20) throw new InvalidOperationException("Слишком много источников серверов.");
        var proxies = root["proxies"] is JsonArray { Count: > 0 } ? Parse(content) : providers.Count > 0 ? [] : Parse(content);
        var groups = new List<ImportedGroup>();
        if (root["proxy-groups"] is JsonArray entries)
            foreach (var node in entries)
            {
                if (node is not JsonObject g) throw new InvalidOperationException("Недопустимая группа.");
                var name = g["name"]?.ToString() ?? throw new InvalidOperationException("Нет имени группы.");
                var kind = g["type"]?.ToString() switch { "select" => ProxyGroupKind.Select, "url-test" => ProxyGroupKind.UrlTest,
                    "fallback" => ProxyGroupKind.Fallback, "load-balance" => ProxyGroupKind.LoadBalance,
                    _ => throw new InvalidOperationException("Поддерживаются группы select, url-test, fallback и load-balance.") };
                static string[] Strings(JsonNode? value) => value is JsonArray a ? a.Select(n => n?.ToString() ?? "").ToArray() : [];
                static int Number(JsonObject value, string key, int fallback) => int.TryParse(value[key]?.ToString(), out var number) ? number : fallback;
                groups.Add(new(name, kind, Strings(g["proxies"]), Strings(g["use"]),
                    g["include-all"]?.ToString() == "true" || g["include-all-proxies"]?.ToString() == "true",
                    g["filter"]?.ToString(), g["exclude-filter"]?.ToString(), g["url"]?.ToString() ?? "https://www.gstatic.com/generate_204",
                    Number(g, "interval", 300) is 0 ? 300 : Number(g, "interval", 300), Number(g, "tolerance", 50),
                    g["strategy"]?.ToString() ?? "consistent-hashing", g["default-selected"]?.ToString(),
                    g["include-all"]?.ToString() == "true" || g["include-all-providers"]?.ToString() == "true"));
            }
        if (groups.Count > 1000 || groups.Select(g => g.Name).Distinct().Count() != groups.Count) throw new InvalidOperationException("Повторяющиеся или слишком многочисленные группы.");
        var rules = root["rules"] is JsonArray sequence ? sequence.Select(node => ParsePolicyRule(node?.ToString() ?? "")).ToArray() : [];
        if (rules.Length > 10000) throw new InvalidOperationException("Слишком много правил подписки.");
        var ruleProviders = new List<ImportedRuleProvider>();
        if (root["rule-providers"] is JsonObject sources)
            foreach (var pair in sources)
            {
                if (pair.Value is not JsonObject p) throw new InvalidOperationException("Недопустимый источник правил.");
                var type = p["type"]?.ToString();var behavior = p["behavior"]?.ToString();var format = p["format"]?.ToString() ?? "yaml";
                if (type is not ("http" or "inline") || behavior is not ("domain" or "ipcidr" or "classical") || format is not ("yaml" or "text" or "mrs"))
                    throw new InvalidOperationException("Неподдерживаемый тип, behavior или format источника правил.");
                var safe = new JsonObject { ["type"] = type, ["behavior"] = behavior, ["format"] = format };
                if (type == "http")
                {
                    if (!Uri.TryCreate(p["url"]?.ToString(), UriKind.Absolute, out var url) || url.Scheme != "https" || url.UserInfo.Length > 0)
                        throw new InvalidOperationException("Источники правил должны использовать HTTPS.");
                    safe["url"] = url.AbsoluteUri;
                    if (p["proxy"] is { } proxy) safe["proxy"] = proxy.ToString();
                    safe["interval"] = int.TryParse(p["interval"]?.ToString(), out var interval) ? Math.Clamp(interval, 60, 86400) : 3600;
                }
                else if (p["payload"] is JsonArray payload && payload.Count <= 50000) safe["payload"] = payload.DeepClone();
                else throw new InvalidOperationException("Отсутствует payload встроенного источника правил.");
                ruleProviders.Add(new(pair.Key, JsonSerializer.SerializeToElement(safe)));
            }
        return new(proxies, groups, rules, providers, ruleProviders);
    }

    internal static ImportedRule ParsePolicyRule(string line)
    {
        var value = line.Trim();var noResolve = value.EndsWith(",no-resolve", StringComparison.OrdinalIgnoreCase);
        if (noResolve) value = value[..^11];
        var comma = value.LastIndexOf(',');
        if (comma < 0) throw new InvalidOperationException("Правило должно содержать условие и действие.");
        var condition = value[..comma];var target = value[(comma + 1)..].Trim();
        var split = condition.IndexOf(',');var type = (split < 0 ? condition : condition[..split]).Trim().ToUpperInvariant();
        var input = split < 0 ? condition : condition[(split + 1)..].Trim();
        var kind = type switch { "DOMAIN" => RouteKind.FullDomain, "DOMAIN-SUFFIX" => RouteKind.Domain, "DOMAIN-KEYWORD" => RouteKind.Keyword,
            "IP-CIDR" or "IP-CIDR6" => RouteKind.Ip, "GEOSITE" => RouteKind.Geosite, "GEOIP" => RouteKind.Geoip,
            "PROCESS-NAME" or "PROCESS-PATH" => RouteKind.Process, "CUSTOM-GEOSITE" => RouteKind.CustomSet, _ => RouteKind.Native };
        if (kind == RouteKind.Native) input = type + (split < 0 ? "" : condition[split..]);
        if (target.Length == 0 || target.Any(char.IsControl)) throw new InvalidOperationException("Пустое действие правила.");
        return new(kind, RuleInput.NormalizeValue(kind, input), target, noResolve);
    }

    private static JsonObject? ReadRoot(string content)
    {
        if (content.Length > MaxCharacters) throw new InvalidOperationException("Конфигурация превышает 5 МБ.");
        var text = NormalizeInput(content);
        if (!text.Contains("://") && !text.StartsWith('{') && !text.Contains("proxies:"))
            try { text = DecodeBase64(text); } catch (Exception e) when (e is FormatException or System.Text.DecoderFallbackException) { }
        if (text.StartsWith('{')) return JsonNode.Parse(text, documentOptions: new() { MaxDepth = 32 }) as JsonObject;
        if (text.StartsWith('[') || IsUriLine(text.Split('\n').FirstOrDefault(line => !string.IsNullOrWhiteSpace(line) && !line.TrimStart().StartsWith('#')))) return null;
        var yaml = new YamlStream();yaml.Load(new StringReader(text));var budget = 100000;
        if (yaml.Documents.Count != 1) throw new InvalidOperationException("Ожидается одна конфигурация.");
        return ConvertYaml(yaml.Documents[0].RootNode, 0, ref budget) as JsonObject;
    }
}
