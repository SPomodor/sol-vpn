using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sol.Infrastructure.Zapret;

public static class AsterlikeCatalogUpdate
{
    public static async Task<CatalogUpdateResult> UpdateAsync(HttpClient client, string path, CancellationToken cancellationToken = default)
    {
        const string repository = OnlineZapretCatalog.AsterlikeRepository;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(90));var ct = deadline.Token;
        async Task<byte[]> Download(string url, int limit)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);request.Headers.UserAgent.ParseAdd("SOL/0.6.0");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("Файл Asterlike слишком большой.");
            await using var input = await response.Content.ReadAsStreamAsync(ct);using var output = new MemoryStream();var buffer = new byte[8192];int count;
            while ((count = await input.ReadAsync(buffer, ct)) > 0)
            { if (output.Length + count > limit) throw new InvalidDataException("Файл Asterlike слишком большой.");await output.WriteAsync(buffer.AsMemory(0, count), ct); }
            return output.ToArray();
        }
        using var head = JsonDocument.Parse(await Download($"https://api.github.com/repos/{repository}/commits/main", 256_000));
        var commit = head.RootElement.GetProperty("sha").GetString()!;
        if (!Regex.IsMatch(commit, "^[a-f0-9]{40}$")) throw new InvalidDataException("Некорректная версия Asterlike.");
        using var tree = JsonDocument.Parse(await Download($"https://api.github.com/repos/{repository}/git/trees/{commit}?recursive=1", 2_000_000));
        if (tree.RootElement.TryGetProperty("truncated", out var truncated) && truncated.GetBoolean()) throw new InvalidDataException("Неполный каталог Asterlike.");
        var files = new Dictionary<string, string>();
        foreach (var name in new[] { "PresetService", "ComboStrategyCatalog" })
        {
            var relative = $"Services/Strategies/{name}.cs";
            var entry = tree.RootElement.GetProperty("tree").EnumerateArray().SingleOrDefault(e => e.GetProperty("path").GetString() == relative);
            if (entry.ValueKind == JsonValueKind.Undefined || entry.GetProperty("type").GetString() != "blob") throw new InvalidDataException("Не найден каталог стратегий Asterlike.");
            var bytes = await Download($"https://raw.githubusercontent.com/{repository}/{commit}/{relative}", 256_000);
            if (!OnlineZapretCatalog.VerifyBlob(bytes, entry.GetProperty("sha").GetString()!)) throw new InvalidDataException("Контрольная сумма Asterlike не совпала.");
            files.Add(name, new UTF8Encoding(false, true).GetString(bytes));
        }
        var imported = await Task.Run(() => AsterlikeSourceAdapter.Parse(files["PresetService"], files["ComboStrategyCatalog"], commit), ct);
        var cache = path;var old = OnlineZapretCatalog.Read(cache);
        var added = imported.Profiles.Count(p => !old.Profiles.Any(previous => previous.Id == p.Id));
        OnlineZapretCatalog.Save(new(DateTimeOffset.UtcNow, commit, imported.Profiles.Concat(old.Profiles).DistinctBy(p => p.Id).ToArray(), repository), cache);
        return new(imported.Profiles.Length, added, imported.Skipped, commit, repository);
    }
}
