namespace Sol.Infrastructure.Zapret;

public static class StrategyComposition
{
    private static List<List<string>> Sections(IEnumerable<string> args)
    {
        var result = new List<List<string>> { new() };
        foreach (var a in args) { if (a == "--new") result.Add(new());else result[^1].Add(a); }return result;
    }
    public static bool CanCompose(CommunityProfile p) => Sections(p.Arguments).Any(s => s.Contains("--hostlist={ROOT}/lists/discord.txt") && s.Any(a => a.StartsWith("--filter-tcp="))) &&
        Sections(p.Arguments).Any(s => s.Contains("--hostlist={ROOT}/files/list-youtube.txt") && s.Any(a => a.StartsWith("--filter-tcp=")));
    public static CommunityProfile Create(CommunityProfile discord, CommunityProfile youtube)
    {
        if (!CanCompose(discord) || !CanCompose(youtube)) throw new InvalidOperationException("Нужны отдельные профили Discord и YouTube.");
        var template = CommunityZapret.EmbeddedProfiles.Single(p => p.Id == "community.combo.recommended");
        var result = Sections(template.Arguments);
        foreach (var section in result)
        {
            var isDiscord = section.Contains("--hostlist={ROOT}/lists/discord.txt");
            var isYouTube = section.Contains("--hostlist={ROOT}/files/list-youtube.txt");
            var voice = section.Contains("--filter-l7=discord,stun");
            if (!isDiscord && !isYouTube && !voice) continue;
            var source = Sections((isYouTube ? youtube : discord).Arguments).FirstOrDefault(s =>
                voice ? s.Contains("--filter-l7=discord,stun") : s.Contains(isDiscord ? "--hostlist={ROOT}/lists/discord.txt" : "--hostlist={ROOT}/files/list-youtube.txt") &&
                s.Any(a => a.StartsWith(section.Any(a => a.StartsWith("--filter-tcp=")) ? "--filter-tcp=" : "--filter-udp=")));
            if (source == null) continue;
            section.RemoveAll(a => a.StartsWith("--lua-desync="));section.AddRange(source.Where(a => a.StartsWith("--lua-desync=")));
        }
        var args = result.SelectMany((s, i) => i == 0 ? s : new[] { "--new" }.Concat(s)).ToArray();
        var profile = new CommunityProfile("generated.sol." + OnlineZapretCatalog.ArgumentHash(args), $"Комбо SOL · {DateTime.Now:dd.MM HH:mm}",
            "SOL · генерация по проверкам", $"Discord: {discord.Name}. YouTube: {youtube.Name}. Собрано из совместимых профилей и требует проверки целиком.", args);
        if (profile.Description.Length > 500) profile = profile with { Description = profile.Description[..500] };
        if (!OnlineZapretCatalog.ValidProfile(profile)) throw new InvalidOperationException("Сгенерированная стратегия не прошла проверку аргументов.");
        return profile;
    }
    public static void Save(IEnumerable<CommunityProfile> profiles, string path) =>
        OnlineZapretCatalog.Save(new(DateTimeOffset.UtcNow, new string('0', 40), profiles.DistinctBy(p => p.Id).ToArray(), OnlineZapretCatalog.GeneratedRepository), path);
}
