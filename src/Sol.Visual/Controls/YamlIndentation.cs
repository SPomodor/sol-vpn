using System.Text.RegularExpressions;

namespace Sol.Visual;

internal sealed record YamlIndentEdit(int Start, int Length, string Text, int SelectionStart, int SelectionLength);

internal static class YamlIndentation
{
    public static YamlIndentEdit Create(string text, int start, int length, bool unindent)
    {
        start = Math.Clamp(start, 0, text.Length);length = Math.Clamp(length, 0, text.Length - start);
        if (length == 0 && !unindent) return new(start, 0, "  ", start + 2, 0);
        int LineStart(int position)
        {
            while (position > 0 && text[position - 1] is not ('\r' or '\n')) position--;
            return position;
        }
        var first = LineStart(start);
        var last = length == 0 ? start : start + length - 1;
        if (last > 0 && last < text.Length && text[last] == '\n' && text[last - 1] == '\r') last--;
        var end = LineStart(last);while (end < text.Length && text[end] is not ('\r' or '\n')) end++;
        var parts = Regex.Split(text[first..end], "(\r\n|\r|\n)");
        var firstRemoved = 0;
        for (var index = 0; index < parts.Length; index += 2)
        {
            if (!unindent) { parts[index] = "  " + parts[index];continue; }
            var remove = 0;while (remove < Math.Min(2, parts[index].Length) && parts[index][remove] == ' ') remove++;
            if (index == 0) firstRemoved = remove;
            parts[index] = parts[index][remove..];
        }
        var replacement = string.Concat(parts);
        return length == 0
            ? new(first, end - first, replacement, Math.Max(first, start - firstRemoved), 0)
            : new(first, end - first, replacement, first, replacement.Length);
    }
}
