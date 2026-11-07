using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Sol.Core.Connections;
using Sol.Core.Profiles;
using Sol.Core.Routing;
using Sol.Core.Zapret;
using Sol.Infrastructure.Profiles;

namespace Sol.Infrastructure.Agent;

// No executable, configuration document, Lua code or client filesystem path crosses this boundary.
public static class AgentInputPolicy
{
    public static ConnectionRequest Normalize(ConnectionRequest request)
    {
        if (!Enum.IsDefined(request.Capture) || request.Profiles.Count is < 1 or > 10000 || request.Rules.Count > 10000 || request.DomainSets.Count > 1000)
            throw new InvalidDataException("Недопустимый сетевой запрос.");
        var importer = new ProxyImporter();
        var profiles = request.Profiles.Select(profile =>
        {
            Id(profile.Id);Id(profile.SubscriptionId);
            CheckProfileNode(profile.Parameters);
            var node = JsonNode.Parse(profile.Parameters.GetRawText())!.AsObject();node["name"] = profile.Name;
            var normalized = importer.Parse(new JsonArray(node).ToJsonString()).Single();
            return profile with { Parameters = normalized.Parameters };
        }).ToArray();
        foreach (var provider in request.RuleProviders ?? []) { Id(provider.Id);provider.Validate(); }
        foreach (var group in request.Groups ?? []) Id(group.Id);
        new RoutingState { Rules = request.Rules.ToArray(), DomainSets = request.DomainSets.ToArray() }.Validate();
        ProxyGroup.ValidateAll(request.Groups ?? [], profiles);
        return request with { Profiles = profiles };
    }
    public static void Validate(ZapretRequest request)
    {
        if (request.Options.RuleHostList is not null || request.Options.MixedHostList is not null)
            throw new InvalidDataException("Пути к спискам создаёт только служба SOL.");
        new RoutingState { Rules = request.Rules, DomainSets = request.DomainSets }.Validate();
    }
    private static void Id(string id)
    {
        if (!Regex.IsMatch(id, "^[A-Za-z0-9-]{1,160}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
            throw new InvalidDataException("Недопустимый идентификатор.");
    }
    private static void CheckProfileNode(JsonElement node)
    {
        if (node.ValueKind == JsonValueKind.Object)
            foreach (var field in node.EnumerateObject())
            {
                // Nested transport options are extensible, but cannot load certificates, scripts, plugins or files as SYSTEM.
                var key = field.Name.ToLowerInvariant();
                if (key.Contains("path") || key.Contains("file") || key.Contains("plugin") || key.Contains("script") || key.Contains("cert") && key != "skip-cert-verify" || key is "client-key" or "ca" or "ca-str" or "dialer-proxy")
                    throw new InvalidDataException("Загрузка файлов и исполняемых расширений в службе запрещена.");
                CheckProfileNode(field.Value);
            }
        else if (node.ValueKind == JsonValueKind.Array) foreach (var item in node.EnumerateArray()) CheckProfileNode(item);
    }
}
