using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DbvoStudio.Core.Grunts;

/// <summary>What planning a PPA export needs to know besides the project: the other installed voice configs.</summary>
public sealed class PpaContext
{
    /// <summary>Whether a plugin (by file name) is ESL-flagged, where it can be read (null: not found).</summary>
    public Func<string, bool?>? IsLight { get; set; }
    /// <summary>Other voice configs found in the PPA folder (outside the output folder): the .toml path and its Sounds paths.</summary>
    public List<(string Toml, List<string> Sounds)> Others { get; } = new();
}

/// <summary>A voice config read from a PPA .toml.</summary>
public sealed class PpaConfig
{
    public double MasterVolume { get; set; } = 1.0;
    public List<string> Inherits { get; set; } = new();
    public List<(PpaPreset Preset, List<string> Sounds)> Presets { get; } = new();
    public List<string> Problems { get; } = new();
}

/// <summary>
/// PPA (Penetration Physics) voice packs: the built-in groups, the .toml voice config (read and written) and the plan.
/// The format is PPA's own (SKSE\Plugins\ppa-voice-configs\&lt;name&gt;.toml); PPA is in beta and changed it in 0.0.39.
/// </summary>
public static partial class PpaCatalog
{
    public const string ConfigFolder = @"SKSE\Plugins\ppa-voice-configs";
    public const string PlayerBaseId = "Skyrim.esm|000007";
    public static readonly string[] Sites = { "Vagina", "Anus", "Mouth", "HandL", "HandR", "Hands" };
    public static readonly string[] ContextValues = { "Vaginal", "Anal", "Oral", "Aggressive", "FemDom", "Loving", "Dirty", "Boobjob", "Handjob", "Footjob", "Masturbation" };
    public static readonly string[] TriggerTypes = { "Interval", "Speed", "Random", "Ejaculate", "CumInVagina", "CumInAnus", "CumInMouth", "CumOnBody" };
    public static readonly string[] Roles = { "Auto", "Penetrated", "Penetrating" };

    public static PpaPreset DefaultPreset() => new() { Priority = 50, Triggers = { new PpaTrigger { Type = "Interval", Interval = 2, RandomChance = 50 } } };

    private static PpaPreset P(int prio, string[]? sites = null, string[]? contexts = null, double? sMin = null, double? sMax = null, params PpaTrigger[] t) =>
        new() { Priority = prio, PenetratedSites = sites?.ToList() ?? new(), Contexts = contexts?.ToList() ?? new(), SpeedMin = sMin, SpeedMax = sMax, Triggers = t.ToList() };

    private static GruntEventDef G(string folder, string cat, string label, string desc, bool spoken, PpaPreset preset)
    {
        preset.Name = folder;
        return new GruntEventDef { Id = "ppa:" + folder, Target = GruntTargets.Ppa, Category = cat, Label = label, Description = desc, Kind = "pool", Folder = folder, Spoken = spoken, Origin = "built-in", Ppa = preset };
    }

    /// <summary>
    /// The groups a PPA voice pack usually has, with settings taken from the Vaelira example pack (PPA 0.0.41). Every
    /// setting can be changed per project.
    /// </summary>
    public static List<GruntEventDef> BuiltInEvents()
    {
        string[] vaAn = { "Vagina", "Anus", "!Mouth" };
        var speedCalm = new PpaTrigger { Type = "Speed", SpeedRange = new() { 1.0, 24.5 }, Gap = new() { 0.5, 0.1 }, RandomChance = 100, MinDelay = 0.1 };
        var speedHard = new PpaTrigger { Type = "Speed", SpeedRange = new() { 24.5, 100.0 }, Gap = new() { 0.2, 0.0 }, RandomChance = 100, MinDelay = 0.1 };
        var moanCalm = P(20, vaAn, null, 1.0, 24.5, speedCalm); moanCalm.DepthMin = 2.5; moanCalm.DepthMax = 100;
        var moanHard = P(22, vaAn, null, 24.5, null, speedHard); moanHard.DepthMin = 2.5; moanHard.DepthMax = 100;
        PpaTrigger Interval(double s, double? chance = null, double? minDelay = null) => new() { Type = "Interval", Interval = s, RandomChance = chance, MinDelay = minDelay };
        PpaTrigger Cum(string type) => new() { Type = type, Delay = 3.0, RandomChance = 100 };
        return new List<GruntEventDef>
        {
            G("moan_calm", "Moans", "Calm moans", "While penetrated at a slow speed (PPA speed 1 to 24.5): a moan with each stroke.", false, moanCalm),
            G("moan_hard", "Moans", "Hard moans", "While penetrated at a high speed (PPA speed 24.5 and up).", false, moanHard),
            G("breathing", "Breathing", "Breathing (hands)", "During a handjob: a breath every 5 seconds.", false, P(9, new[] { "HandL", "HandR", "!Mouth" }, null, null, null, Interval(5, null, 1))),
            G("gag_calm", "Gagging", "Gagging, slow", "Mouth penetrated at a slow speed.", false, P(22200, new[] { "Mouth" }, null, 1.0, 24.5, new PpaTrigger { Type = "Speed", SpeedRange = new() { 1.0, 24.5 }, Gap = new() { 1.2, 0.2 }, RandomChance = 100 })),
            G("gag_hard", "Gagging", "Gagging, fast", "Mouth penetrated at a high speed.", false, P(22300, new[] { "Mouth" }, null, 24.5, null, new PpaTrigger { Type = "Speed", SpeedRange = new() { 24.5, 100.0 }, Gap = new() { 0.3, 0.0 }, RandomChance = 100 })),
            G("talk", "Talk", "Talk", "Words during sex that isn't aggressive: checked every 1.5 s, 45% chance.", true, P(50, vaAn, new[] { "!Aggressive" }, null, null, Interval(1.5, 45))),
            G("talk_vaginal", "Talk", "Talk, vaginal", "Words during vaginal sex that isn't aggressive: checked every second, 35% chance.", true, P(60, new[] { "Vagina", "!Anus", "!Mouth", "!HandL", "!HandR" }, new[] { "Vaginal", "!Aggressive" }, null, null, Interval(1, 35, 1))),
            G("talk_anal", "Talk", "Talk, anal", "Words during anal sex that isn't aggressive: checked every second, 35% chance.", true, P(60, new[] { "!Vagina", "Anus", "!Mouth", "!HandL", "!HandR" }, new[] { "Anal", "!Aggressive" }, null, null, Interval(1, 35, 1))),
            G("talk_handjob", "Talk", "Talk, handjob", "Words during a handjob: a 10% chance each second.", true, P(12, new[] { "!Vagina", "!Anus", "!Mouth", "HandL", "HandR" }, new[] { "Handjob" }, null, null, new PpaTrigger { Type = "Random", RandomChance = 10, MinDelay = 1 })),
            G("talk_aggressive", "Talk", "Talk, aggressive", "Words during aggressive sex: checked every second, 50% chance.", true, P(30, new[] { "Vagina", "!Anus", "!Mouth" }, new[] { "Aggressive" }, null, null, Interval(1, 50, 1))),
            G("talk_aggressive_anal", "Talk", "Talk, aggressive anal", "Words during aggressive anal sex: checked every second, 50% chance.", true, P(30, new[] { "!Vagina", "Anus", "!Mouth", "!HandL", "!HandR" }, new[] { "Aggressive" }, null, null, Interval(1, 50, 1))),
            G("cum_mouth", "Cum reactions", "Cum in mouth", "3 seconds after cum in the mouth.", true, P(9999, null, null, null, null, Cum("CumInMouth"))),
            G("cum_anus", "Cum reactions", "Cum in anus", "3 seconds after cum in the anus.", true, P(9999, null, null, null, null, Cum("CumInAnus"))),
            G("cum_vagina", "Cum reactions", "Cum in vagina", "3 seconds after cum in the vagina.", true, P(9999, null, null, null, null, Cum("CumInVagina"))),
            G("cum_body", "Cum reactions", "Cum on body", "3 seconds after cum on the body.", true, P(9999, null, null, null, null, Cum("CumOnBody"))),
            G("orgasm", "Orgasm", "Orgasm", "When PPA's Ejaculate trigger fires.", false, P(9999, null, null, null, null, new PpaTrigger { Type = "Ejaculate", RandomChance = 100 })),
        };
    }

    public static PpaPreset Clone(PpaPreset p) =>
        System.Text.Json.JsonSerializer.Deserialize<PpaPreset>(System.Text.Json.JsonSerializer.Serialize(p, Projects.Library.Json), Projects.Library.Json)!;

    /// <summary>The settings a group exports with: the project's own, or the group's defaults.</summary>
    public static PpaPreset PresetFor(GruntProject p, GruntEventDef ev) =>
        p.Ppa.Presets.TryGetValue(ev.Id, out var own) ? own : ev.Ppa != null ? Clone(ev.Ppa) : DefaultPreset();

    [GeneratedRegex(@"[^a-z0-9_-]+")] private static partial Regex NotStem();
    [GeneratedRegex(@"^[A-Za-z0-9_-]+$")] private static partial Regex PackChars();

    /// <summary>The file name start of a group's WAVs: its folder in lower case (moan_calm-01.wav).</summary>
    public static string Stem(string folder) => NotStem().Replace(folder.ToLowerInvariant(), "_").Trim('_') is { Length: > 0 } s ? s : "voice";

    public static bool ValidPackName(string s) => PackChars().IsMatch(s);

    // ------------------------------------------------------------------ TOML (the part of TOML PPA's configs use)

    /// <summary>
    /// Reads TOML into nested dictionaries: tables, arrays of tables, strings (basic and literal), integers, floats,
    /// booleans and arrays (trailing commas and line breaks allowed). Enough for PPA's voice configs.
    /// </summary>
    public static Dictionary<string, object?> ParseToml(string text, List<string> problems)
    {
        var root = new Dictionary<string, object?>(StringComparer.Ordinal);
        var current = root;
        var lines = text.Replace("\r", "").Split('\n');
        for (int n = 0; n < lines.Length; n++)
        {
            var line = StripComment(lines[n]).Trim().TrimStart('﻿');
            if (line.Length == 0) continue;
            if (line.StartsWith("[[") && line.EndsWith("]]"))
            {
                current = Table(root, line[2..^2].Trim(), true);
                continue;
            }
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                current = Table(root, line[1..^1].Trim(), false);
                continue;
            }
            int eq = line.IndexOf('=');
            if (eq <= 0) { problems.Add($"Line {n + 1} isn't understood: {line}"); continue; }
            var key = line[..eq].Trim().Trim('"', '\'');
            var val = line[(eq + 1)..].Trim();
            // An array can go over several lines.
            while (val.StartsWith('[') && Depth(val) > 0 && n + 1 < lines.Length) val += " " + StripComment(lines[++n]).Trim();
            int pos = 0;
            try { current[key] = Value(val, ref pos, 0); }
            catch (FormatException e) { problems.Add($"Line {n + 1} ({key}): {e.Message}"); }
        }
        return root;
    }

    private static int Depth(string s)
    {
        int d = 0; bool str = false; char q = '\0';
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (str) { if (c == '\\' && q == '"') i++; else if (c == q) str = false; continue; }
            if (c is '"' or '\'') { str = true; q = c; }
            else if (c == '[') d++;
            else if (c == ']') d--;
        }
        return d;
    }

    private static string StripComment(string s)
    {
        bool str = false; char q = '\0';
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (str) { if (c == '\\' && q == '"') i++; else if (c == q) str = false; continue; }
            if (c is '"' or '\'') { str = true; q = c; }
            else if (c == '#') return s[..i];
        }
        return s;
    }

    private static Dictionary<string, object?> Table(Dictionary<string, object?> root, string header, bool arrayOfTables)
    {
        var parts = header.Split('.').Select(x => x.Trim().Trim('"')).ToList();
        var cur = root;
        for (int i = 0; i < parts.Count; i++)
        {
            bool last = i == parts.Count - 1;
            if (last && arrayOfTables)
            {
                if (!cur.TryGetValue(parts[i], out var existing) || existing is not List<object?> list) { list = new List<object?>(); cur[parts[i]] = list; }
                var t = new Dictionary<string, object?>(StringComparer.Ordinal);
                list.Add(t);
                return t;
            }
            if (cur.TryGetValue(parts[i], out var v))
            {
                if (v is List<object?> l && l.Count > 0 && l[^1] is Dictionary<string, object?> lastT) { cur = lastT; continue; }
                if (v is Dictionary<string, object?> d) { cur = d; continue; }
            }
            var nt = new Dictionary<string, object?>(StringComparer.Ordinal);
            cur[parts[i]] = nt;
            cur = nt;
        }
        return cur;
    }

    /// <summary>Lists inside lists this deep are refused (a broken or hostile file can't run the reader out of stack).</summary>
    private const int MaxDepth = 16;

    private static object? Value(string s, ref int i, int depth)
    {
        if (depth > MaxDepth) throw new FormatException($"lists nested more than {MaxDepth} deep");
        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        if (i >= s.Length) throw new FormatException("no value");
        char c = s[i];
        if (c == '"')
        {
            var sb = new StringBuilder();
            for (i++; i < s.Length; i++)
            {
                if (s[i] == '"') { i++; return sb.ToString(); }
                if (s[i] == '\\' && i + 1 < s.Length)
                {
                    i++;
                    if (s[i] == 'u' && i + 4 < s.Length && int.TryParse(s.AsSpan(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code)) { sb.Append((char)code); i += 4; continue; }
                    sb.Append(s[i] switch { 'n' => '\n', 't' => '\t', 'r' => '\r', 'b' => '\b', 'f' => '\f', '"' => '"', '\\' => '\\', _ => s[i] });
                }
                else sb.Append(s[i]);
            }
            throw new FormatException("a text without its closing quote");
        }
        if (c == '\'')
        {
            int end = s.IndexOf('\'', i + 1);
            if (end < 0) throw new FormatException("a text without its closing quote");
            var v = s[(i + 1)..end];
            i = end + 1;
            return v;
        }
        if (c == '[')
        {
            var list = new List<object?>();
            i++;
            while (true)
            {
                while (i < s.Length && (char.IsWhiteSpace(s[i]) || s[i] == ',')) i++;
                if (i >= s.Length) throw new FormatException("a list without its closing ]");
                if (s[i] == ']') { i++; return list; }
                list.Add(Value(s, ref i, depth + 1));
            }
        }
        int start = i;
        while (i < s.Length && s[i] != ',' && s[i] != ']' && !char.IsWhiteSpace(s[i])) i++;
        var tok = s[start..i];
        if (tok == "true") return true;
        if (tok == "false") return false;
        var t = tok.Replace("_", "");
        if (long.TryParse(t, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l)) return l;
        if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return d;
        throw new FormatException($"\"{tok}\" isn't a value this tool reads");
    }

    /// <summary>A value written as TOML.</summary>
    public static string TomlValue(object? v) => v switch
    {
        null => "\"\"",
        string s => "\"" + Escape(s) + "\"",
        bool b => b ? "true" : "false",
        long or int => Convert.ToInt64(v, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
        double d => Num(d),
        IEnumerable<object?> list => "[" + string.Join(", ", list.Select(TomlValue)) + "]",
        _ => "\"" + Escape(v.ToString() ?? "") + "\"",
    };

    /// <summary>A TOML basic string's inside: backslash, quote, line breaks, tabs and other control characters escaped.</summary>
    public static string Escape(string s)
    {
        var sb = new StringBuilder(s.Length + 8);
        foreach (var c in s)
            sb.Append(c switch
            {
                '\\' => "\\\\", '"' => "\\\"", '\n' => "\\n", '\r' => "\\r", '\t' => "\\t", '\b' => "\\b", '\f' => "\\f",
                _ when c < 0x20 || c == 0x7F => "\\u" + ((int)c).ToString("X4", CultureInfo.InvariantCulture),
                _ => c.ToString(),
            });
        return sb.ToString();
    }

    /// <summary>A float as TOML writes it: always with a decimal point (1.0, 24.5).</summary>
    public static string Num(double d) => d.ToString("0.0###", CultureInfo.InvariantCulture);

    private static double? D(object? v) => v switch { long l => l, double d => d, int i => i, _ => null };
    private static List<string> Strs(object? v) => v is List<object?> l ? l.OfType<string>().ToList() : v is string s ? new List<string> { s } : new List<string>();
    private static List<double> Nums(object? v) => v is List<object?> l ? l.Select(D).Where(x => x != null).Select(x => x!.Value).ToList() : new List<double>();

    /// <summary>Reads a PPA voice config: its settings and every preset with its Sounds paths.</summary>
    public static PpaConfig ReadConfig(string text)
    {
        var cfg = new PpaConfig();
        var doc = ParseToml(text, cfg.Problems);
        if (doc.TryGetValue("Settings", out var st) && st is Dictionary<string, object?> settings && D(settings.GetValueOrDefault("MasterVolume")) is { } mv) cfg.MasterVolume = mv;
        cfg.Inherits = Strs(doc.GetValueOrDefault("Inherits"));
        if (doc.GetValueOrDefault("VoicePreset") is not List<object?> presets) { cfg.Problems.Add("The file has no [[VoicePreset]]."); return cfg; }
        foreach (var item in presets.OfType<Dictionary<string, object?>>())
        {
            var p = new PpaPreset { Name = item.GetValueOrDefault("Name") as string ?? "", Priority = (int)(D(item.GetValueOrDefault("Priority")) ?? 0) };
            var sounds = Strs(item.GetValueOrDefault("Sounds"));
            if (item.GetValueOrDefault("Predicates") is Dictionary<string, object?> pr)
                foreach (var (k, v) in pr)
                    switch (k)
                    {
                        case "Sex": p.Sex = Nums(v).Select(x => (int)x).ToList(); break;
                        case "BaseIDs": p.BaseIds = Strs(v); break;
                        case "VoiceTypes": p.VoiceTypes = Strs(v); break;
                        case "Races": p.Races = Strs(v); break;
                        case "PenetratedSites": p.PenetratedSites = Strs(v); break;
                        case "PenetratingSites": p.PenetratingSites = Strs(v); break;
                        case "Contexts": p.Contexts = Strs(v); break;
                        case "Role": p.Role = v as string ?? ""; break;
                        case "SpeedMin": p.SpeedMin = D(v); break;
                        case "SpeedMax": p.SpeedMax = D(v); break;
                        case "PenetrationDepthMin": p.DepthMin = D(v); break;
                        case "PenetrationDepthMax": p.DepthMax = D(v); break;
                        case "PenisGirthMin": p.GirthMin = D(v); break;
                        case "PenisGirthMax": p.GirthMax = D(v); break;
                        case "HasPenis": p.HasPenis = v as bool?; break;
                        default: p.ExtraPredicates.Add($"{k} = {TomlValue(v)}"); break;
                    }
            if (item.GetValueOrDefault("Triggers") is List<object?> triggers)
                foreach (var tr in triggers.OfType<Dictionary<string, object?>>())
                {
                    var t = new PpaTrigger { Type = tr.GetValueOrDefault("Type") as string ?? "" };
                    foreach (var (k, v) in tr)
                        switch (k)
                        {
                            case "Type": break;
                            case "Interval": t.Interval = D(v); break;
                            case "SpeedRange": t.SpeedRange = Nums(v); break;
                            case "Gap": t.Gap = Nums(v); break;
                            case "Site": t.Site = v as string ?? ""; break;
                            case "Role": t.Role = v as string ?? ""; break;
                            case "RandomChance": t.RandomChance = D(v); break;
                            case "MinDelay": t.MinDelay = D(v); break;
                            case "Delay": t.Delay = D(v); break;
                            default: t.Extra.Add($"{k} = {TomlValue(v)}"); break;
                        }
                    p.Triggers.Add(t);
                }
            foreach (var (k, v) in item.Where(kv => kv.Key is not ("Name" or "Priority" or "Sounds" or "Predicates" or "Triggers")))
                cfg.Problems.Add($"{p.Name}: the setting {k} isn't one this tool knows; it is left out.");
            cfg.Presets.Add((p, sounds));
        }
        return cfg;
    }

    /// <summary>One preset as TOML.</summary>
    public static void WritePreset(StringBuilder sb, PpaPreset p, string name, IReadOnlyList<string> sounds)
    {
        string Arr(IEnumerable<string> xs) => "[" + string.Join(", ", xs.Select(x => TomlValue(x))) + "]";
        sb.Append("[[VoicePreset]]\r\n");
        sb.Append("Name = ").Append(TomlValue(name)).Append("\r\n");
        sb.Append("Priority = ").Append(p.Priority.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        sb.Append("Sounds = ").Append(Arr(sounds)).Append("\r\n");
        var pr = new List<string>();
        if (p.Sex.Count > 0) pr.Add("Sex = [" + string.Join(", ", p.Sex) + "]");
        if (p.BaseIds.Count > 0) pr.Add("BaseIDs = " + Arr(p.BaseIds));
        if (p.VoiceTypes.Count > 0) pr.Add("VoiceTypes = " + Arr(p.VoiceTypes));
        if (p.Races.Count > 0) pr.Add("Races = " + Arr(p.Races));
        if (p.PenetratedSites.Count > 0) pr.Add("PenetratedSites = " + Arr(p.PenetratedSites));
        if (p.PenetratingSites.Count > 0) pr.Add("PenetratingSites = " + Arr(p.PenetratingSites));
        if (p.Contexts.Count > 0) pr.Add("Contexts = " + Arr(p.Contexts));
        if (p.Role.Length > 0) pr.Add("Role = " + TomlValue(p.Role));
        if (p.SpeedMin is { } a) pr.Add("SpeedMin = " + Num(a));
        if (p.SpeedMax is { } b) pr.Add("SpeedMax = " + Num(b));
        if (p.DepthMin is { } c) pr.Add("PenetrationDepthMin = " + Num(c));
        if (p.DepthMax is { } e) pr.Add("PenetrationDepthMax = " + Num(e));
        if (p.GirthMin is { } f) pr.Add("PenisGirthMin = " + Num(f));
        if (p.GirthMax is { } g) pr.Add("PenisGirthMax = " + Num(g));
        if (p.HasPenis is { } h) pr.Add("HasPenis = " + (h ? "true" : "false"));
        pr.AddRange(p.ExtraPredicates);
        if (pr.Count > 0)
        {
            sb.Append("\r\n[VoicePreset.Predicates]\r\n");
            foreach (var x in pr) sb.Append(x).Append("\r\n");
        }
        foreach (var t in p.Triggers)
        {
            sb.Append("\r\n[[VoicePreset.Triggers]]\r\n");
            sb.Append("Type = ").Append(TomlValue(t.Type)).Append("\r\n");
            if (t.Interval is { } iv) sb.Append("Interval = ").Append(Num(iv)).Append("\r\n");
            if (t.SpeedRange.Count > 0) sb.Append("SpeedRange = [").Append(string.Join(", ", t.SpeedRange.Select(Num))).Append("]\r\n");
            if (t.Gap.Count > 0) sb.Append("Gap = [").Append(string.Join(", ", t.Gap.Select(Num))).Append("]\r\n");
            if (t.Site.Length > 0) sb.Append("Site = ").Append(TomlValue(t.Site)).Append("\r\n");
            if (t.Role.Length > 0) sb.Append("Role = ").Append(TomlValue(t.Role)).Append("\r\n");
            if (t.Delay is { } dl) sb.Append("Delay = ").Append(Num(dl)).Append("\r\n");
            if (t.RandomChance is { } rc) sb.Append("RandomChance = ").Append(Num(rc)).Append("\r\n");
            if (t.MinDelay is { } md) sb.Append("MinDelay = ").Append(Num(md)).Append("\r\n");
            foreach (var x in t.Extra) sb.Append(x).Append("\r\n");
        }
        sb.Append("\r\n");
    }

    /// <summary>"Sound\Fx\pack\group\file-*.wav" → the folder (Data-relative) and the file pattern.</summary>
    public static (string Folder, string Pattern) SplitSounds(string sounds)
    {
        var s = sounds.Replace('/', '\\').TrimStart('\\');
        int i = s.LastIndexOf('\\');
        return i < 0 ? ("", s) : (s[..i], s[(i + 1)..]);
    }

    /// <summary>The files a Sounds path names (one * wildcard), in PPA's alphabetical order. <paramref name="data"/> is the folder holding Sound.</summary>
    public static List<string> ResolveSounds(string data, string sounds)
    {
        var (folder, pattern) = SplitSounds(sounds);
        var dir = Path.Combine(data, GruntService.Native(folder));
        if (!Directory.Exists(dir))
        {
            // Any case: walk the path folder by folder.
            dir = data;
            foreach (var part in folder.Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                var next = Directory.Exists(dir) ? Directory.EnumerateDirectories(dir).FirstOrDefault(d => Path.GetFileName(d).Equals(part, StringComparison.OrdinalIgnoreCase)) : null;
                if (next == null) return new List<string>();
                dir = next;
            }
        }
        var rx = new Regex("^" + Regex.Escape(pattern).Replace("\\*", ".*") + "$", RegexOptions.IgnoreCase);
        return Directory.EnumerateFiles(dir).Where(f => rx.IsMatch(Path.GetFileName(f))).OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The voice configs (.toml) under a PPA install or MO2's mods folder (the folder itself or each folder in it).</summary>
    public static List<string> FindConfigs(string folder, string? exclude)
    {
        var list = new List<string>();
        if (!Directory.Exists(folder)) return list;
        var ex = string.IsNullOrWhiteSpace(exclude) ? null : Path.GetFullPath(exclude).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        void Try(string dir)
        {
            var d = Path.Combine(dir, "SKSE", "Plugins", "ppa-voice-configs");
            if (!Directory.Exists(d)) return;
            foreach (var f in Directory.EnumerateFiles(d, "*.toml"))
                if (ex == null || !Path.GetFullPath(f).StartsWith(ex, StringComparison.OrdinalIgnoreCase)) list.Add(f);
        }
        Try(folder);
        // MO2's mods folder: only the mods the selected profile switches on (all folders when the profile can't be read).
        foreach (var d in Mo2Profile.ModFolders(folder, Mo2Profile.For(folder))) { try { Try(d); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
        return list;
    }

    /// <summary>Where AccuratePenetration.dll is under the folder (itself or a folder in it), or null.</summary>
    public static string? FindDll(string folder)
    {
        if (!Directory.Exists(folder)) return null;
        foreach (var dir in new[] { folder }.Concat(Mo2Profile.ModFolders(folder, Mo2Profile.For(folder))))
        {
            var f = Path.Combine(dir, "SKSE", "Plugins", "AccuratePenetration.dll");
            if (File.Exists(f)) return f;
        }
        return null;
    }
}
