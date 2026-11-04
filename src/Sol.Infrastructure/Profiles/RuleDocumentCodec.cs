using System.Text;
using System.Text.RegularExpressions;
using Sol.Core.Routing;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Core;

namespace Sol.Infrastructure.Profiles;

public sealed class RuleDocumentCodec : IRuleDocumentCodec
{
    private const string Disabled = "__SOL_DISABLED__:";
    public IReadOnlyList<RouteRule> Parse(string text)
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
            foreach (var node in sequence.Children)
            {
                if (node is not YamlScalarNode { Value: { } value }) throw new InvalidOperationException("Каждое правило должно быть строкой TYPE,значение,действие.");
                var enabled = !value.StartsWith(Disabled, StringComparison.Ordinal);
                if (!enabled) value = value[Disabled.Length..];
                var parts = value.Split(',', StringSplitOptions.TrimEntries);
                if (parts.Length is < 3 or > 4 || (parts.Length == 4 && parts[3] != "no-resolve")) throw new InvalidOperationException("Ожидается TYPE,значение,действие.");
                var kind = parts[0].ToUpperInvariant() switch { "DOMAIN" => RouteKind.FullDomain, "DOMAIN-SUFFIX" => RouteKind.Domain,
                    "DOMAIN-KEYWORD" => RouteKind.Keyword, "IP-CIDR" or "IP-CIDR6" => RouteKind.Ip, "GEOSITE" => RouteKind.Geosite,
                    "GEOIP" => RouteKind.Geoip, "PROCESS-NAME" or "PROCESS-PATH" => RouteKind.Process, "CUSTOM-GEOSITE" => RouteKind.CustomSet,
                    _ => throw new InvalidOperationException("Неподдерживаемый тип условия.") };
                var action = parts[2].ToUpperInvariant() switch { "PROXY" => RouteAction.Proxy, "DIRECT" => RouteAction.Direct,
                    "ZAPRET" => RouteAction.Zapret, "AUTO" => RouteAction.Auto, "REJECT" or "BLOCK" => RouteAction.Reject,
                    _ => throw new InvalidOperationException("Неподдерживаемое действие правила.") };
                result.Add(new(Guid.NewGuid().ToString("N"), kind, RuleInput.NormalizeValue(kind, parts[1]), action, enabled));
            }
            (new RoutingState { Rules = result.ToArray() }).Validate();
            return result;
        }
        catch (YamlException error) { throw new InvalidOperationException($"Ошибка YAML около строки {error.Start.Line}: проверьте отступы и кавычки."); }
    }
    public string Export(IReadOnlyList<RouteRule> rules)
    {
        if (rules.Count == 0) return "rules: []\n";
        var result = new StringBuilder("rules:\n");
        foreach (var rule in rules)
        {
            var kind = rule.Kind switch { RouteKind.Domain => "DOMAIN-SUFFIX", RouteKind.FullDomain => "DOMAIN", RouteKind.Keyword => "DOMAIN-KEYWORD",
                RouteKind.Ip => rule.Value.Contains(':') ? "IP-CIDR6" : "IP-CIDR", RouteKind.Geosite => "GEOSITE", RouteKind.Geoip => "GEOIP",
                RouteKind.Process => rule.Value.Contains('/') ? "PROCESS-PATH" : "PROCESS-NAME", RouteKind.CustomSet => "CUSTOM-GEOSITE", _ => throw new InvalidOperationException("Неизвестный тип.") };
            var action = rule.Action switch { RouteAction.Proxy => "PROXY", RouteAction.Direct => "DIRECT", RouteAction.Zapret => "ZAPRET", RouteAction.Auto => "AUTO", _ => "REJECT" };
            var value = $"{kind},{rule.Value},{action}";
            // YAML quoting must round-trip colons, quotes, hashes and process names.
            var quoted = System.Text.Json.JsonSerializer.Serialize(value);
            result.Append("  ").Append(rule.Enabled ? "- " : "# - ").Append(quoted).Append('\n');
        }
        return result.ToString();
    }
}
