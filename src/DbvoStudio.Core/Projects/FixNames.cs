using System.Security.Cryptography;
using DbvoStudio.Core.Plugins;
using DbvoStudio.Core.Text;

namespace DbvoStudio.Core.Projects;

/// <summary>A DBVO Fix plugin made earlier for a mod's plugin, under a name of the user's own.</summary>
public sealed record FixCandidate(string Name, List<string> Paths, int Lines, DateTime ModifiedUtc, bool StudioMade);

/// <summary>Texts an existing DBVO Fix plugin changes in game that the one the app would write now doesn't.</summary>
public sealed record FixLoss(string Path, List<string> Texts);

/// <summary>
/// The file name of a plugin's DBVO Fix. The app's own name is "DBVO Fix - &lt;plugin&gt;.esp"; a fix plugin released earlier under
/// another name can keep it (<see cref="ModPlugin.FixName"/>), so players don't end up with two.
/// </summary>
public static class FixNames
{
    private const string Author = "DBVO Studio";

    /// <summary>Written by this app (its header says so), not by hand.</summary>
    public static bool IsStudioMade(PluginFile p) =>
        p.HeaderSubrecords.Any(s => s.Type == "CNAM" && Encodings.Cp1252.GetString(s.Data).TrimEnd('\0') == Author);

    /// <summary>
    /// Fix plugins for this plugin in the given folders that don't have the app's name. A fix is made for the last of its masters;
    /// masters it only carries along (a patch's parent mod, Skyrim.esm) come before that.
    /// </summary>
    public static List<FixCandidate> Find(Mod mod, ModPlugin target, IEnumerable<string> folders)
    {
        var found = new Dictionary<string, FixCandidate>(StringComparer.OrdinalIgnoreCase);
        if (target.IsTopicFile) return new();
        var taken = mod.Plugins.Where(p => p != target).Select(p => p.FixFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in folders.Where(f => !string.IsNullOrWhiteSpace(f) && Directory.Exists(f)).Distinct(StringComparer.OrdinalIgnoreCase))
            foreach (var file in Directory.EnumerateFiles(folder, "*.es?").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(file);
                if (!name.EndsWith(".esp", StringComparison.OrdinalIgnoreCase) || taken.Contains(name)
                    || name.Equals(target.StudioFixFileName, StringComparison.OrdinalIgnoreCase) || name.Equals(target.FileName, StringComparison.OrdinalIgnoreCase)) continue;
                PluginFile fix;
                try { fix = PluginFile.Read(file); } catch { continue; } // not a plugin the app can read: not a candidate
                if (fix.Masters.Count == 0 || !fix.Masters[^1].Equals(target.FileName, StringComparison.OrdinalIgnoreCase)) continue;
                var dialogue = fix.Records.Where(r => r.Signature is "DIAL" or "INFO").ToList();
                if (dialogue.Count == 0 || dialogue.Any(r => (int)(r.FormId >> 24) >= fix.Masters.Count)) continue; // new records of its own: a patch, not a fix
                var time = File.GetLastWriteTimeUtc(file);
                if (found.TryGetValue(name, out var c))
                {
                    c.Paths.Add(file);
                    if (time > c.ModifiedUtc) found[name] = c with { ModifiedUtc = time };
                }
                else found[name] = new FixCandidate(name, new() { file }, Texts(fix).Count(), time, IsStudioMade(fix));
            }
        return found.Values.OrderByDescending(c => c.ModifiedUtc).ToList();
    }

    /// <summary>Null when the name can be used; otherwise what is wrong with it.</summary>
    public static string? Problem(Mod mod, ModPlugin target, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length <= 4 || !name.EndsWith(".esp", StringComparison.OrdinalIgnoreCase)) return "The name must end in .esp.";
        if (name != Path.GetFileName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "The name has a character Windows doesn't allow in file names.";
        if (name.StartsWith(' ')) return "The name starts with a space."; // a space before .esp is allowed: released plugins have it
        if (mod.Plugins.Any(p => p.FileName.Equals(name, StringComparison.OrdinalIgnoreCase))) return "That is the mod's own plugin.";
        if (mod.Plugins.Any(p => p != target && !p.IsTopicFile && p.FixFileName.Equals(name, StringComparison.OrdinalIgnoreCase))) return "Another plugin of this mod already uses that name.";
        return null;
    }

    /// <summary>
    /// What replacing an existing fix plugin would undo: texts it changes that the new one leaves as the mod wrote them.
    /// Nothing for a file this app wrote: there, a missing line is an edit the user took back.
    /// </summary>
    public static FixLoss? Loss(ModPlugin target, string existing)
    {
        if (!File.Exists(existing)) return null;
        var fix = PluginFile.Read(existing);
        if (IsStudioMade(fix)) return null;
        var source = PluginFile.Read(target.StoredFile);
        var own = source.Records.Where(r => r.Signature is "DIAL" or "INFO").ToDictionary(r => (r.Signature, r.FormId));
        var written = Phase1Service.FixEdits(target).Select(e => (e.Field == LineField.TopicText ? "DIAL" : "INFO", e.FormId)).ToHashSet();
        var lost = new List<string>();
        foreach (var (rec, text) in Texts(fix))
        {
            if (text.Contains("BROKEN LINE", StringComparison.Ordinal) || text.Contains("TOO LONG WILL CTD", StringComparison.Ordinal)) continue;
            var local = Phase1Service.MapFormId(rec.FormId, fix, source);
            if (local != null && written.Contains((rec.Signature, local.Value))) continue;
            if (local != null && own.TryGetValue((rec.Signature, local.Value), out var src))
            {
                var sub = src.Get(rec.Signature == "DIAL" ? "FULL" : "RNAM");
                // A localized plugin's text can't be compared without its strings: compare with the line Phase 1 read instead.
                var now = source.IsLocalized
                    ? target.Lines.FirstOrDefault(l => l.FormId == local.Value && (l.Field == LineField.TopicText) == (rec.Signature == "DIAL"))?.Original
                    : sub == null ? null : source.DecodeLString(sub.Data);
                if (now == text) continue; // only carried along, not changed
            }
            lost.Add(text);
        }
        return lost.Count == 0 ? null : new FixLoss(existing, lost);
    }

    private static IEnumerable<(PluginRecord Record, string Text)> Texts(PluginFile fix)
    {
        foreach (var r in fix.Records.Where(r => r.Signature is "DIAL" or "INFO"))
        {
            var sub = r.Get(r.Signature == "DIAL" ? "FULL" : "RNAM");
            var text = sub == null ? null : fix.DecodeLString(sub.Data);
            if (!string.IsNullOrEmpty(text)) yield return (r, text);
        }
    }

    /// <summary>
    /// Copy a fix plugin that is about to be replaced or deleted to backups\fix plugins\&lt;name&gt; (once per content, the newest 20 stay).
    /// </summary>
    public static void Keep(Library lib, string path, byte[]? replacement = null)
    {
        if (!File.Exists(path)) return;
        var old = File.ReadAllBytes(path);
        if (replacement != null && old.AsSpan().SequenceEqual(replacement)) return;
        var dir = Path.Combine(lib.Root, "backups", "fix plugins", Path.GetFileNameWithoutExtension(path).Trim().TrimEnd('.'));
        Directory.CreateDirectory(dir);
        var hash = Convert.ToHexString(SHA256.HashData(old))[..12];
        if (Directory.EnumerateFiles(dir, $"*{hash}.esp").Any()) return;
        File.WriteAllBytes(Path.Combine(dir, $"{DateTime.Now:yyyyMMdd-HHmmss} {hash}.esp"), old);
        foreach (var f in Directory.EnumerateFiles(dir, "*.esp").OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal).Skip(20)) { try { File.Delete(f); } catch { } }
    }
}
