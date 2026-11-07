using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sol.Core.Diagnostics;

public static class DiagnosticRedactor
{
    private static readonly HashSet<string> SecretKeys = new(StringComparer.OrdinalIgnoreCase)
        { "secret", "password", "uuid", "auth", "authstr", "privatekey", "presharedkey", "token", "username", "url", "apikey", "accesstoken", "clientkey" };
    public static string[] SensitiveValues(JsonElement root)
    {
        var values = new HashSet<string>(StringComparer.Ordinal);
        void Visit(JsonElement node)
        {
            if (node.ValueKind == JsonValueKind.Object)
                foreach (var property in node.EnumerateObject())
                {
                    var key = property.Name.Replace("-", "").Replace("_", "");
                    if (SecretKeys.Contains(key) && property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() is { Length: > 0 } value) values.Add(value);
                    Visit(property.Value);
                }
            else if (node.ValueKind == JsonValueKind.Array) foreach (var item in node.EnumerateArray()) Visit(item);
        }
        Visit(root);return values.ToArray();
    }
    public static string Sanitize(string text, IEnumerable<string> secrets)
    {
        var timeout = TimeSpan.FromSeconds(1);
        text = Regex.Replace(text, "(?:https?|tg|ss|ssr|vmess|vless|trojan|hysteria2|hy2|tuic|socks5?)://[^\\s\"'<>]+", "[ссылка скрыта]", RegexOptions.IgnoreCase, timeout);
        text = Regex.Replace(text, @"\b(?:Bearer|Basic)\s+[A-Za-z0-9+/=_\-.]+", "[авторизация скрыта]", RegexOptions.IgnoreCase, timeout);
        text = Regex.Replace(text, "([\"']?\\b(?:secret|password|uuid|auth(?:-str)?|private[-_]?key|pre[-_]?shared[-_]?key|token|username|api[-_]?key|access[-_]?token)\\b[\"']?\\s*[:=]\\s*)(?:\"[^\"\\r\\n]*\"|'[^'\\r\\n]*'|[^\\s,;\\r\\n]+)", "$1[секрет скрыт]", RegexOptions.IgnoreCase, timeout);
        foreach (var secret in secrets.Where(value => !string.IsNullOrEmpty(value)).Distinct().OrderByDescending(value => value.Length))
        {
            text = text.Replace(secret, "[секрет скрыт]", StringComparison.OrdinalIgnoreCase);
            var encoded = Uri.EscapeDataString(secret);
            if (encoded != secret) text = text.Replace(encoded, "[секрет скрыт]", StringComparison.OrdinalIgnoreCase);
        }
        return text;
    }
}
