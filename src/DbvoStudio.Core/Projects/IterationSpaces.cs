using System.Text;
using System.Text.RegularExpressions;

namespace DbvoStudio.Core.Projects;

/// <summary>
/// Before 12.4.12, Iterations squeezed every double space when it wrote an &lt;Alias=…&gt; line out once per name
/// ("Delighted.  My name is &lt;Alias=Player&gt;." became "Delighted. My name is Alex."). DBVO names the file after the
/// in-game text, so those iterations got the wrong file names. This puts the topic text's spacing back: only the alias
/// is ever replaced.
/// </summary>
public static class IterationSpaces
{
    private static readonly Regex Alias = new(@"<Alias(?:\.(\w+))?\s*=\s*([^>]+?)\s*>", RegexOptions.IgnoreCase);
    private static readonly Regex DoubleSpace = new(@"\S\s{2,}\S");

    /// <summary>The text the iterations were made from: the edited line when it still has an alias, else the original.</summary>
    public static string BaseText(Phase1Line l) => l.Final is { } f && Alias.IsMatch(f) ? f : l.Original;

    /// <summary>
    /// The iteration as the topic text has it, or null when <paramref name="variant"/> isn't a squeezed iteration of
    /// <paramref name="baseText"/> (written by hand, or already right).
    /// </summary>
    public static string? Rebuild(string baseText, string variant)
    {
        var b = baseText.Trim();
        if (!DoubleSpace.IsMatch(Alias.Replace(b, "X")) || DoubleSpace.IsMatch(variant)) return null;
        var rx = new StringBuilder("^");
        var parts = new List<(bool IsAlias, string Text)>();
        int pos = 0;
        foreach (Match m in Alias.Matches(b))
        {
            parts.Add((false, b[pos..m.Index])); parts.Add((true, m.Value)); pos = m.Index + m.Length;
        }
        parts.Add((false, b[pos..]));
        foreach (var (isAlias, text) in parts)
        {
            if (isAlias) { rx.Append("(.+?)"); continue; }
            foreach (var chunk in Regex.Split(text, @"(\s+)"))
                rx.Append(chunk.Length > 0 && chunk.All(char.IsWhiteSpace) ? @"\s+" : Regex.Escape(chunk));
        }
        rx.Append('$');
        var match = Regex.Match(variant.Trim(), rx.ToString(), RegexOptions.Singleline);
        if (!match.Success) return null;
        var sb = new StringBuilder();
        int g = 1;
        foreach (var (isAlias, text) in parts) sb.Append(isAlias ? match.Groups[g++].Value : text);
        var fixedText = sb.ToString();
        return fixedText == variant ? null : fixedText;
    }

    /// <summary>Puts the spacing back in every squeezed iteration of a mod. Returns how many iterations changed.</summary>
    public static int Repair(Mod mod)
    {
        int n = 0;
        foreach (var l in mod.Plugins.SelectMany(p => p.Lines))
        {
            if (l.Variants.Count == 0) continue;
            var b = BaseText(l);
            for (int i = 0; i < l.Variants.Count; i++)
                if (Rebuild(b, l.Variants[i]) is { } f) { l.Variants[i] = f; n++; }
        }
        return n;
    }
}
