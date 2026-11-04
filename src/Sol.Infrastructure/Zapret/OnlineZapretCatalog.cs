using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sol.Infrastructure.Zapret;

public sealed record OnlineCatalogSnapshot(DateTimeOffset UpdatedAt, string Commit, CommunityProfile[] Profiles, string Repository = OnlineZapretCatalog.Repository);
public sealed record CatalogUpdateResult(int Accepted, int Added, int Skipped, string Commit, string Repository = OnlineZapretCatalog.Repository);

// Only data is downloaded. Arguments must already be supported by the bundled engine/Lua.
// Revalidate the disk cache in the broker as well as in the UI; never trust cached Lua/path arguments.
public static class OnlineZapretCatalog
{
    public const string Repository = "TheFirstNoob/Zapret-2-GUI";
    public const string AsterlikeRepository = "Asterlike/zapret2UI";
    public const string GeneratedRepository = "SOL/generated";
    private static readonly HashSet<string> AllowedArguments = CommunityZapret.EmbeddedProfiles
        .SelectMany(p => p.Arguments).Where(a => !a.StartsWith("--comment="))
        // Reviewed upstream ALT11 and multisplit variants, supported by bundled stock Lua.
        .Concat(new[] {
            "--lua-desync=multisplit:pos=1,midsld:seqovl=681:seqovl_pattern=tls_google:ip_id=zero:optional",
            "--lua-desync=multisplit:pos=2:seqovl=681:seqovl_pattern=tls_google:optional",
            "--lua-desync=multisplit:pos=2:seqovl=681:seqovl_pattern=tls_google:ip_id=zero:optional"
        })
        .ToHashSet(StringComparer.Ordinal);
    private static readonly OnlineCatalogSnapshot Empty = new(default, "", []);

    public static OnlineCatalogSnapshot Read(string path)
    {
        try
        {
            var file = path;
            if (!File.Exists(file) || new FileInfo(file).Length > 2_000_000) return Empty;
            var snapshot = JsonSerializer.Deserialize<OnlineCatalogSnapshot>(File.ReadAllText(file), CatalogFormat.JsonOptions);
            if (snapshot == null || snapshot.Profiles == null || snapshot.Profiles.Length > 512 ||
                !Regex.IsMatch(snapshot.Commit ?? "", "^[a-f0-9]{40}$") ||
                snapshot.Repository is not (Repository or AsterlikeRepository or GeneratedRepository) ||
                snapshot.Profiles.Any(p => !ValidProfile(p)) ||
                snapshot.Profiles.Select(p => p.Id).Distinct().Count() != snapshot.Profiles.Length) return Empty;
            return snapshot;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return Empty; }
    }

    public static bool ValidProfile(CommunityProfile? p) => p != null && p.Arguments != null &&
        p.Name is { Length: > 0 and <= 160 } && p.Description is { Length: <= 500 } && p.Source is { Length: <= 200 } &&
        p.Id != null && Regex.IsMatch(p.Id, "^(online\\.(noob|asterlike)\\.[a-z0-9-]+|generated\\.sol)\\.[a-f0-9]{16}$") &&
        p.Id.EndsWith("." + ArgumentHash(p.Arguments), StringComparison.Ordinal) &&
        p.Arguments.Length is > 0 and <= 512 && p.Arguments.All(a => a != null && AllowedArguments.Contains(a)) &&
        p.Arguments.Contains("--lua-init=@{ROOT}/lua/zapret-lib.lua") &&
        p.Arguments.Contains("--lua-init=@{ROOT}/lua/zapret-antidpi.lua") &&
        p.Arguments.Any(a => a.StartsWith("--filter-tcp=")) && p.Arguments.Any(a => a.StartsWith("--lua-desync="));

    internal static string ArgumentHash(string[] args) => CatalogFormat.Hash(string.Join("\n", args))[..16];
    internal static IEnumerable<string> UnsupportedArguments(IEnumerable<string> args) => args.Where(a => !AllowedArguments.Contains(a));


    public static CommunityProfile Parse(string name, string text, string commit)
    {
        if (!Regex.IsMatch(name, "^[a-z0-9-]{1,64}$") || !Regex.IsMatch(commit, "^[a-f0-9]{40}$") || text.Length > 128_000)
            throw new InvalidDataException("Некорректные метаданные пресета.");
        var lines = text.Replace("\r", "").Split('\n').Select(l => l.Trim().TrimStart('\uFEFF'))
            .Where(l => l.Length > 0 && !l.StartsWith('#')).ToArray();
        var args = new List<string>();
        for (var i = 0; i < lines.Length; i++)
        {
            var arg = lines[i];
            if (!arg.StartsWith("--")) throw new InvalidDataException("Ожидался параметр winws2.");
            if (!arg.Contains('=') && arg != "--new")
            {
                if (++i == lines.Length || lines[i].StartsWith("--")) throw new InvalidDataException("Нет значения параметра.");
                arg += "=" + lines[i];
            }
            if (arg.StartsWith("--comment=")) continue;
            arg = arg.Replace(",%GameFilter%", "");
            arg = arg.Replace("@lua/", "@{ROOT}/lua/")
                .Replace("@blobs/tls_clienthello_www_google_com.bin", "@{ROOT}/files/fake/tls_clienthello_www_google_com.bin")
                .Replace("@blobs/quic_initial_www_google_com.bin", "@{ROOT}/files/quic_initial_www_google_com.bin")
                .Replace("@lists/", "{ROOT}/lists/community/");
            args.Add(arg);
        }
        var array = args.ToArray();
        var profile = new CommunityProfile($"online.noob.{name}.{ArgumentHash(array)}", $"Онлайн · {name}",
            $"{Repository} · {commit[..7]} · MIT", "Получен с GitHub. Совместимые параметры; зависимости из комплекта SOL. Проверяй на своей сети.", array);
        if (!ValidProfile(profile)) throw new InvalidDataException("Пресет требует неизвестных параметров или новых компонентов.");
        return profile;
    }

    public static void Save(OnlineCatalogSnapshot snapshot, string path)
    {
        if (snapshot.Profiles.Length > 512 || snapshot.Profiles.Any(p => !ValidProfile(p)) ||
            snapshot.Repository is not (Repository or AsterlikeRepository or GeneratedRepository) ||
            snapshot.Profiles.Select(p => p.Id).Distinct().Count() != snapshot.Profiles.Length ||
            !Regex.IsMatch(snapshot.Commit, "^[a-f0-9]{40}$")) throw new InvalidDataException("Каталог не прошёл проверку.");
        var file = path;
        var payload = JsonSerializer.SerializeToUtf8Bytes(snapshot, CatalogFormat.JsonOptions);
        if (payload.Length > 2_000_000) throw new InvalidDataException("Каталог достиг лимита размера. Прежняя копия сохранена.");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            { stream.Write(payload); stream.Flush(true); }
            File.Move(temporary, file, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public static bool VerifyBlob(byte[] payload, string expected)
    {
        var header = Encoding.ASCII.GetBytes($"blob {payload.Length}\0");
        return Convert.ToHexString(SHA1.HashData(header.Concat(payload).ToArray())).Equals(expected, StringComparison.OrdinalIgnoreCase);
    }

    public static async Task<CatalogUpdateResult> UpdateAsync(HttpClient client, string path, CancellationToken cancellationToken = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(90));
        var ct = deadline.Token;
        async Task<byte[]> Download(string url, int limit)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("SOL/0.5.0");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("Файл каталога слишком большой.");
            await using var input = await response.Content.ReadAsStreamAsync(ct);
            using var output = new MemoryStream();var buffer = new byte[8192];int count;
            while ((count = await input.ReadAsync(buffer, ct)) > 0)
            { if (output.Length + count > limit) throw new InvalidDataException("Файл каталога слишком большой.");await output.WriteAsync(buffer.AsMemory(0, count), ct); }
            return output.ToArray();
        }
        using var head = JsonDocument.Parse(await Download($"https://api.github.com/repos/{Repository}/commits/main", 256_000));
        var commit = head.RootElement.GetProperty("sha").GetString()!;
        if (!Regex.IsMatch(commit, "^[a-f0-9]{40}$")) throw new InvalidDataException("Некорректная версия GitHub.");
        using var tree = JsonDocument.Parse(await Download($"https://api.github.com/repos/{Repository}/git/trees/{commit}?recursive=1", 2_000_000));
        if (tree.RootElement.TryGetProperty("truncated", out var truncated) && truncated.GetBoolean()) throw new InvalidDataException("GitHub вернул неполный каталог.");
        var files = tree.RootElement.GetProperty("tree").EnumerateArray().Where(e => e.GetProperty("type").GetString() == "blob")
            .Select(e => (Path: e.GetProperty("path").GetString()!, Sha: e.GetProperty("sha").GetString()!))
            .Where(e => Regex.IsMatch(e.Path, "^presets/[a-z0-9-]{1,64}\\.txt$")).OrderBy(e => e.Path).ToArray();
        if (files.Length is 0 or > 128) throw new InvalidDataException("Неожиданный размер каталога GitHub.");
        var accepted = new List<CommunityProfile>();var skipped = 0;
        foreach (var file in files)
        {
            var payload = await Download($"https://raw.githubusercontent.com/{Repository}/{commit}/{file.Path}", 128_000);
            if (!VerifyBlob(payload, file.Sha)) throw new InvalidDataException("Контрольная сумма GitHub не совпала.");
            try { accepted.Add(Parse(Path.GetFileNameWithoutExtension(file.Path), new UTF8Encoding(false, true).GetString(payload), commit)); }
            catch (Exception e) when (e is InvalidDataException or DecoderFallbackException) { skipped++; }
        }
        if (accepted.Count == 0) throw new InvalidDataException("Нет пресетов, совместимых с этой версией SOL. Прежний каталог сохранён.");
        // Content-based IDs keep a previously chosen working strategy intact across upstream changes.
        var old = Read(path);
        var added = accepted.Count(p => !old.Profiles.Any(previous => previous.Id == p.Id));
        var merged = accepted.Concat(old.Profiles).DistinctBy(p => p.Id).ToArray();
        Save(new(DateTimeOffset.UtcNow, commit, merged), path);
        return new(accepted.Count, added, skipped, commit);
    }
}
