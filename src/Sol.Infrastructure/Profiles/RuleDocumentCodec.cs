using System.Text;
using System.Text.RegularExpressions;
using Sol.Core.Routing;
using Sol.Core.Profiles;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Core;

namespace Sol.Infrastructure.Profiles;

public sealed class RuleDocumentCodec(Func<IReadOnlyList<ProxyGroup>>? groups = null,
    Func<IReadOnlyList<ProxyProfile>>? profiles = null, Func<IReadOnlyList<Subscription>>? subscriptions = null) : IRuleDocumentCodec
{
    private const string Disabled = "__SOL_DISABLED__:";
    private RuleTargetNames TargetNames(string? source) => new(
        (groups?.Invoke() ?? []).Where(g => source is null || g.SubscriptionId == source).ToArray(),
        (profiles?.Invoke() ?? []).Where(p => source is null || p.SubscriptionId == source).ToArray(), subscriptions?.Invoke() ?? []);
    public IReadOnlyList<RouteRule> Parse(string text, string? subscriptionId = null)
    {
        if (text.Length > 512000) throw new InvalidOperationException("Документ правил превышает 512 КБ.");
        // Preserve the editor's existing disabled-rule notation as real sequence entries.
        try
        {
            var normalized = string.Join('\n', text.Split('\n').Select(line => Regex.Replace(line, @"^(\s*)#\s*-\s*(.+)$", match =>
            {
                var item = new YamlStream();
                item.Load(new StringReader("- " + match.Groups[2].Value));
                if (item.Documents[0].RootNode is not YamlSequenceNode { Children.Count: 1 } list || list.Children[0] is not YamlScalarNode { Value: { } value })
                    throw new InvalidOperationException("Некорректное отключённое правило.");
                return match.Groups[1].Value + "- " + System.Text.Json.JsonSerializer.Serialize(Disabled + value);
            })));
            var yaml = new YamlStream(); yaml.Load(new StringReader(normalized));
            if (yaml.Documents.Count != 1 || yaml.Documents[0].RootNode is not YamlMappingNode root || root.Children.Count != 1 ||
                root.Children.First().Key is not YamlScalarNode { Value: "rules" } || root.Children.First().Value is not YamlSequenceNode sequence)
                throw new InvalidOperationException("Ожидается документ rules со списком условий.");
            if (sequence.Children.Count > 10000) throw new InvalidOperationException("Слишком много правил.");
            var result = new List<RouteRule>();
            var names = TargetNames(subscriptionId);
            foreach (var node in sequence.Children)
            {
                if (node is not YamlScalarNode { Value: { } value }) throw new InvalidOperationException("Каждое правило должно быть строкой TYPE,значение,действие.");
                var enabled = !value.StartsWith(Disabled, StringComparison.Ordinal);
                if (!enabled) value = value[Disabled.Length..];
                var parsed = ProxyImporter.ParsePolicyRule(value);var target = parsed.Target;
                var useZapret = target.EndsWith("+ZAPRET", StringComparison.OrdinalIgnoreCase);
                if (useZapret) target = target[..^7];
                var targetId = names.ByName.GetValueOrDefault(target) ?? (target.StartsWith("GROUP:", StringComparison.Ordinal) ? target[6..] :
                    target is "REJECT-DROP" or "PASS" or "COMPATIBLE" ? target : null);
                if (subscriptionId is not null && targetId is not null && !names.ById.ContainsKey(targetId) && targetId is not ("REJECT-DROP" or "PASS" or "COMPATIBLE"))
                    throw new InvalidOperationException("Назначение правила отсутствует в выбранной подписке.");
                var action = targetId is not null ? RouteAction.Group : target.ToUpperInvariant() switch { "PROXY" or "SOL-DEFAULT-PROXY" => RouteAction.Proxy, "DIRECT" => RouteAction.Direct,
                    "ZAPRET" => RouteAction.Zapret, "AUTO" => RouteAction.Auto, "REJECT" or "BLOCK" => RouteAction.Reject,
                    _ => throw new InvalidOperationException("Неподдерживаемое действие правила.") };
                result.Add(new(Guid.NewGuid().ToString("N"), parsed.Kind, parsed.Value, action, enabled, TargetId: targetId, NoResolve: parsed.NoResolve, UseZapret: useZapret));
            }
            (new RoutingState { Rules = result.ToArray() }).Validate();
            return result;
        }
        catch (YamlException error) { throw new InvalidOperationException($"Ошибка YAML около строки {error.Start.Line}: проверьте отступы и кавычки."); }
    }
    public string Export(IReadOnlyList<RouteRule> rules, string? subscriptionId = null)
    {
        if (rules.Count == 0) return "rules: []\n";
        var result = new StringBuilder("rules:\n");
        var names = TargetNames(subscriptionId);
        foreach (var rule in rules)
        {
            var kind = rule.Kind switch { RouteKind.Domain => "DOMAIN-SUFFIX", RouteKind.FullDomain => "DOMAIN", RouteKind.Keyword => "DOMAIN-KEYWORD",
                RouteKind.Ip => rule.Value.Contains(':') ? "IP-CIDR6" : "IP-CIDR", RouteKind.Geosite => "GEOSITE", RouteKind.Geoip => "GEOIP",
                RouteKind.Process => rule.Value.Contains('/') ? "PROCESS-PATH" : "PROCESS-NAME", RouteKind.CustomSet => "CUSTOM-GEOSITE", RouteKind.Native => "", _ => throw new InvalidOperationException("Неизвестный тип.") };
            var action = rule.Action switch { RouteAction.Proxy => "PROXY", RouteAction.Direct => "DIRECT", RouteAction.Zapret => "ZAPRET", RouteAction.Auto => "AUTO", RouteAction.Group => "GROUP:" + rule.TargetId, _ => "REJECT" };
            if (rule.Action == RouteAction.Group && names.ById.TryGetValue(rule.TargetId ?? "", out var target)) action = target;
            if (subscriptionId is null && rule.Action == RouteAction.Proxy && names.ByName.ContainsKey("PROXY")) action = "SOL-DEFAULT-PROXY";
            if (rule.UseZapret) action += "+ZAPRET";
            var value = (rule.Kind == RouteKind.Native ? rule.Value : $"{kind},{rule.Value}") + "," + action + (rule.NoResolve ? ",no-resolve" : "");
            // Rules start with TYPE, so only mapping/comment markers and YAML line breaks need quoting.
            var scalar = Regex.IsMatch(value, @":(?:\s|$)|\s#|[\r\n\u0085\u2028\u2029]")
                ? System.Text.Json.JsonSerializer.Serialize(value, new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })
                : value;
            result.Append("  ").Append(rule.Enabled ? "- " : "# - ").Append(scalar).Append('\n');
        }
        return result.ToString();
    }
}
