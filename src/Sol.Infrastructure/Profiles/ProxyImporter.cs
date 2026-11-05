using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Sol.Core.Profiles;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Sol.Infrastructure.Profiles;

public sealed partial class ProxyImporter : IProxyImporter
{
    private const int MaxCharacters = 5 * 1024 * 1024;
    private static readonly HashSet<string> Types = ["vless", "vmess", "ss", "ssr", "trojan", "http", "socks5", "hysteria", "hysteria2", "tuic", "wireguard", "anytls", "snell", "mieru"];
    private static readonly HashSet<string> Fields = ("type server port uuid password cipher alterId security udp tls servername sni skip-cert-verify client-fingerprint fingerprint alpn flow packet-encoding encryption network ws-opts http-opts h2-opts grpc-opts reality-opts smux udp-over-tcp udp-over-tcp-version username auth auth-str obfs obfs-password up down ports mport recv-window-conn recv-window disable-mtu-discovery reduce-rtt fast-open congestion-controller udp-relay-mode heartbeat-interval request-timeout disable-sni ip ipv6 private-key public-key preshared-key remote-dns-resolve dns mtu reserved allowed-ips protocol protocol-param obfs-param version psk transport token keep-alive persistent-keepalive amnezia-wg-option").Split(' ').ToHashSet(StringComparer.Ordinal);

    public IReadOnlyList<ImportedProxy> Parse(string content)
    {
        if (string.IsNullOrWhiteSpace(content) || content.Length > MaxCharacters) throw new InvalidOperationException("Пустая или слишком большая конфигурация.");
        var text = NormalizeInput(content);
        if (!text.Contains("://") && !text.StartsWith('{') && !text.Contains("proxies:"))
        {
            try { text = DecodeBase64(text); }
            catch (Exception error) when (error is FormatException or DecoderFallbackException) { }
        }
        try
        {
            IReadOnlyList<JsonObject> proxies;
            if (text.StartsWith('{') || text.StartsWith('['))
            {
                var root = JsonNode.Parse(text, documentOptions: new() { MaxDepth = 32 });
                var nodes = root is JsonArray array ? array : root?["proxies"] as JsonArray;
                if (nodes is null) throw new InvalidOperationException("Нужен конфиг mihomo/Clash с proxies. Форматы Xray и sing-box напрямую не выполняются.");
                proxies = nodes.Select(node => node as JsonObject ?? throw new InvalidOperationException("Некорректный сервер.")).ToArray();
            }
            else if (IsUriLine(text.Split('\n').FirstOrDefault(line => !string.IsNullOrWhiteSpace(line) && !line.TrimStart().StartsWith('#'))))
                proxies = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(ParseUri).ToArray();
            else
            {
                var yaml = new YamlStream();
                yaml.Load(new StringReader(text));
                if (yaml.Documents.Count != 1 || yaml.Documents[0].RootNode is not YamlMappingNode mapping)
                    throw new InvalidOperationException("Нужна одна YAML-конфигурация mihomo.");
                var entries = mapping.Children.FirstOrDefault(pair => pair.Key is YamlScalarNode { Value: "proxies" }).Value as YamlSequenceNode;
                if (entries is null) throw new InvalidOperationException("В конфигурации отсутствует список proxies.");
                var budget = 100000;
                proxies = entries.Children.Select(node => ConvertYaml(node, 0, ref budget) as JsonObject ?? throw new InvalidOperationException("Некорректный сервер.")).ToArray();
            }
            if (proxies.Count is < 1 or > 10000) throw new InvalidOperationException("Количество серверов должно быть от 1 до 10000.");
            return proxies.Select(Normalize).ToArray();
        }
        catch (Exception error) when (error is JsonException or YamlException or FormatException or UriFormatException or InvalidCastException or ArgumentException or DecoderFallbackException)
        { throw new InvalidOperationException("Не удалось разобрать конфигурацию. Проверьте формат и поддерживаемые протоколы."); }
    }

    private static string NormalizeInput(string content) => content.Trim().TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n');
    private static bool IsUriLine(string? line)
    {
        if (line is null) return false;
        var value = line.Trim();var separator = value.IndexOf("://", StringComparison.Ordinal);
        return separator > 0 && char.IsAsciiLetter(value[0]) && value[..separator].All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.');
    }
    private static ImportedProxy Normalize(JsonObject input)
    {
        var name = input["name"]?.ToString() ?? input["server"]?.ToString() ?? "Сервер";
        name = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (name.Length == 0) name = "Сервер";
        var type = input["type"]?.ToString().ToLowerInvariant();
        if (type is null || !Types.Contains(type)) throw new InvalidOperationException("Конфигурация содержит неподдерживаемый протокол.");
        var peers = type == "wireguard" ? input["peers"] as JsonArray : null;
        if (type == "wireguard" && input["peers"] is not null && peers is null) throw new InvalidOperationException("WireGuard peers должен быть списком.");
        if (peers is null && (string.IsNullOrWhiteSpace(input["server"]?.ToString()) || !int.TryParse(input["port"]?.ToString(), out var endpointPort) || endpointPort is < 1 or > 65535))
            throw new InvalidOperationException("У сервера отсутствует адрес или корректный порт.");
        var safe = new JsonObject();
        foreach (var pair in input.Where(pair => Fields.Contains(pair.Key))) safe[pair.Key] = pair.Value?.DeepClone();
        safe["type"] = type;
        if (peers is null) safe["port"] = int.Parse(input["port"]!.ToString(), CultureInfo.InvariantCulture);
        if (type == "wireguard")
        {
            if (input["pre-shared-key"] is { } shared) safe["pre-shared-key"] = shared.DeepClone();
            else if (safe["preshared-key"] is { } legacy) safe["pre-shared-key"] = legacy.DeepClone();
            safe.Remove("preshared-key");
            if (input["ip-stack"] is { } stack) safe["ip-stack"] = stack.DeepClone();
            if (peers is not null)
            {
                if (peers.Count is 0 or > 256) throw new InvalidOperationException("WireGuard должен содержать от 1 до 256 peers.");
                var result = new JsonArray();
                foreach (var node in peers)
                {
                    if (node is not JsonObject peer || string.IsNullOrWhiteSpace(peer["server"]?.ToString()) ||
                        !int.TryParse(peer["port"]?.ToString(), out var peerPort) || peerPort is < 1 or > 65535)
                        throw new InvalidOperationException("У WireGuard peer отсутствует адрес или корректный порт.");
                    var clean = new JsonObject();
                    foreach (var key in new[] { "server", "public-key", "pre-shared-key", "allowed-ips", "reserved" })
                        if (peer[key] is { } value) clean[key] = value.DeepClone();
                    clean["port"] = peerPort;result.Add(clean);
                }
                safe["peers"] = result;
            }
        }
        return new(name[..Math.Min(256, name.Length)], JsonSerializer.SerializeToElement(safe));
    }

    private static JsonNode? ConvertYaml(YamlNode node, int depth, ref int budget)
    {
        if (depth > 24 || --budget < 0) throw new InvalidOperationException("Слишком сложная YAML-конфигурация.");
        if (node is YamlMappingNode mapping)
        {
            var result = new JsonObject();
            foreach (var pair in mapping.Children)
            {
                if (pair.Key.ToString() == "<<") continue;
                if (pair.Key is not YamlScalarNode { Value: { } key } || result.ContainsKey(key)) throw new InvalidOperationException("Повторяющийся или недопустимый ключ YAML.");
                // Identifiers and credentials are text, even when their YAML spelling is numeric.
                result[key] = pair.Value is YamlScalarNode textScalar && key is
                    ("short-id" or "uuid" or "password" or "username" or "public-key" or "private-key" or "preshared-key" or "pre-shared-key" or "token")
                    ? JsonValue.Create(key == "short-id" && textScalar.Value is (null or "null" or "~") ? "" : textScalar.Value)
                    : ConvertYaml(pair.Value, depth + 1, ref budget);
            }
            foreach (var pair in mapping.Children.Where(p => p.Key.ToString() == "<<"))
            {
                var sources = pair.Value is YamlSequenceNode merged ? merged.Children.ToArray() : [pair.Value];
                foreach (var source in sources)
                {
                    if (ConvertYaml(source, depth + 1, ref budget) is not JsonObject inherited) throw new InvalidOperationException("YAML merge должен ссылаться на объект.");
                    foreach (var field in inherited)
                        if (!result.ContainsKey(field.Key)) result[field.Key] = field.Value?.DeepClone();
                }
            }
            return result;
        }
        if (node is YamlSequenceNode sequence)
        {
            var result = new JsonArray();
            foreach (var item in sequence.Children) result.Add(ConvertYaml(item, depth + 1, ref budget));
            return result;
        }
        if (node is YamlScalarNode scalar)
        {
            var value = scalar.Value ?? "";
            if (scalar.Style is ScalarStyle.SingleQuoted or ScalarStyle.DoubleQuoted) return JsonValue.Create(value);
            if (bool.TryParse(value, out var flag)) return JsonValue.Create(flag);
            if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer)) return JsonValue.Create(integer);
            return JsonValue.Create(value);
        }
        throw new InvalidOperationException("Неподдерживаемая структура YAML.");
    }

    private static JsonObject ParseUri(string line)
    {
        if (line.StartsWith("vmess://", StringComparison.OrdinalIgnoreCase)) return ParseVmess(DecodeBase64(line[8..]));
        if (line.StartsWith("ss://", StringComparison.OrdinalIgnoreCase) && !line.Split('#')[0].Contains('@'))
        {
            var parts = line[5..].Split('#', 2);
            line = "ss://" + DecodeBase64(parts[0]) + (parts.Length == 2 ? "#" + parts[1] : "");
        }
        var uri = new Uri(line);
        var query = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(part => part.Split('=', 2))
            .GroupBy(p => Uri.UnescapeDataString(p[0]), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last().Length == 2 ? Uri.UnescapeDataString(g.Last()[1]) : "", StringComparer.OrdinalIgnoreCase);
        string Q(string key, string fallback = "") => query.GetValueOrDefault(key, fallback);
        var kind = uri.Scheme.ToLowerInvariant();
        if (kind == "hy2") kind = "hysteria2";
        if (kind is "https" or "socks") kind = kind == "https" ? "http" : "socks5";
        var result = new JsonObject { ["type"] = kind, ["name"] = Uri.UnescapeDataString(uri.Fragment.TrimStart('#')),
            ["server"] = uri.IdnHost, ["port"] = uri.Port > 0 ? uri.Port : 443 };
        var credentials = Uri.UnescapeDataString(uri.UserInfo);
        if (kind == "ss")
        {
            if (!credentials.Contains(':')) credentials = DecodeBase64(credentials);
            var parts = credentials.Split(':', 2);
            if (parts.Length != 2 || Q("plugin").Length > 0) throw new InvalidOperationException("SIP003-плагины в URI пока не поддерживаются; импортируйте YAML mihomo.");
            result["cipher"] = parts[0]; result["password"] = parts[1];
        }
        else if (kind == "vless")
        {
            if (!Guid.TryParse(credentials, out _)) throw new InvalidOperationException("Некорректный UUID VLESS.");
            result["uuid"] = credentials;
            if (Q("flow").Length > 0) result["flow"] = Q("flow");
            if (Q("encryption") is { Length: > 0 } encryption && encryption != "none") result["encryption"] = encryption;
        }
        else if (kind == "tuic")
        {
            var parts = credentials.Split(':', 2);
            if (parts.Length != 2) throw new InvalidOperationException("Некорректный URI TUIC.");
            result["uuid"] = parts[0]; result["password"] = parts[1];
            result["congestion-controller"] = Q("congestion_control", "cubic");
        }
        else if (kind is "trojan" or "hysteria2" or "anytls") result["password"] = credentials;
        else if (kind is "http" or "socks5")
        {
            var parts = credentials.Split(':', 2);
            if (parts[0].Length > 0) result["username"] = parts[0];
            if (parts.Length == 2) result["password"] = parts[1];
        }
        else throw new InvalidOperationException("Неподдерживаемая схема URI; импортируйте YAML mihomo.");
        var tls = Q("security") is "tls" or "reality" || kind is "trojan" or "hysteria2" or "tuic" or "anytls" || uri.Scheme == "https";
        result["tls"] = tls;
        result["udp"] = true;
        if (Q("sni", Q("peer")).Length > 0) result["servername"] = Q("sni", Q("peer"));
        if (kind == "hysteria2" && Q("sni").Length > 0) result["sni"] = Q("sni");
        if (Q("fp").Length > 0) result["client-fingerprint"] = Q("fp");
        if (Q("alpn").Length > 0) result["alpn"] = new JsonArray(Q("alpn").Split(',').Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
        result["skip-cert-verify"] = Q("allowInsecure", Q("insecure")) is "1" or "true";
        if (Q("security") == "reality")
        {
            result["reality-opts"] = new JsonObject { ["public-key"] = Q("pbk"), ["short-id"] = Q("sid") == "null" ? "" : Q("sid") };
            result["client-fingerprint"] = Q("fp", "chrome");
        }
        if (kind == "hysteria2" && Q("obfs").Length > 0)
        { result["obfs"] = Q("obfs"); result["obfs-password"] = Q("obfs-password"); }
        ApplyTransport(result, Q("type", "tcp"), Q("host"), Q("path", "/"), Q("serviceName"));
        return result;
    }

    private static JsonObject ParseVmess(string json)
    {
        var input = JsonNode.Parse(json) as JsonObject ?? throw new InvalidOperationException("Некорректный VMess.");
        string V(string key, string fallback = "") => input[key]?.ToString() ?? fallback;
        var result = new JsonObject { ["type"] = "vmess", ["name"] = V("ps"), ["server"] = V("add"),
            ["port"] = int.Parse(V("port")), ["uuid"] = V("id"), ["alterId"] = int.Parse(V("aid", "0")),
            ["cipher"] = V("scy", "auto"), ["tls"] = V("tls") == "tls", ["udp"] = true };
        if (V("sni").Length > 0) result["servername"] = V("sni");
        ApplyTransport(result, V("net", "tcp"), V("host"), V("path", "/"), V("path"));
        return result;
    }
    private static void ApplyTransport(JsonObject proxy, string network, string host, string path, string service)
    {
        if (network == "tcp" || string.IsNullOrEmpty(network)) return;
        if (network is not ("ws" or "grpc" or "h2" or "http")) throw new InvalidOperationException("Транспорт URI не поддерживается этим импортом mihomo.");
        proxy["network"] = network;
        if (network == "ws") proxy["ws-opts"] = new JsonObject { ["path"] = path, ["headers"] = new JsonObject { ["Host"] = host } };
        if (network == "grpc") proxy["grpc-opts"] = new JsonObject { ["grpc-service-name"] = service };
        if (network is "h2" or "http") proxy[network == "h2" ? "h2-opts" : "http-opts"] = new JsonObject
            { ["path"] = network == "h2" ? JsonValue.Create(path) : new JsonArray(path), ["host"] = new JsonArray(host) };
    }
    private static string DecodeBase64(string input)
    {
        var value = new string(input.Where(c => !char.IsWhiteSpace(c)).ToArray()).Replace('-', '+').Replace('_', '/');
        value = value.PadRight((value.Length + 3) / 4 * 4, '=');
        return new UTF8Encoding(false, true).GetString(Convert.FromBase64String(value));
    }
}
