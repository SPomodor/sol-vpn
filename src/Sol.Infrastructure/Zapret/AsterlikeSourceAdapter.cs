using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Text.RegularExpressions;

namespace Sol.Infrastructure.Zapret;

public sealed record AsterlikeImport(CommunityProfile[] Profiles, int Skipped, string[] SkippedReasons);

// Roslyn reads syntax only. Downloaded code is never compiled, loaded or executed.
public static class AsterlikeSourceAdapter
{
    public static string Baseline(string file)
    {
        using var stream = typeof(AsterlikeSourceAdapter).Assembly.GetManifestResourceStream($"Sol.Core.Community.Asterlike-{file}.cs.txt")!;
        using var reader = new StreamReader(stream);return reader.ReadToEnd();
    }
    private static CompilationUnitSyntax Root(string source)
    {
        if (source.Length > 256_000) throw new InvalidDataException("Исходник Asterlike слишком большой.");
        var tree = CSharpSyntaxTree.ParseText(source);
        if (tree.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error)) throw new InvalidDataException("Не удалось разобрать исходник Asterlike.");
        return tree.GetCompilationUnitRoot();
    }
    private static MethodDeclarationSyntax Method(CompilationUnitSyntax root, string name) =>
        root.DescendantNodes().OfType<MethodDeclarationSyntax>().SingleOrDefault(m => m.Identifier.ValueText == name)
        ?? throw new InvalidDataException("Изменился формат каталога Asterlike: " + name);
    private static string Signature(SyntaxNode node) => string.Join("\n", node.DescendantTokens().Select(t => t.Text));
    private static void CheckBuilder(CompilationUnitSyntax root, string file, params string[] methods)
    {
        // Reviewed 17ac378 extracts blob declarations to StrategyBlobs without changing the
        // per-service profile layout. SOL supplies its own pinned declarations and only accepts
        // known desync arguments; new Sferum/MailRu recipes are skipped until their assets are reviewed.
        foreach (var version in new[] { file, "20261104-" + file })
        {
            var baseline = Root(Baseline(version));
            if (methods.All(name => Signature(Method(root, name)) == Signature(Method(baseline, name)))) return;
        }
        throw new InvalidDataException("Asterlike изменил сборку профилей. Для совместимости нужно обновление SOL; прежний каталог сохранён.");
    }
    private static string Text(ExpressionSyntax expression) => expression switch
    {
        LiteralExpressionSyntax l when l.IsKind(SyntaxKind.StringLiteralExpression) => l.Token.ValueText,
        BinaryExpressionSyntax b when b.IsKind(SyntaxKind.AddExpression) => Text(b.Left) + Text(b.Right),
        _ => throw new InvalidDataException("Ожидалась строка, а не исполняемое выражение.")
    };
    private static string[] Array(ExpressionSyntax expression, CompilationUnitSyntax root, int depth = 0)
    {
        if (depth > 5) throw new InvalidDataException("Слишком сложное выражение стратегии.");
        if (expression is IdentifierNameSyntax identifier)
        {
            var field = root.DescendantNodes().OfType<FieldDeclarationSyntax>().Where(f => f.Modifiers.Any(SyntaxKind.StaticKeyword))
                .SelectMany(f => f.Declaration.Variables).SingleOrDefault(v => v.Identifier.ValueText == identifier.Identifier.ValueText);
            return Array(field?.Initializer?.Value ?? throw new InvalidDataException("Неизвестная ссылка на массив стратегии."), root, depth + 1);
        }
        var initializer = expression switch
        {
            ArrayCreationExpressionSyntax a => a.Initializer,
            ImplicitArrayCreationExpressionSyntax a => a.Initializer,
            InitializerExpressionSyntax a => a,
            _ => null
        };
        return initializer?.Expressions.Select(Text).ToArray() ?? throw new InvalidDataException("Ожидался массив строк стратегии.");
    }
    private static List<List<string>> Sections(string[] arguments)
    {
        var result = new List<List<string>> { new() };
        foreach (var a in arguments) { if (a == "--new") result.Add(new());else result[^1].Add(a); }
        return result;
    }
    private static CommunityProfile Build(string key, string name, string description, string commit, string[] discord, string[] youtube, string[] quic, string[]? voice)
    {
        var template = CommunityZapret.EmbeddedProfiles.Single(p => p.Id == "community.combo.recommended");
        var sections = Sections(template.Arguments);
        foreach (var section in sections)
        {
            var tcp = section.Any(a => a.StartsWith("--filter-tcp="));
            var udp = section.Any(a => a.StartsWith("--filter-udp="));
            var isVoice = section.Contains("--filter-l7=discord,stun");
            if (!tcp && !udp) continue;
            var replacement = tcp ? (section.Any(a => a.EndsWith("lists/discord.txt")) ? discord : youtube)
                : isVoice ? voice : quic;
            if (replacement == null) continue;
            section.RemoveAll(a => a.StartsWith("--lua-desync="));section.AddRange(replacement);
        }
        var args = sections.SelectMany((section, index) => index == 0 ? section : new[] { "--new" }.Concat(section)).ToArray();
        var profile = new CommunityProfile($"online.asterlike.{key}.{OnlineZapretCatalog.ArgumentHash(args)}", name,
            $"{OnlineZapretCatalog.AsterlikeRepository} · {commit[..7]} · MIT", description[..Math.Min(description.Length, 420)] + " · Область применения SOL: Discord/YouTube.", args);
        if (!OnlineZapretCatalog.ValidProfile(profile)) throw new InvalidDataException("Стратегия требует новых параметров/компонентов: " + string.Join(", ", OnlineZapretCatalog.UnsupportedArguments(args)));
        return profile;
    }
    public static AsterlikeImport Parse(string presetsSource, string candidatesSource, string commit)
    {
        if (!Regex.IsMatch(commit, "^[a-f0-9]{40}$")) throw new InvalidDataException("Некорректная версия Asterlike.");
        var presets = Root(presetsSource);var candidates = Root(candidatesSource);
        CheckBuilder(presets, "PresetService", "Combo", "BuildComboArgs");
        CheckBuilder(candidates, "ComboStrategyCatalog", "Build");
        var profiles = new List<CommunityProfile>();var skipped = 0;var reasons = new List<string>();
        var combos = Method(presets, "BuiltIns").DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Where(i => i.Expression is IdentifierNameSyntax n && n.Identifier.ValueText == "Combo").ToArray();
        if (combos.Length is 0 or > 64) throw new InvalidDataException("Неожиданный размер списка комбо Asterlike.");
        foreach (var combo in combos)
        {
            try
            {
                var arguments = combo.ArgumentList.Arguments;
                var named = arguments.Where(a => a.NameColon != null).ToDictionary(a => a.NameColon!.Name.Identifier.ValueText, a => a.Expression);
                if (named.TryGetValue("discordFilter", out var filter) && Text(filter) != "{HOSTLIST:discord}") throw new InvalidDataException("Неподдерживаемая область стратегии.");
                var name = Text(arguments[0].Expression);
                var key = "combo-" + CatalogFormat.Hash(name)[..12];
                profiles.Add(Build(key, name, Text(arguments[1].Expression), commit,
                    Array(named["discordTls"], presets), Array(named["youtubeTls"], presets),
                    ["--lua-desync=fake:blob=quic_google:repeats=11"],
                    named.TryGetValue("voiceDesync", out var voice) ? Array(voice, presets) : null));
            }
            catch (Exception e) when (e is InvalidDataException or KeyNotFoundException or ArgumentException) { skipped++;reasons.Add(e.Message); }
        }
        var list = candidates.DescendantNodes().OfType<PropertyDeclarationSyntax>().SingleOrDefault(p => p.Identifier.ValueText == "All")
            ?? throw new InvalidDataException("Изменился формат кандидатов Asterlike.");
        var entries = list.DescendantNodes().OfType<ImplicitObjectCreationExpressionSyntax>().ToArray();
        if (entries.Length is 0 or > 128) throw new InvalidDataException("Неожиданный размер списка кандидатов Asterlike.");
        foreach (var entry in entries)
        {
            try
            {
                var arguments = entry.ArgumentList.Arguments;
                var name = Text(arguments[0].Expression);
                if (arguments[1].Expression is not InvocationExpressionSyntax call || call.Expression is not IdentifierNameSyntax n || n.Identifier.ValueText != "Build")
                    throw new InvalidDataException("Неизвестный формат кандидата.");
                var tls = Array(call.ArgumentList.Arguments[0].Expression, candidates);
                var quic = Array(call.ArgumentList.Arguments[1].Expression, candidates);
                profiles.Add(Build("candidate-" + CatalogFormat.Hash(name)[..12], "Кандидат · " + name,
                    "Вариант из каталога автоподбора Asterlike. Проверяй отдельно сайт, видео и голос.", commit, tls, tls, quic, null));
            }
            catch (Exception e) when (e is InvalidDataException or ArgumentException) { skipped++;reasons.Add(e.Message); }
        }
        // Standalone new Preset objects are deliberately not inferred as combos.
        skipped += Method(presets, "BuiltIns").DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Count(n => n.Type.ToString() == "Preset");
        if (profiles.Count == 0) throw new InvalidDataException("Нет совместимых стратегий Asterlike.");
        return new(profiles.ToArray(), skipped, reasons.ToArray());
    }
}
