using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sol.Infrastructure.Zapret;

public sealed record FlowsealUpdateResult(int Accepted, int Added, int Skipped, string Commit, string[] ProfileIds, string[] Warnings);
internal sealed record FlowsealBlob(string Sha, byte[] Data);
internal sealed record FlowsealRevision(string Commit, DateTimeOffset UpdatedAt, Dictionary<string, FlowsealBlob> Files);
internal sealed record FlowsealCache(FlowsealRevision[] Revisions);

public static class FlowsealCatalog
{
    public const string Repository = "Flowseal/zapret-discord-youtube";
    private static readonly SemaphoreSlim UpdateGate = new(1, 1);
    private sealed record ReadCache(CommunityProfile[] Profiles, Dictionary<string,(long Length,DateTime Time)> Files);
    private static readonly object ReadGate = new();
    private static readonly Dictionary<string,ReadCache> ReadCaches = new(StringComparer.OrdinalIgnoreCase);
    private static (long Length,DateTime Time) Stamp(string path)
    { var file=new FileInfo(path);return file.Exists ? (file.Length,file.LastWriteTimeUtc) : (-1,default); }
    private static bool SourcePath(string path) => Regex.IsMatch(path, @"\Ageneral(?: \([A-Z0-9 ]+\))?\.bat\z");
    private static void Validate(FlowsealRevision revision)
    {
        if (revision is null || !Regex.IsMatch(revision.Commit ?? "", "\\A[a-f0-9]{40}\\z") || revision.Files is null || revision.Files.Count is 0 or > 128)
            throw new InvalidDataException("Некорректный снимок Flowseal.");
        foreach (var (path, blob) in revision.Files)
        {
            if ((!SourcePath(path) && !FlowsealSourceAdapter.AssetPath(path)) || blob is null || blob.Data is null || blob.Data.Length > 128_000 ||
                !OnlineZapretCatalog.VerifyBlob(blob.Data, blob.Sha)) throw new InvalidDataException("Повреждён снимок Flowseal.");
        }
    }
    private static FlowsealCache Load(string path)
    {
        if (!File.Exists(path)) return new([]);
        if (new FileInfo(path).Length > 6_000_000) throw new InvalidDataException("Каталог Flowseal слишком большой.");
        var cache = JsonSerializer.Deserialize<FlowsealCache>(File.ReadAllText(path), CatalogFormat.JsonOptions) ?? throw new InvalidDataException("Пустой каталог Flowseal.");
        if (cache.Revisions is null || cache.Revisions.Length is 0 or > 16 || cache.Revisions.Any(r => r is null) || cache.Revisions.DistinctBy(r => r.Commit).Count() != cache.Revisions.Length) throw new InvalidDataException("Некорректная история Flowseal.");
        foreach (var revision in cache.Revisions) Validate(revision);
        return cache;
    }
    internal static void Import(string content, string path, string assetsDirectory)
    {
        if (content.Length > 6_000_000) throw new InvalidDataException("Слишком большой каталог Flowseal.");
        var candidate = path + ".import";Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            File.WriteAllText(candidate, content);
            var cache = Load(candidate);
            // BAT is translated as data; AssetPath permits only bounded lists and fake packet .bin blobs, never Lua/DLL/EXE.
            foreach (var revision in cache.Revisions)
            {
                _ = Parse(revision, assetsDirectory, false, out _);
                foreach (var (relative, blob) in revision.Files.Where(pair => FlowsealSourceAdapter.AssetPath(pair.Key)))
                {
                    var asset = AssetFile(assetsDirectory, revision.Commit, relative);Directory.CreateDirectory(Path.GetDirectoryName(asset)!);
                    File.WriteAllBytes(asset, blob.Data);
                }
            }
            File.Move(candidate, path, true);
        }
        finally { if (File.Exists(candidate)) File.Delete(candidate); }
    }
    private static string AssetFile(string root, string commit, string path) => Path.Combine(root, commit, path.Replace('/', Path.DirectorySeparatorChar));
    private static CommunityProfile[] Parse(FlowsealRevision revision, string assetsRoot, bool verifyFiles, out string[] warnings)
    {
        Validate(revision);var profiles = new List<CommunityProfile>();var errors = new List<string>();var verified=new HashSet<string>();
        string Asset(string path)
        {
            if (!FlowsealSourceAdapter.AssetPath(path) || !revision.Files.TryGetValue(path, out var blob)) throw new InvalidDataException("Нет зависимости " + path);
            if (verifyFiles && !verified.Contains(path))
            {
                var file = AssetFile(assetsRoot, revision.Commit, path);
                if (!File.Exists(file) || new FileInfo(file).Length != blob.Data.Length || !OnlineZapretCatalog.VerifyBlob(File.ReadAllBytes(file), blob.Sha))
                    throw new InvalidDataException("Повреждена зависимость " + path);
                verified.Add(path);
            }
            return "{FLOWSEAL}/" + revision.Commit + "/" + path;
        }
        foreach (var (path, source) in revision.Files.Where(f => SourcePath(f.Key)).OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            try { profiles.Add(FlowsealSourceAdapter.Parse(path, source.Data, revision.Commit, Asset)); }
            catch (Exception e) when (e is InvalidDataException or DecoderFallbackException) { errors.Add(path + ": " + e.Message); }
        }
        warnings = errors.ToArray();return profiles.ToArray();
    }
    public static CommunityProfile[] Read(string path, string? assetsDirectory = null, bool forceIntegrity = false)
    {
        lock(ReadGate)
        try
        {
            var file=Path.GetFullPath(path);var assets=Path.GetFullPath(assetsDirectory ?? Path.Combine(Path.GetDirectoryName(file)!, "flowseal-assets"));var key=file+"|"+assets;
            if(!forceIntegrity && ReadCaches.TryGetValue(key,out var cached) && cached.Files.All(f=>Stamp(f.Key)==f.Value)) return cached.Profiles.ToArray();
            var revisions=Load(file).Revisions;
            var profiles=revisions.SelectMany(r=>Parse(r,assets,true,out _)).DistinctBy(p=>p.Id).ToArray();
            var files=revisions.SelectMany(r=>r.Files.Keys.Where(FlowsealSourceAdapter.AssetPath).Select(p=>AssetFile(assets,r.Commit,p)))
                .Prepend(file).Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(p=>p,Stamp,StringComparer.OrdinalIgnoreCase);
            if(ReadCaches.Count>32) ReadCaches.Clear();ReadCaches[key]=new(profiles,files);return profiles.ToArray();
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException) { ReadCaches.Clear();return []; }
    }
    public static async Task<FlowsealUpdateResult> UpdateAsync(HttpClient client, string path, string assetsDirectory, CancellationToken cancellationToken = default)
    {
        await UpdateGate.WaitAsync(cancellationToken);
        try { return await UpdateCoreAsync(client, path, assetsDirectory, cancellationToken); }
        finally { UpdateGate.Release(); }
    }
    private static async Task<FlowsealUpdateResult> UpdateCoreAsync(HttpClient client, string path, string assetsRoot, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);deadline.CancelAfter(TimeSpan.FromSeconds(90));
        var ct = deadline.Token;
        async Task<byte[]> Download(string url, int limit)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);request.Headers.UserAgent.ParseAdd("SOL/0.11.3");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("Файл Flowseal слишком большой.");
            await using var input = await response.Content.ReadAsStreamAsync(ct);using var buffer = new MemoryStream();var bytes = new byte[8192];int count;
            while ((count = await input.ReadAsync(bytes, ct)) > 0)
            { if (buffer.Length + count > limit) throw new InvalidDataException("Файл Flowseal слишком большой.");await buffer.WriteAsync(bytes.AsMemory(0,count), ct); }
            return buffer.ToArray();
        }
        using var head = JsonDocument.Parse(await Download($"https://api.github.com/repos/{Repository}/commits/main", 256_000));
        var commit = head.RootElement.GetProperty("sha").GetString()!;
        if (!Regex.IsMatch(commit, "\\A[a-f0-9]{40}\\z")) throw new InvalidDataException("Некорректная версия GitHub.");
        using var tree = JsonDocument.Parse(await Download($"https://api.github.com/repos/{Repository}/git/trees/{commit}?recursive=1", 2_000_000));
        if (tree.RootElement.TryGetProperty("truncated", out var truncated) && truncated.GetBoolean()) throw new InvalidDataException("Неполное дерево Flowseal.");
        var entries = tree.RootElement.GetProperty("tree").EnumerateArray().Where(e => e.GetProperty("type").GetString() == "blob")
            .ToDictionary(e => e.GetProperty("path").GetString()!, e => e.GetProperty("sha").GetString()!);
        var sources = entries.Keys.Where(SourcePath).Order(StringComparer.Ordinal).ToArray();
        if (sources.Length is 0 or > 64) throw new InvalidDataException("Неожиданный размер каталога Flowseal.");
        var files = new Dictionary<string, FlowsealBlob>();
        async Task Fetch(string relative)
        {
            var bytes = await Download($"https://raw.githubusercontent.com/{Repository}/{commit}/{Uri.EscapeDataString(relative).Replace("%2F", "/", StringComparison.OrdinalIgnoreCase)}", 128_000);
            if (!OnlineZapretCatalog.VerifyBlob(bytes, entries[relative])) throw new InvalidDataException("Контрольная сумма Flowseal не совпала: " + relative);
            files.Add(relative, new(entries[relative], bytes));
        }
        foreach (var source in sources) await Fetch(source);
        var dependencies = new HashSet<string>();
        foreach (var source in sources)
        {
            try { FlowsealSourceAdapter.Parse(source, files[source].Data, commit, dependency => { dependencies.Add(dependency);return "{FLOWSEAL}/" + commit + "/" + dependency; }); }
            catch (Exception e) when (e is InvalidDataException or DecoderFallbackException) { }
        }
        if (dependencies.Count > 64) throw new InvalidDataException("Слишком много зависимостей Flowseal.");
        foreach (var dependency in dependencies.Order(StringComparer.Ordinal))
        {
            if (entries.ContainsKey(dependency)) await Fetch(dependency);
            else if (dependency.StartsWith("lists/") && dependency.EndsWith("-user.txt"))
            {
                var bytes = Encoding.UTF8.GetBytes("# Empty SOL user additions\n");
                var sha = Convert.ToHexString(SHA1.HashData(Encoding.ASCII.GetBytes($"blob {bytes.Length}\0").Concat(bytes).ToArray())).ToLowerInvariant();
                files.Add(dependency,new(sha,bytes));
            }
            else throw new InvalidDataException("В репозитории нет зависимости " + dependency);
        }
        var revision = new FlowsealRevision(commit, DateTimeOffset.UtcNow, files);
        var profiles = Parse(revision, assetsRoot, false, out var warnings);
        if (profiles.Length == 0) throw new InvalidDataException("Нет совместимых стратегий Flowseal. Прежний каталог сохранён.");
        FlowsealCache old;
        try { old = Load(path); } catch (Exception e) when (e is IOException or InvalidDataException or JsonException or ArgumentException) { old = new([]); }
        var oldIds = old.Revisions.SelectMany(r => Parse(r, assetsRoot, false, out _)).Select(p => p.Id).ToHashSet();
        var cache = new FlowsealCache(new[] { revision }.Concat(old.Revisions.Where(r => r.Commit != commit)).ToArray());
        var json = JsonSerializer.SerializeToUtf8Bytes(cache,CatalogFormat.JsonOptions);
        if (cache.Revisions.Length > 16 || json.Length > 6_000_000) throw new InvalidDataException("История Flowseal заполнена. Прежний каталог сохранён.");
        // Dependencies are versioned. Publish the catalog only after every file has been verified and written.
        foreach (var (relative, blob) in files.Where(f => FlowsealSourceAdapter.AssetPath(f.Key)))
        {
            ct.ThrowIfCancellationRequested();
            var file = AssetFile(assetsRoot,commit,relative);Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            if (File.Exists(file) && OnlineZapretCatalog.VerifyBlob(await File.ReadAllBytesAsync(file,ct),blob.Sha)) continue;
            AtomicWrite(file,blob.Data);
        }
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);AtomicWrite(path,json);
        return new(profiles.Length,profiles.Count(p => !oldIds.Contains(p.Id)),warnings.Length,commit,profiles.Select(p => p.Id).ToArray(),warnings);
    }
    private static void AtomicWrite(string path, byte[] bytes)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough)) { stream.Write(bytes);stream.Flush(true); }
            File.Move(temp,path,true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
