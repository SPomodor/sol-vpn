using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace Sol.Core.Routing;

// Adapted from original SOL RuleValues: normalized typed values, without engine-specific prefixes.
public static class RuleInput
{
    public static string NormalizeValue(RouteKind kind, string input)
    {
        var value = input.Trim();
        if (kind == RouteKind.Native)
        {
            var allowed = new[] { "MATCH", "RULE-SET", "DOMAIN-REGEX", "IP-ASN", "SRC-IP-CIDR", "SRC-IP-CIDR6", "SRC-GEOIP", "SRC-IP-ASN", "DST-PORT", "SRC-PORT", "IN-PORT", "IN-TYPE", "IN-NAME", "IN-USER", "NETWORK", "UID", "DSCP", "PROCESS-NAME-REGEX", "PROCESS-PATH-REGEX", "AND", "OR", "NOT" };
            if (value.Length is 0 or > 2048 || value.Any(char.IsControl) || !allowed.Contains(value.Split(',')[0]))
                throw new InvalidOperationException("Неподдерживаемое условие mihomo.");
            return value;
        }
        if (value.Length is 0 or > 2048 || value.Any(char.IsControl) || value.Contains(',')) throw new InvalidOperationException("Недопустимое условие правила.");
        if (kind is RouteKind.Domain or RouteKind.FullDomain)
        {
            var prefix = kind == RouteKind.FullDomain ? "full:" : "domain:";
            if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) value = value[prefix.Length..];
            if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https") value = uri.IdnHost;
            if (kind == RouteKind.Domain && value.StartsWith("*.")) value = value[2..];
            try { value = new IdnMapping().GetAscii(value.TrimEnd('.')).ToLowerInvariant(); }
            catch (ArgumentException) { throw new InvalidOperationException("Некорректный домен."); }
            if (IPAddress.TryParse(value, out _) || value.Length > 253 || value.Split('.').Any(label => !Regex.IsMatch(label, "^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$")))
                throw new InvalidOperationException("Введите домен; для IP выберите условие IP / CIDR.");
            return value;
        }
        if (kind == RouteKind.Ip)
        {
            var parts = value.Split('/');
            if (parts.Length > 2 || !IPAddress.TryParse(parts[0], out var address)) throw new InvalidOperationException("Некорректный IP / CIDR.");
            var maximum = address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128;
            var bits = maximum;
            if (parts.Length == 2 && (!int.TryParse(parts[1], out bits) || bits < 0 || bits > maximum)) throw new InvalidOperationException("Некорректная маска CIDR.");
            return address + "/" + bits;
        }
        if (kind == RouteKind.Process)
        {
            value = value.Trim('"').Replace('\\', '/');
            if (value.IndexOfAny(['*', '?', '"', '<', '>', '|']) >= 0 || (value.Contains('/') && !Regex.IsMatch(value, "^[a-zA-Z]:/")))
                throw new InvalidOperationException("Введите имя процесса или абсолютный путь Windows.");
            return value;
        }
        if (kind is RouteKind.Geosite or RouteKind.Geoip)
        {
            value = value.ToLowerInvariant();
            if (!Regex.IsMatch(value, "^[a-z0-9][a-z0-9_-]*(?:@[a-z0-9_!-]+)?$") || (kind == RouteKind.Geoip && value.Contains('@')))
                throw new InvalidOperationException("Некорректное имя GEOSITE/GEOIP.");
        }
        return kind == RouteKind.Keyword ? value.ToLowerInvariant() : value;
    }
    public static string NormalizeSetDomain(string input)
    {
        var full = input.Trim().StartsWith("full:", StringComparison.OrdinalIgnoreCase);
        return (full ? "full:" : "domain:") + NormalizeValue(full ? RouteKind.FullDomain : RouteKind.Domain, input);
    }
}
public interface IDomainDiscovery { Task<string[]> FindAsync(string root, CancellationToken cancellationToken); }
