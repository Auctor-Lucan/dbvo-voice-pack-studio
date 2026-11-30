using System.Text.RegularExpressions;

namespace DbvoStudio.Core.Grunts;

/// <summary>
/// When a folder is MO2's mods folder: the mods the instance's selected profile has switched on (modlist.txt), so scans of
/// the mods folder don't read switched-off mods. Read only; UTF-8 (MO2 writes its files in UTF-8).
/// </summary>
public sealed class Mo2Profile
{
    public string Name { get; init; } = "";
    public string ModList { get; init; } = "";
    public HashSet<string> Enabled { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The selected profile of the MO2 instance whose mods folder this is, or null (not a mods folder, or unreadable).</summary>
    public static Mo2Profile? For(string folder)
    {
        try
        {
            var full = Path.GetFullPath(folder).TrimEnd('\\', '/');
            var parent = Path.GetDirectoryName(full);
            if (parent == null) return null;
            var ini = Path.Combine(parent, "ModOrganizer.ini");
            if (!File.Exists(ini)) return null;
            var text = File.ReadAllText(ini, System.Text.Encoding.UTF8);
            // The mods folder may be set elsewhere (mod_directory); only the folder next to the ini counts here unless it says so.
            var modDir = Regex.Match(text, @"^mod_directory=(.+)$", RegexOptions.Multiline) is { Success: true } md ? md.Groups[1].Value.Trim() : "";
            if (modDir.Length > 0 && !modDir.StartsWith("%BASE_DIR%", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(Path.GetFullPath(modDir.Replace('/', '\\')).TrimEnd('\\'), full, StringComparison.OrdinalIgnoreCase)) return null;
            if (modDir.Length == 0 && !Path.GetFileName(full).Equals("mods", StringComparison.OrdinalIgnoreCase)) return null;
            var m = Regex.Match(text, @"^selected_profile=(?:@ByteArray\()?([^)\r\n]+)\)?\s*$", RegexOptions.Multiline);
            if (!m.Success) return null;
            var name = m.Groups[1].Value.Trim();
            var profDir = Regex.Match(text, @"^profiles_directory=(.+)$", RegexOptions.Multiline) is { Success: true } pd && !pd.Groups[1].Value.Trim().StartsWith("%BASE_DIR%", StringComparison.OrdinalIgnoreCase)
                ? pd.Groups[1].Value.Trim().Replace('/', '\\') : Path.Combine(parent, "profiles");
            var list = Path.Combine(profDir, name, "modlist.txt");
            if (!File.Exists(list)) return null;
            var enabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in File.ReadAllLines(list, System.Text.Encoding.UTF8))
            {
                var l = raw.TrimEnd();
                if (l.StartsWith('+')) enabled.Add(l[1..]);
            }
            return new Mo2Profile { Name = name, ModList = list, Enabled = enabled };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    /// <summary>The folders inside a mods folder that count: the profile's switched-on mods, or every folder when there is no profile.</summary>
    public static IEnumerable<string> ModFolders(string folder, Mo2Profile? profile)
    {
        foreach (var d in Directory.EnumerateDirectories(folder))
            if (profile == null || profile.Enabled.Contains(Path.GetFileName(d))) yield return d;
    }

    /// <summary>A stamp that changes when the profile's mod list changes (mods switched on or off).</summary>
    public string Stamp => File.Exists(ModList) ? File.GetLastWriteTimeUtc(ModList).Ticks.ToString() : "";
}
