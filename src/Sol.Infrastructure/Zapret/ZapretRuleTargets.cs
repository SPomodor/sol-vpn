using System.Text;
using Sol.Core.Routing;

namespace Sol.Infrastructure.Zapret;

internal static class ZapretRuleTargets
{
    public static string? Canonical(IEnumerable<string> lines)
    {
        var values = lines.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (values.Length == 0) return null;
        if (values.Length > 50000) throw new InvalidOperationException("Для ZAPRET выберите не более 50 000 доменов.");
        foreach (var line in values)
        {
            var exact = line.StartsWith('^');
            var value = RuleInput.NormalizeValue(exact ? RouteKind.FullDomain : RouteKind.Domain, exact ? line[1..] : line);
            if (line != (exact ? "^" : "") + value) throw new InvalidOperationException("Некорректный домен ZAPRET.");
        }
        var text = string.Join('\n', values);
        if (Encoding.UTF8.GetByteCount(text) > 1000000) throw new InvalidOperationException("Слишком большой список ZAPRET.");
        return text;
    }
    internal static string? WriteHostList(string? text, string directory)
    {
        if (string.IsNullOrEmpty(text)) return null;
        if (text.Length > 1000000) throw new InvalidOperationException("Слишком большой список ZAPRET.");
        var canonical = Canonical(text.Split('\n')) ?? throw new InvalidOperationException("Пустой список ZAPRET.");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, CatalogFormat.Hash(canonical) + ".txt");
        if (!File.Exists(path) || File.ReadAllText(path) != canonical + "\n")
        {
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllText(temp, canonical + "\n", new UTF8Encoding(false));File.Move(temp, path, true); }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        return path;
    }
}
