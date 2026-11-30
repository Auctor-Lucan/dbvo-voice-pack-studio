using System.Text;
using System.Text.RegularExpressions;

namespace DbvoStudio.Core.Grunts;

/// <summary>PPA (Penetration Physics) voice packs: planning the export and importing an existing pack.</summary>
public static partial class GruntService
{
    /// <summary>
    /// The presets a group exports as, with the project's who-settings added to its own. PPA needs every predicate list of a
    /// preset to match (AND), but "these NPCs, these voice types or these races" means any of them (OR): so when more than
    /// one of the project's NPC lists is set, the group is written once per list (name_npcs, name_voicetypes, name_races).
    /// </summary>
    public static List<(string Suffix, PpaPreset Preset)> WithWho(GruntProject p, PpaPreset preset)
    {
        var w = p.Ppa;
        static List<string> Refs(IEnumerable<string> xs) => xs.Select(x => NormalizeFormRef(x) ?? x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        static List<string> Union(IEnumerable<string> a, IEnumerable<string> b) => a.Concat(b).Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        PpaPreset Base()
        {
            var c = PpaCatalog.Clone(preset);
            c.BaseIds = Refs(c.BaseIds); c.Races = Refs(c.Races);
            if (c.Sex.Count == 0)
            {
                string sex = w.Who == "player" ? p.Gender : w.Sex;
                if (sex == "female") c.Sex = new() { 1 };
                else if (sex == "male") c.Sex = new() { 0 };
            }
            return c;
        }
        if (w.Who == "player")
        {
            var c = Base();
            c.BaseIds = Union(new[] { PpaCatalog.PlayerBaseId }, c.BaseIds);
            return new() { ("", c) };
        }
        var lists = new List<(string Suffix, Action<PpaPreset> Apply)>();
        if (w.NpcIds.Count > 0) lists.Add(("_npcs", c => c.BaseIds = Union(Refs(w.NpcIds), c.BaseIds)));
        if (w.VoiceTypes.Count > 0) lists.Add(("_voicetypes", c => c.VoiceTypes = Union(w.VoiceTypes, c.VoiceTypes)));
        if (w.Races.Count > 0) lists.Add(("_races", c => c.Races = Union(Refs(w.Races), c.Races)));
        if (lists.Count == 0) return new() { ("", Base()) };
        if (lists.Count == 1) { var c = Base(); lists[0].Apply(c); return new() { ("", c) }; }
        return lists.Select(l => { var c = Base(); l.Apply(c); return (l.Suffix, c); }).ToList();
    }

    /// <summary>The whole .toml of a PPA project (only groups that have audio and aren't skipped get presets).</summary>
    public static string BuildPpaToml(GruntProject p, IEnumerable<(GruntEventDef Ev, int Lines)> groups)
    {
        var name = p.Ppa.PackName.Trim();
        var sb = new StringBuilder();
        sb.Append("# PPA voice config made with DBVO Studio (Player Grunts Tool): ").Append(p.Name.Replace("\r", " ").Replace("\n", " ")).Append("\r\n");
        if (p.Ppa.Inherits.Count > 0) sb.Append("Inherits = ").Append(PpaCatalog.TomlValue(p.Ppa.Inherits.Cast<object?>().ToList())).Append("\r\n");
        sb.Append("\r\n[Settings]\r\nMasterVolume = ").Append(PpaCatalog.Num(p.Ppa.MasterVolume)).Append("\r\n\r\n");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (ev, _) in groups)
        {
            var own = PpaCatalog.PresetFor(p, ev);
            var pn = own.Name.Trim().Length > 0 ? own.Name.Trim() : ev.Folder;
            var sounds = new[] { $@"Sound\Fx\{name}\{ev.Folder}\{PpaCatalog.Stem(ev.Folder)}-*.wav" };
            foreach (var (suffix, preset) in WithWho(p, own))
            {
                var baseName = pn + suffix;
                var unique = baseName; int i = 2;
                while (!names.Add(unique)) unique = baseName + "_" + i++;
                PpaCatalog.WritePreset(sb, preset, unique, sounds);
            }
        }
        return sb.ToString();
    }

    private static void PlanPpa(GruntProject p, List<(GruntEventDef Ev, GruntEventState St)> used, GruntCatalog cat, GruntExportPlan plan,
        Action<string, string?, string?> Err, Action<string, string?, string?> Warn, Action<string, string?> Info, AppTools tools, PpaContext ctx)
    {
        var w = p.Ppa;
        var name = w.PackName.Trim();
        int errorsBefore = plan.Issues.Count(i => i.Severity == "error");
        if (name.Length == 0) Err($"Set the pack name ({SetupPpa}): the .toml's name and the sound folder.", null, null);
        else if (!PpaCatalog.ValidPackName(name)) Err("The pack name may only have letters, digits, _ and -.", null, null);
        if (p.Audio.Format != "wav") Err("PPA plays WAV files: pick WAV in Setup & export → Audio.", null, null);
        if (w.Who is not ("player" or "npc")) Err($"Choose who the voice is for ({SetupPpa}).", null, null);
        foreach (var id in w.NpcIds.Concat(w.Races).Where(x => x.Trim().Length > 0 && NormalizeFormRef(x) == null)) Err($"\"{id}\" isn't a record reference: write it as Plugin|FormID, e.g. Skyrim.esm|013746.", null, null);
        foreach (var id in w.NpcIds.Concat(w.Races)) CheckLightRef(id, ctx.IsLight, t => Err(t, null, null), t => Info(t, null));
        foreach (var v in w.VoiceTypes.Where(x => x.Trim().Length > 0 && !ValidEditorId(x))) Err($"\"{v}\" isn't a voice type editor ID (letters, digits and _ only).", null, null);
        if (w.MasterVolume is < 0 or > 4) Err("The master volume must be between 0 and 4.", null, null);
        else if (w.MasterVolume == 0) Warn("The master volume is 0: every group plays silent.", null, null);
        if (plan.Issues.Count(i => i.Severity == "error") > errorsBefore) return;

        string soundRoot = $@"Sound\Fx\{name}";
        bool lip = w.WriteLip && tools.Lip;
        if (w.WriteLip && !tools.Lip) Warn("FaceFXWrapper or FonixData.cdf isn't set, so no .lip files are written.", null, null);
        var groups = new List<(GruntEventDef, int)>();
        foreach (var (ev, st) in used.Where(u => u.Ev.Kind == "pool"))
        {
            if (ev.Folder.Contains('\\') || !PpaCatalog.ValidPackName(ev.Folder.Replace(" ", "_"))) { Err($"{ev.Label}: the group's folder \"{ev.Folder}\" can't be a sound folder (letters, digits, _, - and spaces).", ev.Id, null); continue; }
            var preset = PpaCatalog.PresetFor(p, ev);
            if (preset.Triggers.Count == 0) Err($"{ev.Label}: give the group at least one trigger (when PPA plays it).", ev.Id, null);
            foreach (var t in preset.Triggers)
            {
                if (!PpaCatalog.TriggerTypes.Contains(t.Type)) Err($"{ev.Label}: \"{t.Type}\" isn't a PPA trigger type.", ev.Id, null);
                if (t.Type == "Interval" && t.Interval is not > 0) Err($"{ev.Label}: an Interval trigger needs its interval in seconds.", ev.Id, null);
                if (t.Type == "Speed" && t.SpeedRange.Count != 2) Err($"{ev.Label}: a Speed trigger needs a speed range (from and to).", ev.Id, null);
                if (t.Gap.Count is not (0 or 2)) Err($"{ev.Label}: the gap needs two numbers (at the low and at the high speed).", ev.Id, null);
                if (t.RandomChance is < 0 or > 100) Err($"{ev.Label}: the chance must be 0 to 100 %.", ev.Id, null);
                if (t.Delay is > 5) Err($"{ev.Label}: PPA allows a delay of 5 seconds at most.", ev.Id, null);
                if (t.Type == "Random" && t.RandomChance is null) Warn($"{ev.Label}: a Random trigger without a chance uses PPA's default (100 % each second).", ev.Id, null);
            }
            if (preset.SpeedMin is { } a && preset.SpeedMax is { } b && a > b) Err($"{ev.Label}: the lowest speed is above the highest.", ev.Id, null);
            foreach (var r in preset.BaseIds.Concat(preset.Races).Where(x => NormalizeFormRef(x) == null)) Err($"{ev.Label}: \"{r}\" isn't a record reference (Plugin|FormID).", ev.Id, null);
            foreach (var r in preset.BaseIds.Concat(preset.Races)) CheckLightRef(r, ctx.IsLight, t => Err($"{ev.Label}: {t}", ev.Id, null), t => Info($"{ev.Label}: {t}", ev.Id));
            var stem = PpaCatalog.Stem(ev.Folder);
            for (int i = 0; i < st.Lines.Count; i++)
            {
                var l = st.Lines[i];
                var rel = $@"{soundRoot}\{ev.Folder}\{stem}-{Number(i, st.Lines.Count)}.wav";
                plan.Files.Add(new PlannedFile { Rel = rel, Kind = "audio", Line = l, EventId = ev.Id, Format = "ppawav" });
                if (lip && Naming.SpokenText.StripTags(l.Text).Trim().Length > 0)
                    plan.Files.Add(new PlannedFile { Rel = Path.ChangeExtension(rel, ".lip"), Kind = "lip", Line = l, EventId = ev.Id, Format = "ppalip" });
            }
            groups.Add((ev, st.Lines.Count));
        }
        if (groups.Count == 0) return;
        plan.Files.Add(new PlannedFile { Rel = $@"{PpaCatalog.ConfigFolder}\{name}.toml", Kind = "config", Bytes = new UTF8Encoding(false).GetBytes(BuildPpaToml(p, groups)) });

        // Other installed packs: the same sound folder (PPA's wildcards would pick up each other's files) or the same config name.
        var mine = soundRoot + "\\";
        foreach (var (toml, sounds) in ctx.Others)
        {
            if (sounds.Any(s => s.Replace('/', '\\').TrimStart('\\').StartsWith(mine, StringComparison.OrdinalIgnoreCase)))
                Warn($"{toml} also uses the sound folder {soundRoot}: PPA would play that pack's files in your groups too. Give this pack another name.", null, null);
            if (Path.GetFileNameWithoutExtension(toml).Equals(name, StringComparison.OrdinalIgnoreCase))
                Warn($"{toml} has the same name as this pack's config ({name}.toml): only the one MO2 puts last is used.", null, null);
        }
        if (w.Who == "npc")
        {
            int kinds = (w.NpcIds.Count > 0 ? 1 : 0) + (w.VoiceTypes.Count > 0 ? 1 : 0) + (w.Races.Count > 0 ? 1 : 0);
            if (kinds == 0)
                Warn($"No NPC, voice type or race is set, so the groups play for every actor{(w.Sex is "female" or "male" ? " who is " + w.Sex : "")}, your player too (PPA has no documented way to leave the player out), unless a group has its own.", null, null);
            else if (kinds > 1)
                Info("Several NPC lists are set (NPCs, voice types, races): an NPC on any one of them gets the groups, so the export writes each group once per list.", null);
            if (w.NpcIds.Concat(w.Races).Any(x => (NormalizeFormRef(x) ?? x).Split('|')[0].EndsWith(".esl", StringComparison.OrdinalIgnoreCase)))
                Warn("A record from an .esl plugin: how PPA reads IDs of light plugins isn't confirmed. Test it in game.", null, null);
        }
        plan.Notes.Add($"{name}.toml in SKSE\\Plugins\\ppa-voice-configs, the WAV files (mono, 16-bit, 44.1 kHz, silence trimmed) under {soundRoot}. Keep them loose: PPA finds the files by wildcard, not in a BSA.");
        plan.Notes.Add("PPA is in beta and changed this format in 0.0.39; these files follow the voice configs of PPA 0.0.41. Check PPA's changelog after an update.");
    }

    // ------------------------------------------------------------------ import an existing PPA pack

    private static string Norm(string s) => Regex.Replace(s.ToLowerInvariant(), "[^a-z0-9]", "");

    /// <summary>Preset names common in PPA voice packs and the built-in group each one is.</summary>
    private static readonly Dictionary<string, string> PpaAliases = new(StringComparer.Ordinal)
    {
        ["moancalm"] = "moan_calm", ["moanmild"] = "moan_calm", ["moanslow"] = "moan_calm", ["moanhard"] = "moan_hard", ["moanfast"] = "moan_hard",
        ["hands"] = "breathing", ["breath"] = "breathing", ["breathing"] = "breathing",
        ["gag"] = "gag_calm", ["gag1"] = "gag_calm", ["gag2"] = "gag_hard",
        ["talk"] = "talk", ["talknormal"] = "talk", ["talkvaginal"] = "talk_vaginal", ["talkanal"] = "talk_anal", ["talkhandjob"] = "talk_handjob", ["aggressivetalkhand"] = "talk_handjob",
        ["aggressivetalk"] = "talk_aggressive", ["talkaggressive"] = "talk_aggressive", ["aggressivetalkanal"] = "talk_aggressive_anal", ["talkaggressiveanal"] = "talk_aggressive_anal",
        ["cuminmouth"] = "cum_mouth", ["cuminass"] = "cum_anus", ["cuminanus"] = "cum_anus", ["cuminpussy"] = "cum_vagina", ["cuminvagina"] = "cum_vagina", ["cumonbody"] = "cum_body",
        ["orgasm"] = "orgasm",
    };

    private static readonly Dictionary<string, string> PpaTriggerGroups = new(StringComparer.Ordinal)
    {
        ["CumInMouth"] = "cum_mouth", ["CumInAnus"] = "cum_anus", ["CumInVagina"] = "cum_vagina", ["CumOnBody"] = "cum_body", ["Ejaculate"] = "orgasm",
    };

    /// <summary>The built-in group a preset is (by its name, a common alias, or its one cum/orgasm trigger), or null.</summary>
    public static string? BuiltInFolderFor(PpaPreset preset)
    {
        var n = Norm(preset.Name);
        var builtIns = PpaCatalog.BuiltInEvents();
        if (builtIns.FirstOrDefault(e => Norm(e.Folder) == n || Norm(e.Label) == n) is { } byName) return byName.Folder;
        if (PpaAliases.TryGetValue(n, out var alias)) return alias;
        if (preset.Triggers.Count == 1 && PpaTriggerGroups.TryGetValue(preset.Triggers[0].Type, out var byTrigger) && !preset.Contexts.Contains("Aggressive")) return byTrigger;
        return null;
    }

    /// <summary>
    /// Reads a PPA voice pack (its .toml and the WAV files its Sounds paths name, under the same mod folder) into the
    /// project. A preset that is one of the built-in groups (by name, a common alias like Moancalm → Calm moans, or its one
    /// cum/orgasm trigger) goes into that group with the pack's settings; the others become groups of this project. The
    /// project's own settings (who speaks, voice, master volume, pack name) are kept; each group keeps the pack's own who-settings.
    /// Importing again reuses the groups it made and only adds files that aren't there yet; settings you changed are kept.
    /// </summary>
    public static (int Files, int Groups, List<string> Notes) ImportPpaPack(GruntProject p, GruntCatalog cat, string path)
    {
        if (p.Target != GruntTargets.Ppa) throw new InvalidOperationException("Only PPA projects import PPA voice packs.");
        var notes = new List<string>();
        string toml; string data;
        if (File.Exists(path)) { toml = path; data = DataOf(path); }
        else
        {
            var found = PpaCatalog.FindConfigs(path, null);
            if (found.Count == 0) throw new InvalidOperationException(@"No PPA voice config (SKSE\Plugins\ppa-voice-configs\*.toml) is in that folder.");
            if (found.Count > 1) notes.Add($"{found.Count} configs found; imported {Path.GetFileName(found[0])}. Import the others one by one (pick the .toml).");
            toml = found[0]; data = DataOf(toml);
        }
        var cfg = PpaCatalog.ReadConfig(File.ReadAllText(toml));
        notes.AddRange(cfg.Problems.Take(10));
        if (cfg.Presets.Count == 0) return (0, 0, notes);

        if (Math.Abs(cfg.MasterVolume - p.Ppa.MasterVolume) > 0.0001) notes.Add($"The pack's master volume is {PpaCatalog.Num(cfg.MasterVolume)}; this project keeps its own ({PpaCatalog.Num(p.Ppa.MasterVolume)}).");
        if (cfg.Inherits.Count > 0 && p.Ppa.Inherits.Count == 0) { p.Ppa.Inherits = cfg.Inherits; notes.Add($"Inherits ({string.Join(", ", cfg.Inherits)}) taken from the pack."); }
        if (p.Ppa.PackName.Trim().Length == 0) { p.Ppa.PackName = Regex.Replace(Path.GetFileNameWithoutExtension(toml), "[^A-Za-z0-9_-]+", "_"); notes.Add($"Pack name set to {p.Ppa.PackName} (it was empty)."); }
        bool packForPlayer = cfg.Presets.All(x => x.Preset.BaseIds.Any(b => (NormalizeFormRef(b) ?? b).Equals(PpaCatalog.PlayerBaseId, StringComparison.OrdinalIgnoreCase)));
        if (packForPlayer != (p.Ppa.Who == "player"))
            notes.Add($"The pack's presets are for {(packForPlayer ? "the player" : "NPCs")}; this project is set to {(p.Ppa.Who == "player" ? "your player" : "NPCs")}. Each group keeps the pack's own who-settings, and the project's are added to them.");

        int files = 0, groups = 0;
        var mapped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folders = new HashSet<string>(cat.Events.Select(e => e.Folder).Concat(p.Ppa.Groups.Select(g => g.Folder)), StringComparer.OrdinalIgnoreCase);
        foreach (var (preset, sounds) in cfg.Presets)
        {
            var srcFiles = sounds.SelectMany(s => PpaCatalog.ResolveSounds(data, s)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (srcFiles.Count == 0) notes.Add($"{preset.Name}: no files found for {string.Join(", ", sounds)}.");
            // Imported before: the same group again (its settings stay as you left them).
            var again = p.Ppa.Groups.FirstOrDefault(g => (g.Ppa?.Name ?? "").Equals(preset.Name, StringComparison.OrdinalIgnoreCase) || g.Label.Equals(preset.Name, StringComparison.OrdinalIgnoreCase))
                ?? cat.Events.FirstOrDefault(e => e.Origin == "built-in" && p.Ppa.Presets.TryGetValue(e.Id, out var own) && own.Name.Equals(preset.Name, StringComparison.OrdinalIgnoreCase));
            GruntEventDef ev;
            if (again != null) ev = again;
            else if (BuiltInFolderFor(preset) is { } folder && cat.Events.FirstOrDefault(e => e.Origin == "built-in" && e.Folder == folder) is { } b
                && !mapped.Contains(b.Id) && State(p, b.Id).Lines.Count == 0 && !p.Ppa.Presets.ContainsKey(b.Id))
            {
                ev = b;
                mapped.Add(b.Id);
                p.Ppa.Presets[b.Id] = PpaCatalog.Clone(preset); // the built-in group takes the pack's settings, as this project's own
                notes.Add($"{preset.Name} → {b.Label}");
            }
            else
            {
                var baseFolder = Regex.Replace(preset.Name.Length > 0 ? preset.Name : sounds.Select(s => PpaCatalog.SplitSounds(s).Folder.Split('\\').Last()).FirstOrDefault() ?? "group", "[^A-Za-z0-9_-]+", "_").Trim('_');
                if (baseFolder.Length == 0) baseFolder = "group";
                var f = baseFolder; int i = 2;
                while (folders.Contains(f)) f = baseFolder + "_" + i++;
                folders.Add(f);
                ev = new GruntEventDef
                {
                    Id = "ppa:project:" + f, Target = GruntTargets.Ppa, Category = "Imported", Label = preset.Name.Length > 0 ? preset.Name : f,
                    Description = "Imported from " + Path.GetFileName(toml) + ".", Kind = "pool", Folder = f, Origin = "project",
                    Spoken = preset.Name.Contains("talk", StringComparison.OrdinalIgnoreCase) || preset.Triggers.Any(t => t.Type.StartsWith("Cum", StringComparison.Ordinal)),
                    Ppa = PpaCatalog.Clone(preset),
                };
                p.Ppa.Groups.Add(ev);
                cat.Events.Add(ev);
            }
            files += AddFiles(p, ev, srcFiles).Count;
            groups++;
        }
        if (mapped.Count > 0) notes.Insert(0, $"{mapped.Count} preset(s) went into the built-in groups:");
        return (files, groups, notes);
    }

    /// <summary>The folder holding Sound for a .toml at SKSE\Plugins\ppa-voice-configs\x.toml (three folders up).</summary>
    private static string DataOf(string toml)
    {
        var d = Path.GetDirectoryName(Path.GetFullPath(toml))!;
        for (int i = 0; i < 3; i++) d = Path.GetDirectoryName(d) ?? d;
        return d;
    }
}
