using System.Text.Json;
using Sol.Core.Routing;
namespace Sol.Infrastructure.Geo;

public sealed class DomainDiscovery : IDomainDiscovery, IDisposable
{
    private readonly HttpClient _http;
    public DomainDiscovery(HttpClient? http = null) => _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
    public async Task<string[]> FindAsync(string input, CancellationToken token)
    {
        var root = RuleInput.NormalizeValue(RouteKind.Domain, input);
        if (!root.Contains('.')) throw new InvalidOperationException("Введи публичный домен, например example.org.");
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://crt.sh/?q=%25." + Uri.EscapeDataString(root) + "&output=json");
        request.Headers.UserAgent.ParseAdd("SOL/0.11.0");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];int count;
        while ((count = await stream.ReadAsync(chunk, token).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + count > 8 * 1024 * 1024) throw new InvalidOperationException("Слишком большой ответ crt.sh. Укажи более точный домен или добавь домены вручную.");
            buffer.Write(chunk, 0, count);
        }
        return Parse(root, buffer.ToArray());
    }
    public static string[] Parse(string root, byte[] json)
    {
        root = RuleInput.NormalizeValue(RouteKind.Domain, root);
        var found = new HashSet<string>(StringComparer.Ordinal) { root };
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidOperationException("crt.sh вернул неожиданный формат.");
        foreach (var entry in document.RootElement.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("name_value", out var names) || names.ValueKind != JsonValueKind.String) continue;
            foreach (var raw in (names.GetString() ?? "").Split('\n'))
            {
                string domain;
                try { domain = RuleInput.NormalizeValue(RouteKind.Domain, raw); }
                catch (InvalidOperationException) { continue; }
                if (domain == root || domain.EndsWith("." + root, StringComparison.Ordinal)) found.Add(domain);
            }
        }
        return found.OrderBy(d => d == root ? 0 : 1).ThenBy(d => d, StringComparer.Ordinal).Take(2000).ToArray();
    }
    public void Dispose() => _http.Dispose();
}
