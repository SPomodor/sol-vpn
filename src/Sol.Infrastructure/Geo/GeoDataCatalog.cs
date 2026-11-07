using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Sol.Core.Connections;
using Sol.Core.Routing;
using Sol.Infrastructure.Windows;

namespace Sol.Infrastructure.Geo;

public sealed class GeoDataCatalog : IGeoDataCatalog, IDisposable
{
    private readonly string _directory;
    private readonly SemaphoreSlim _gate = new(1);
    private readonly HttpClient _client = new(new SocketsHttpHandler { UseCookies = false, AutomaticDecompression = DecompressionMethods.All })
        { Timeout = TimeSpan.FromMinutes(2), MaxResponseContentBufferSize = 1024 * 1024 };
    public GeoDataCatalog(string directory)
    { _directory = Path.GetFullPath(directory);_client.DefaultRequestHeaders.UserAgent.ParseAdd("SOL/1.0"); }

    public async Task<IReadOnlyList<string>?> GetCachedTagsAsync(bool ip, CancellationToken cancellationToken)
    {
        var name = ip ? "geoip.dat" : "geosite.dat";
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!await IsValidAsync(name, ReadManifest(), cancellationToken).ConfigureAwait(false)) return null;
            return await Task.Run(() => GeoDataIndex.Read(Path.Combine(_directory, name)), cancellationToken).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<string>> GetTagsAsync(bool ip, bool update, CancellationToken cancellationToken)
    {
        var name = ip ? "geoip.dat" : "geosite.dat";
        await EnsureAsync([name], update, cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await Task.Run(() => GeoDataIndex.Read(Path.Combine(_directory, name)), cancellationToken).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }
    public async Task<IReadOnlyList<GeoDomainEntry>> GetDomainsAsync(string tag, CancellationToken cancellationToken)
    {
        await EnsureAsync(["geosite.dat"], false, cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await Task.Run(() => GeoSiteDomains.Read(Path.Combine(_directory, "geosite.dat"), tag).Select(d => new GeoDomainEntry(d.Type, d.Value)).ToArray(), cancellationToken).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }
    public async Task PrepareAsync(string engineDirectory, ConnectionRequest request, CancellationToken cancellationToken)
    {
        if (request.Global) return;
        var files = new List<string>();
        var classical = request.RuleProviders?.Any(p => p.Parameters.TryGetProperty("behavior", out var b) && b.GetString() == "classical") == true;
        if (classical || request.Rules.Any(rule => rule.Enabled && (rule.Kind == RouteKind.Geosite || rule.Kind == RouteKind.Native && rule.Value.Contains("GEOSITE,", StringComparison.Ordinal)))) files.Add("geosite.dat");
        if (classical || request.Rules.Any(rule => rule.Enabled && (rule.Kind == RouteKind.Geoip || rule.Kind == RouteKind.Native && rule.Value.Contains("GEOIP,", StringComparison.Ordinal)))) files.Add("geoip.dat");
        if (files.Count == 0) return;
        await EnsureAsync(files, false, cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            PrivateDirectory.Create(engineDirectory);
            foreach (var name in files)
            {
                var source = Path.Combine(_directory, name);var target = Path.Combine(engineDirectory, name);
                if (File.Exists(target))
                {
                    await using var current = File.OpenRead(target);await using var updated = File.OpenRead(source);
                    var currentHash = await SHA256.HashDataAsync(current, cancellationToken);
                    var updatedHash = await SHA256.HashDataAsync(updated, cancellationToken);
                    if (currentHash.SequenceEqual(updatedHash)) continue;
                }
                File.Copy(source, target, overwrite: true);
            }
        }
        finally { _gate.Release(); }
    }
    private async Task EnsureAsync(IReadOnlyList<string> names, bool update, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_directory);
            var manifest = ReadManifest();
            var needed = new List<string>();
            foreach (var name in names)
            {
                var valid = await IsValidAsync(name, manifest, cancellationToken).ConfigureAwait(false);
                if (update || !valid) needed.Add(name);
            }
            if (needed.Count == 0) return;
            using var response = await _client.GetAsync("https://api.github.com/repos/MetaCubeX/meta-rules-dat/releases/latest", cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var metadata = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var assets = metadata.RootElement.GetProperty("assets").EnumerateArray().ToArray();
            foreach (var name in needed)
            {
                var asset = assets.FirstOrDefault(item => item.GetProperty("name").GetString() == name);
                if (asset.ValueKind == JsonValueKind.Undefined) throw new InvalidOperationException("В официальном релизе отсутствует геофайл.");
                var digest = asset.GetProperty("digest").GetString();
                var size = asset.GetProperty("size").GetInt64();
                var url = asset.GetProperty("browser_download_url").GetString();
                if (digest is null || !digest.StartsWith("sha256:") || digest.Length != 71 || size is <= 0 or > 64000000 ||
                    url is null || !url.StartsWith("https://github.com/MetaCubeX/meta-rules-dat/releases/download/", StringComparison.Ordinal))
                    throw new InvalidOperationException("Некорректные метаданные геофайла.");
                var temporary = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    using var download = await _client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                    download.EnsureSuccessStatusCode();
                    if (download.RequestMessage?.RequestUri?.Scheme != "https") throw new InvalidOperationException("Недопустимое перенаправление геофайла.");
                    await using (var input = await download.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
                    await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        var buffer = new byte[65536];long total = 0;int count;
                        while ((count = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                        {
                            total += count;
                            if (total > size) throw new InvalidOperationException("Размер геофайла не совпадает с релизом.");
                            await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                        }
                        if (total != size) throw new InvalidOperationException("Геофайл загружен не полностью.");
                        output.Flush(flushToDisk: true);
                    }
                    await using (var file = File.OpenRead(temporary))
                        if (!Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken)).Equals(digest[7..], StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("Контрольная сумма геофайла не совпадает.");
                    File.Move(temporary, Path.Combine(_directory, name), overwrite: true);
                    manifest[name] = digest[7..];
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            var manifestPath = Path.Combine(_directory, "manifest.json");
            var candidate = manifestPath + ".tmp";
            await File.WriteAllTextAsync(candidate, JsonSerializer.Serialize(manifest), cancellationToken).ConfigureAwait(false);
            File.Move(candidate, manifestPath, overwrite: true);
        }
        catch (HttpRequestException) { throw new InvalidOperationException("Не удалось загрузить официальную географическую базу. Проверьте доступ к GitHub."); }
        finally { _gate.Release(); }
    }
    private async Task<bool> IsValidAsync(string name, Dictionary<string, string> manifest, CancellationToken token)
    {
        var path = Path.Combine(_directory, name);
        if (!manifest.TryGetValue(name, out var hash) || !File.Exists(path) || new FileInfo(path).Length is <= 0 or >= 64000000) return false;
        await using var file = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(file, token)).Equals(hash, StringComparison.OrdinalIgnoreCase);
    }
    private Dictionary<string, string> ReadManifest()
    {
        var path = Path.Combine(_directory, "manifest.json");
        try { return File.Exists(path) && new FileInfo(path).Length < 16384 ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? [] : []; }
        catch (Exception failure) when (failure is IOException or JsonException) { return []; }
    }
    public void Dispose() => _client.Dispose();
    public async Task ImportChunkAsync(bool ip, long offset, long total, string sha256, byte[] bytes, CancellationToken token)
    {
        if (offset < 0 || total is <= 0 or >= 64000000 || bytes.Length is 0 or > 1048576 || offset + bytes.Length > total ||
            sha256.Length != 64 || !sha256.All(Uri.IsHexDigit)) throw new InvalidDataException("Некорректный блок геобазы.");
        await _gate.WaitAsync(token).ConfigureAwait(false);
        var name = ip ? "geoip.dat" : "geosite.dat";
        var path = Path.Combine(_directory, name + ".import");
        try
        {
            Directory.CreateDirectory(_directory);
            if (offset != 0 && (!File.Exists(path) || new FileInfo(path).Length != offset)) throw new InvalidDataException("Нарушен порядок блоков геобазы.");
            await using (var file = new FileStream(path, offset == 0 ? FileMode.Create : FileMode.Append, FileAccess.Write, FileShare.None))
            { await file.WriteAsync(bytes, token).ConfigureAwait(false);file.Flush(true); }
            if (offset + bytes.Length != total) return;
            await using (var file = File.OpenRead(path))
                if (!Convert.ToHexString(await SHA256.HashDataAsync(file, token)).Equals(sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Контрольная сумма переносимой базы не совпадает.");
            if (GeoDataIndex.Read(path).Length == 0) throw new InvalidDataException("Переносимая геобаза пуста.");
            var manifest = ReadManifest();manifest[name] = sha256;
            File.Move(path, Path.Combine(_directory, name), true);
            var candidate = Path.Combine(_directory, "manifest.import");
            await File.WriteAllTextAsync(candidate, JsonSerializer.Serialize(manifest), token).ConfigureAwait(false);
            File.Move(candidate, Path.Combine(_directory, "manifest.json"), true);
        }
        finally { _gate.Release(); }
    }
}
