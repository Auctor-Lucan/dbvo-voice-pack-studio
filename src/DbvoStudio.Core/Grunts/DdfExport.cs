using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DbvoStudio.Core.Plugins;

namespace DbvoStudio.Core.Grunts;

/// <summary>DDF (Dynamic Dialogue Framework) voice packs: planning the export and importing an existing voice pack.</summary>
public static partial class GruntService
{
    [GeneratedRegex(@"^[A-Za-z0-9_-]+$")] private static partial Regex RootChars();
    [GeneratedRegex(@"^[A-Za-z0-9_.-]+$")] private static partial Regex ProfileChars();
    [GeneratedRegex(@"^[A-Za-z0-9_]+$")] private static partial Regex EditorIdChars();
    [GeneratedRegex(@"^[^|]+\.(esp|esm|esl)\|(0x)?[0-9A-Fa-f]{1,8}$", RegexOptions.IgnoreCase)] private static partial Regex FormRef();

    /// <summary>A record reference typed as Plugin|FormID (Skyrim.esm|013BAB).</summary>
    public static bool ValidFormRef(string s) => NormalizeFormRef(s) != null;

    /// <summary>
    /// A record reference as Plugin|FormID with the plugin's own 6-digit ID: a typed load-order byte is dropped (FF01A69A →
    /// 01A69A), and an ESL plugin (or an FE-prefixed ID) keeps only its 3-digit local ID (FE012ABC → 000ABC). Null when it
    /// isn't a reference.
    /// </summary>
    public static string? NormalizeFormRef(string s)
    {
        s = Regex.Replace((s ?? "").Trim(), @"\s*\|\s*", "|");
        if (!FormRef().IsMatch(s)) return null;
        var parts = s.Split('|');
        var plugin = parts[0].Trim();
        var hex = parts[1].Trim();
        if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) hex = hex[2..];
        if (!uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var id)) return null;
        bool light = plugin.EndsWith(".esl", StringComparison.OrdinalIgnoreCase) || (hex.Length == 8 && id >> 24 == 0xFE);
        id = light ? id & 0xFFF : id & 0xFFFFFF;
        return $"{plugin}|{id:X6}";
    }

    /// <summary>
    /// A Plugin|FormID typed with a 6-digit ID for a plugin that is ESL-flagged (an .esp can be): when the plugin can be read,
    /// that is an error (its records have 3-digit local IDs); when it can't, a note to check.
    /// </summary>
    public static void CheckLightRef(string r, Func<string, bool?>? isLight, Action<string> err, Action<string> info)
    {
        if (NormalizeFormRef(r) is not { } n) return;
        var parts = n.Split('|');
        var id = Convert.ToUInt32(parts[1], 16);
        if (id <= 0xFFF || parts[0].EndsWith(".esl", StringComparison.OrdinalIgnoreCase)) return;
        var light = isLight?.Invoke(parts[0]);
        if (light == true) err($"{n}: {parts[0]} is ESL-flagged, so its records have a 3-digit local ID (the last three digits, e.g. {parts[0]}|{id & 0xFFF:X3}).");
        else if (light == null && parts[0].EndsWith(".esp", StringComparison.OrdinalIgnoreCase)) info($"{n}: {parts[0]} wasn't found in the folders the tool reads. If it is ESL-flagged, write its record with its 3-digit local ID instead.");
    }

    /// <summary>Where the settings are, as the Setup & export page titles them (for messages).</summary>
    public const string SetupDdf = "Setup & export → Dynamic Dialogue Framework";
    public const string SetupDdfPacks = "Setup & export → Dialogue packs";
    public const string SetupProject = "Setup & export → Project";
    public const string SetupPpa = "Setup & export → Penetration Physics";
    public static bool ValidEditorId(string s) => EditorIdChars().IsMatch(s.Trim());

    /// <summary>The default folder name of a DDF or PPA pack: the project's name in letters and digits.</summary>
    public static string DefaultRoot(GruntProject p, string suffix = "")
    {
        var n = new string(p.Name.Where(char.IsAsciiLetterOrDigit).ToArray());
        if (n.Length == 0) n = "MyVoice";
        return n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? n : n + suffix;
    }

    public static string DdfPluginBase(GruntProject p)
    {
        var n = BadFileChars().Replace(p.Ddf.PluginName, "").Trim();
        if (n.EndsWith(".esp", StringComparison.OrdinalIgnoreCase)) n = n[..^4].Trim();
        if (n.Length > 0) return n;
        var name = BadFileChars().Replace(p.Name, "").Trim();
        return "DDF - " + (name.Length > 0 ? name : "Voices");
    }

    /// <summary>A line as the export uses it: the dialogue pack's text (subtitle and lip sync), the project's audio.</summary>
    private static GruntLine WithText(GruntLine l, string text)
    {
        var c = JsonSerializer.Deserialize<GruntLine>(JsonSerializer.Serialize(l, Projects.Library.Json), Projects.Library.Json)!;
        c.Text = text;
        return c;
    }

    private static void PlanDdf(GruntProject p, List<(GruntEventDef Ev, GruntEventState St)> used, GruntCatalog cat, GruntExportPlan plan,
        Action<string, string?, string?> Err, Action<string, string?, string?> Warn, Action<string, string?> Info, AppTools tools, DdfContext ctx)
    {
        var d = p.Ddf;
        var fmt = p.Audio.Format;
        int errorsBefore = plan.Issues.Count(i => i.Severity == "error");
        bool NewErrors() => plan.Issues.Count(i => i.Severity == "error") > errorsBefore;
        // An installed pack found in an MO2 mods folder whose profile couldn't be read may be switched off: a warning then.
        void Found(DdfPack x, string text) { if (x.MaybeDisabled) Warn(text + $" (found in {x.Path}; that mod may be switched off in MO2)", null, null); else Err(text, null, null); }
        string mode = d.Mode;
        if (mode is not ("player" or "voicetype" or "npc")) { Err($"Choose who the voice is for ({SetupDdf}): your player, NPCs by voice type, or NPCs by ID.", null, null); return; }
        bool player = mode == "player";
        if (fmt is not ("fuz" or "wav")) Err("DDF plays .fuz or .wav files: pick FUZ or WAV in Setup & export → Audio.", null, null);
        if (!player && fmt != "fuz") Err("NPC voices are written as .fuz files: the NPC voice file of a dialogue pack names .fuz files. Pick FUZ in Setup & export → Audio.", null, null);
        if (mode == "npc" && p.Gender is not ("female" or "male")) Err($"NPCs by ID: choose Female or Male under Voice ({SetupProject}); the new voice types are marked with it.", null, null);
        // The folder name is the player voice's (NPC voices go where the dialogue pack's NPC voice file says).
        var root = d.Root.Trim();
        if (player && root.Length == 0) Err($"Set the folder name ({SetupDdf}): it keeps this voice's files apart from other packs.", null, null);
        else if (player && !RootChars().IsMatch(root)) Err("The folder name may only have letters, digits, _ and -.", null, null);
        if (d.Packs.Count == 0) Err($"Pick the dialogue packs to voice ({SetupDdfPacks}).", null, null);
        foreach (var id in d.Packs.Where(id => !ctx.Packs.ContainsKey(id)))
            Err($"The dialogue pack {id} isn't found any more (not in the DDF packs folder, not added to DBVO Studio, not one of your copies). Add it again or take it out of the project.", null, null);
        if (NewErrors()) return;

        // Lines by event and slot (skipped events and lines without a slot stay out).
        var lineAt = new Dictionary<(string Ev, string Slot), GruntLine>();
        foreach (var (ev, st) in used.Where(u => u.Ev.Kind == "slots"))
            foreach (var l in st.Lines.Where(x => x.Slot.Length > 0)) lineAt.TryAdd((ev.Id, l.Slot), l);

        bool wavLip = fmt == "wav" && tools.Lip;
        if (fmt == "wav" && !tools.Lip) Warn("FaceFXWrapper or FonixData.cdf isn't set, so the WAV files get no .lip files (mouths don't move with the words).", null, null);
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string PackFolder(DdfPack pk)
        {
            var b = DdfPacks.SafeName(pk.Origin == "copy" ? pk.Id : Path.GetFileNameWithoutExtension(pk.Path));
            var n = b; int i = 2;
            while (!folders.Add(n)) n = b + "_" + i++;
            return n;
        }

        string pluginBase = DdfPluginBase(p);
        string? bsa = !player && d.Bsa ? pluginBase + ".bsa" : null;
        var vts = new List<string>();
        if (mode == "voicetype")
        {
            vts = d.VoiceTypes.Select(v => v.Trim()).Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (vts.Count == 0) Err($"Add the voice types this voice is for ({SetupDdf} → Voice types), e.g. FemaleSultry.", null, null);
            foreach (var v in vts.Where(v => !ValidEditorId(v))) Err($"\"{v}\" isn't a voice type editor ID (letters, digits and _ only).", null, null);
            if (vts.Count > 0) Info($"Every NPC with the voice type {string.Join(", ", vts)} speaks these lines with this voice (also NPCs from other mods that use it).", null);
        }
        else if (mode == "npc")
        {
            if (d.Npcs.Count == 0) Err($"Add the NPCs this voice is for ({SetupDdf} → NPCs).", null, null);
            foreach (var n in d.Npcs)
            {
                if (NormalizeFormRef(n.Ref) == null) Err($"{(n.Name.Length > 0 ? n.Name : n.Ref)}: write the NPC as Plugin|FormID, e.g. Skyrim.esm|013BAB (Ysolda).", null, null);
                else CheckLightRef(n.Ref, ctx.IsLight, t => Err(t, null, null), t => Info(t, null));
                if (!ValidEditorId(n.VoiceType)) Err($"{(n.Name.Length > 0 ? n.Name : n.Ref)}: the new voice type needs an editor ID (letters, digits and _).", null, null);
            }
            foreach (var g in d.Npcs.GroupBy(n => NormalizeFormRef(n.Ref) ?? n.Ref.Trim(), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)) Err($"{g.Key} is listed twice.", null, null);
            vts = d.Npcs.Select(n => n.VoiceType.Trim()).Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (d.Npcs.Count > 0)
                Warn($"{d.Npcs.Count} NPC(s) get a new voice type from {pluginBase}.esp (SkyPatcher). Their other voiced dialogue (greetings, quests, combat) is made for their old voice type, so it plays without a voice for them unless that dialogue also knows the new voice type. If an NPC has a voice type of its own already (most named followers do), use \"NPCs by voice type\" with it instead. Not tested in game.", null, null);
        }
        if (NewErrors()) return;

        // Every path once: some NPC voice files give several lines the same file (lines with the same words).
        var planned = new Dictionary<string, (GruntSlotDef Slot, GruntLine Line)>(StringComparer.OrdinalIgnoreCase);
        var warned = new HashSet<string>(StringComparer.Ordinal);
        bool Plan1(string rel, GruntSlotDef slot, GruntLine line, string evId, string format, string? toBsa, string packName)
        {
            if (planned.TryGetValue(rel, out var first))
            {
                // Only when the two lines have different audio (once, not per voice type): then one of them can't be heard.
                if (!string.Equals(first.Line.Source, line.Source, StringComparison.OrdinalIgnoreCase) && warned.Add(first.Slot.Id + "|" + slot.Id))
                    Warn($"{packName}: the lines \"{first.Slot.Text}\" and \"{slot.Text}\" share one file in the pack's NPC voice file ({Leaf(rel)}), but you gave them different audio. The audio of \"{first.Slot.Text}\" is used for both.", evId, line.Id);
                return false;
            }
            planned[rel] = (slot, line);
            plan.Files.Add(new PlannedFile { Rel = rel, Kind = "audio", Line = line, EventId = evId, Format = format, Bsa = toBsa });
            return true;
        }

        foreach (var id in d.Packs)
        {
            var pk = ctx.Packs[id];
            var pf = PackFolder(pk);
            var all = DdfPacks.Numbered(pk);
            var withLine = all.Select(x => (x.Topic, x.Slot, x.N, Line: lineAt.TryGetValue((DdfPacks.EventId(pk.Id, x.Topic.Name), x.Slot.Id), out var l) ? l : null)).ToList();
            int covered = withLine.Count(x => x.Line != null);
            bool copy = pk.Origin == "copy";

            // Your copy: the original must be off (DDF refuses two packs with the same line IDs), and the copy gets its own NPC
            // voice file. Unchanged lines in it point at the original's NPC voice files, so the installed NPC voices keep playing.
            Func<GruntSlotDef, int, string>? copyNpcPath = null;
            if (copy)
            {
                var copyFolder = DdfPacks.SafeName(pk.Id);
                var orig = ctx.Originals.TryGetValue(pk.Id, out var o) ? o : null;
                var origTpl = ctx.Templates.TryGetValue(pk.CopiedFrom, out var ot) ? ot : null;
                var origTexts = orig == null ? new Dictionary<string, string>() : DdfPacks.AllSlots(orig).GroupBy(x => x.Slot.Id).ToDictionary(g => g.Key, g => g.First().Slot.Text, StringComparer.Ordinal);
                copyNpcPath = (s, n) =>
                    origTpl != null && origTexts.TryGetValue(s.Id, out var ot2) && ot2 == s.Text && DdfPacks.TemplatePath(origTpl, s.EntryId, s.Part) is { } tp ? tp
                    : $@"TMSDynamicDialogue\{copyFolder}\VoiceTypes\[VOICE_TYPE]\{DdfPacks.FileStem(n, s.Text)}.fuz";
                foreach (var x in ctx.Installed.Where(x => x.Id.Equals(pk.CopiedFrom, StringComparison.OrdinalIgnoreCase) && x.Type is "dialogue" or ""))
                    Found(x, $"{pk.Name}: the original pack {pk.CopiedFrom} is switched on ({x.Path}). DDF refuses two packs with the same line IDs, so the original must be off while you use your copy: in MO2 hide that file (right-click → Hide) or switch its mod off");
                if (d.WriteDialogueCopies)
                {
                    plan.Files.Add(new PlannedFile { Rel = $@"{DdfPacks.PacksFolder}\{copyFolder}\{copyFolder}.json", Kind = "config", Bytes = new UTF8Encoding(false).GetBytes(DdfPacks.Serialize(pk)) });
                    var overrides = new JsonObject();
                    int own = 0;
                    foreach (var (_, s, n) in all)
                    {
                        var path = copyNpcPath(s, n);
                        if (path.StartsWith($@"TMSDynamicDialogue\{copyFolder}\", StringComparison.Ordinal)) own++;
                        if (overrides[s.EntryId] is not JsonObject oo) { oo = new JsonObject(); overrides[s.EntryId] = oo; }
                        oo[DdfPacks.VoiceField(s.Part, "Types")] = new JsonObject { ["[VOICE_TYPE]"] = path };
                    }
                    var json = DdfPacks.VoicePack(pk.Id + ".VoiceNPC", pk.Name + " - NPC Voices", pk.Id, null, overrides).ToJsonString(DdfPacks.WriteOptions);
                    plan.Files.Add(new PlannedFile { Rel = $@"{DdfPacks.PacksFolder}\{copyFolder}\NPC_Voices\{copyFolder}_NPCVoices.json", Kind = "config", Bytes = new UTF8Encoding(false).GetBytes(json) });
                    plan.Notes.Add($"{pk.Name}: your copy of {(orig?.Name ?? pk.CopiedFrom)} is written as its own dialogue pack ({pk.Id}) with its own NPC voice file. The original must be switched off while you use the copy (DDF refuses two packs with the same line IDs).");
                    if (origTpl != null)
                        plan.Notes.Add(own == 0
                            ? $"{pk.Name}: every line is as in the original, so NPCs keep the voices of the original's NPC voice files (BSAs)."
                            : $"{pk.Name}: {all.Count - own} unchanged line(s) keep the voices of the original's NPC voice files (BSAs); {own} line(s) you changed or added have no NPC voice there, so NPCs say them without a voice until an NPC project of this copy voices them.");
                    else
                        plan.Notes.Add($"{pk.Name}: the original's NPC voice file isn't found, so no line of the copy has an NPC voice until an NPC project of this copy voices it.");
                    plan.Notes.Add($"{pk.Name}: player voice packs made for the original (for example Bella, Vampira or the vanilla player voices) name the original's pack ID, so they don't play your copy.");
                }
                else if (!ctx.Installed.Any(x => x.Id.Equals(pk.Id, StringComparison.OrdinalIgnoreCase)))
                    Warn($"{pk.Name}: this project doesn't write your copy's dialogue file ({SetupDdf} → Your copies) and it isn't in the DDF packs folder either, so DDF has no pack {pk.Id} for this voice to attach to until another project's export installs it.", null, null);
                foreach (var x in ctx.Installed.Where(x => x.Id.Equals(pk.Id, StringComparison.OrdinalIgnoreCase) && d.WriteDialogueCopies))
                    Found(x, $"{pk.Name}: a pack with the ID {pk.Id} is installed already ({x.Path}), maybe another project's export. DDF refuses two packs with one ID: switch \"Write the copy's dialogue file\" off in one of the projects, or remove that file");
            }

            if (player)
            {
                var profile = d.VoiceProfile.Trim();
                if (profile.Length == 0) { Err($"Set the voice profile ({SetupDdf}): the name DDF groups this voice's files under, e.g. Vampira.player.", null, null); return; }
                if (profile.Equals("auto", StringComparison.OrdinalIgnoreCase)) { Err("The voice profile can't be \"auto\" (DDF keeps that name for itself).", null, null); return; }
                if (!ProfileChars().IsMatch(profile)) { Err("The voice profile may only have letters, digits, _, - and dots.", null, null); return; }
                var voiceId = pk.Id + "." + root;
                foreach (var x in ctx.Installed.Where(x => x.Id.Equals(voiceId, StringComparison.OrdinalIgnoreCase)))
                    Found(x, $"A pack with the ID {voiceId} is installed already ({x.Path}). DDF refuses two packs with one ID: change the folder name, or remove that pack");
                foreach (var x in ctx.Installed.Where(x => x.Type == "voice" && x.TargetPack.Equals(pk.Id, StringComparison.OrdinalIgnoreCase) && x.VoiceProfile.Equals(profile, StringComparison.OrdinalIgnoreCase) && !x.Id.Equals(voiceId, StringComparison.OrdinalIgnoreCase)))
                    Found(x, $"{x.Path} already voices {pk.Name} with the voice profile {profile}. DDF refuses two packs that fill the same voice: pick another voice profile, or switch that pack off");
                if (covered == 0) { Info($"{pk.Name}: no line has audio yet, so no voice file is written for it.", null); continue; }
                if (covered < all.Count)
                {
                    var missing = withLine.Where(x => x.Line == null).Select(x => x.Slot.Part == "line" ? x.Slot.EntryId : x.Slot.EntryId + " (" + x.Slot.Part + ")").ToList();
                    Warn($"{pk.Name}: {missing.Count} of {all.Count} lines have no audio, and DDF says nothing for your player there. Missing: {string.Join(", ", missing.Take(8))}{(missing.Count > 8 ? $" and {missing.Count - 8} more" : "")}.", null, null);
                }
                var overrides = new JsonObject();
                var kinds = p.Gender switch { "male" => new[] { "Male" }, "both" => new[] { "Female", "Male" }, _ => new[] { "Female" } };
                foreach (var x in withLine.Where(x => x.Line != null))
                {
                    var stem = DdfPacks.FileStem(x.N, x.Slot.Text);
                    var rel = $@"Sound\TMSDynamicDialogue\{root}\{pf}\{stem}.{fmt}";
                    var line = WithText(x.Line!, DdfPacks.WithoutPlaceholders(x.Slot.Text));
                    var evId = DdfPacks.EventId(pk.Id, x.Topic.Name);
                    if (!Plan1(rel, x.Slot, line, evId, fmt, null, pk.Name)) continue;
                    if (wavLip && Naming.SpokenText.StripTags(line.Text).Trim().Length > 0)
                        plan.Files.Add(new PlannedFile { Rel = Path.ChangeExtension(rel, ".lip"), Kind = "lip", Line = line, EventId = evId, Format = "lip" });
                    var jsonPath = rel["Sound\\".Length..].Replace('\\', '/');
                    if (overrides[x.Slot.EntryId] is not JsonObject o) { o = new JsonObject(); overrides[x.Slot.EntryId] = o; }
                    foreach (var k in kinds) o[DdfPacks.VoiceField(x.Slot.Part, k)] = jsonPath;
                }
                var name = d.DisplayName.Trim().Length > 0 ? d.DisplayName.Trim() : p.Name;
                var vjson = DdfPacks.VoicePack(voiceId, name, pk.Id, profile, overrides).ToJsonString(DdfPacks.WriteOptions);
                plan.Files.Add(new PlannedFile { Rel = $@"{DdfPacks.PacksFolder}\{root}\{pf}_PlayerVoice.json", Kind = "config", Bytes = new UTF8Encoding(false).GetBytes(vjson) });
                continue;
            }

            // NPC voices: the files go where the pack's NPC voice file looks for them, with the voice type's editor ID in the path.
            Func<GruntSlotDef, int, string?> template;
            if (copyNpcPath != null) template = copyNpcPath;
            else if (ctx.Templates.TryGetValue(pk.Id, out var tpl))
            {
                template = (s, _) => DdfPacks.TemplatePath(tpl, s.EntryId, s.Part);
                Info($"{pk.Name}: the files go where the pack's own NPC voice file looks for them ({Path.GetFileName(tpl.Path)}); no JSON is needed. They have the same names as the pack's official NPC voice files for these voice types, so they take their place: loose files win over a BSA, and between two BSAs the one whose plugin loads later wins.", null);
            }
            else
            {
                Err($"{pk.Name}: no NPC voice file with [VOICE_TYPE] paths was found for this pack (it ships with the dialogue pack, in NPC_Dynamic_Voice). Set the DDF packs folder to where the pack is installed, add the pack's archive with Add dialogue pack…, or make your own copy of the pack (a copy gets its own NPC voice file).", null, null);
                continue;
            }
            if (copy && !d.WriteDialogueCopies)
                Info($"{pk.Name}: the copy's NPC voice file comes from the project that writes the copy; this export only writes the audio.", null);
            int noPath = 0;
            foreach (var x in withLine.Where(x => x.Line != null))
            {
                var t = template(x.Slot, x.N);
                if (t == null) { noPath++; continue; }
                var line = WithText(x.Line!, DdfPacks.WithoutPlaceholders(x.Slot.Text));
                foreach (var vt in vts)
                    Plan1("Sound\\" + t.Replace('/', '\\').TrimStart('\\').Replace("[VOICE_TYPE]", vt), x.Slot, line, DdfPacks.EventId(pk.Id, x.Topic.Name), "fuz", bsa, pk.Name);
            }
            if (noPath > 0) Warn($"{pk.Name}: {noPath} line(s) aren't in the pack's NPC voice file, so they aren't exported.", null, null);
            if (covered < all.Count) Info($"{pk.Name}: {covered} of {all.Count} lines have audio. What DDF does for an NPC line that has no file isn't tested here.", null);
        }

        if (!player && !NewErrors())
        {
            var esp = pluginBase + ".esp";
            if (mode == "npc")
            {
                byte flags = (byte)(p.Gender == "male" ? 1 : 3); // 1 = allow default dialogue, 2 = female
                var records = vts.Select((v, i) => (Id: 0x800u + (uint)i, EditorId: v, Flags: flags)).ToList();
                var bytes = VoiceTypePluginWriter.Build(records, "Made with DBVO Studio (Player Grunts Tool, DDF NPC voices). SkyPatcher gives the NPCs these voice types.");
                plan.Files.Add(new PlannedFile { Rel = esp, Kind = "plugin", Bytes = bytes });
                var sky = new StringBuilder();
                sky.Append("; SkyPatcher: give these NPCs their new voice type. Requires iEnableNPCPatching=1 in SKSE\\Plugins\\SkyPatcher.ini.\r\n");
                var ids = records.ToDictionary(r => r.EditorId, r => r.Id, StringComparer.OrdinalIgnoreCase);
                foreach (var n in d.Npcs)
                {
                    var r = NormalizeFormRef(n.Ref)!;
                    var parts = r.Split('|');
                    var fid = Convert.ToUInt32(parts[1], 16);
                    sky.Append($"filterByNPCs={parts[0]}|{fid:X}:voiceType={esp}|{ids[n.VoiceType.Trim()]:X}{(n.Name.Length > 0 ? "  ; " + n.Name : "")}\r\n");
                }
                plan.Files.Add(new PlannedFile { Rel = $@"SKSE\Plugins\SkyPatcher\npc\{pluginBase}\{pluginBase}.ini", Kind = "skypatcher", Bytes = Encoding.UTF8.GetBytes(sky.ToString()) });
                plan.Notes.Add($"{esp}: ESL-flagged, adds {records.Count} {(p.Gender == "male" ? "male" : "female")} voice type(s) ({string.Join(", ", records.Select(r => r.EditorId))}){(bsa != null ? $" and loads {bsa}" : "")}. Needs SkyPatcher with iEnableNPCPatching=1. How DDF reads the editor ID of a voice type made this way isn't tested in game.");
            }
            else if (bsa != null)
            {
                plan.Files.Add(new PlannedFile { Rel = esp, Kind = "plugin", Bytes = FixPluginWriter.LoaderBytes() });
                plan.Notes.Add($"{esp}: an empty ESL-flagged plugin whose only job is loading {bsa}.");
            }
            if (bsa != null) plan.Notes.Add($"{bsa}: the audio, packed (uncompressed) as the official DDF NPC voice packs ship it. The JSON files stay loose.");
        }
        if (player) plan.Notes.Add("Player voice files are written loose (DDF's own player voice packs ship them that way). Pick the voice in DDF's menu under its display name.");
    }

    // ------------------------------------------------------------------ import an existing DDF voice pack

    /// <summary>
    /// Reads an existing DDF voice pack (the voice JSONs under TMSDynamicDialogue\Packs and their audio, loose or in a BSA
    /// next to them) and puts each file on the matching line of this project's dialogue packs. A voice for the original of
    /// one of your copies goes to the copy (the copy keeps the line IDs). Lines that already have audio keep it.
    /// </summary>
    /// <summary>The voice JSON files of a voice pack folder.</summary>
    private static List<DdfPack> VoiceFiles(string folder, List<string> notes)
    {
        var voices = new List<DdfPack>();
        foreach (var root in DdfPacks.PackRoots(folder).DefaultIfEmpty(folder))
            foreach (var f in Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories))
            {
                if (!DdfPacks.TryLoad(f, "installed", out var v, out var why)) { notes.Add($"{f}: {why}"); continue; }
                if (v!.Type == "voice") voices.Add(v);
            }
        return voices;
    }

    /// <summary>The key of a voice in a voice pack folder: its voice profile, or "npc" for NPC voice files (no profile).</summary>
    public static string VoiceKey(DdfPack v) => v.VoiceProfile.Length > 0 ? v.VoiceProfile : "npc";

    /// <summary>The voices a voice pack folder holds (several player voices can ship in one folder), with their file counts.</summary>
    public static List<(string Key, string Name, int Files)> VoiceSets(string folder)
    {
        var notes = new List<string>();
        return VoiceFiles(folder, notes).GroupBy(VoiceKey, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key, g.Key == "npc" ? "NPC voice files ([VOICE_TYPE] paths)" : $"{g.First().Name} ({g.Key})", g.Count())).ToList();
    }

    public static (int Files, int Events, List<string> Notes) ImportDdfVoicePack(GruntProject p, GruntCatalog cat, DdfContext ctx, string folder, string projectFolder, string? voice = null)
    {
        if (p.Target != GruntTargets.Ddf) throw new InvalidOperationException("Only DDF projects import DDF voice packs.");
        var notes = new List<string>();
        var voices = VoiceFiles(folder, notes);
        if (voice != null) voices = voices.Where(v => VoiceKey(v).Equals(voice, StringComparison.OrdinalIgnoreCase)).ToList();
        else if (voices.Select(VoiceKey).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
            throw new InvalidOperationException("That folder holds several voices; pick one (" + string.Join(", ", voices.Select(VoiceKey).Distinct(StringComparer.OrdinalIgnoreCase)) + ").");
        if (voices.Count == 0) { notes.Add("No DDF voice pack files (JSON with \"type\": \"voice\" under TMSDynamicDialogue\\Packs) were found there."); return (0, 0, notes); }

        // Loose audio under Sound, by its path relative to Data\Sound (any case, / or \).
        var loose = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var soundDir = FindDir(folder, "Sound");
        if (soundDir != null)
            foreach (var f in Directory.EnumerateFiles(soundDir, "*", SearchOption.AllDirectories))
                loose.TryAdd(Path.GetRelativePath(soundDir, f).Replace('/', '\\'), f);
        var bsas = Directory.EnumerateFiles(folder, "*.bsa", SearchOption.TopDirectoryOnly).ToList();
        var opened = new List<Archives.BsaArchive>();
        try
        {
            foreach (var b in bsas) { try { opened.Add(Archives.BsaArchive.Open(b)); } catch (Exception e) { notes.Add($"{Path.GetFileName(b)} can't be read: {e.Message}"); } }
            var vtList = p.Ddf.Mode switch
            {
                "voicetype" => p.Ddf.VoiceTypes.Where(v => v.Trim().Length > 0).Select(v => v.Trim()).ToList(),
                "npc" => p.Ddf.Npcs.Select(n => n.VoiceType.Trim()).Where(v => v.Length > 0).ToList(),
                _ => new List<string>(),
            };
            int files = 0, unmatched = 0, missing = 0, kept = 0;
            var touched = new HashSet<string>();
            foreach (var v in voices)
            {
                // The voice's dialogue pack in this project: the same pack, or a copy made from it.
                var pk = ctx.Packs.Values.FirstOrDefault(x => x.Id.Equals(v.TargetPack, StringComparison.OrdinalIgnoreCase) && p.Ddf.Packs.Contains(x.Id, StringComparer.OrdinalIgnoreCase))
                    ?? ctx.Packs.Values.FirstOrDefault(x => x.Origin == "copy" && x.CopiedFrom.Equals(v.TargetPack, StringComparison.OrdinalIgnoreCase) && p.Ddf.Packs.Contains(x.Id, StringComparer.OrdinalIgnoreCase));
                if (pk == null) { notes.Add($"{Path.GetFileName(v.Path)} voices {v.TargetPack}, which this project doesn't voice; skipped."); continue; }
                if (v.Root["voiceOverrides"] is not JsonObject ov) continue;
                if (v.IsTemplate && vtList.Count == 0) { notes.Add($"{Path.GetFileName(v.Path)} is an NPC voice file ([VOICE_TYPE] paths): set a voice type in {SetupDdf} first, then import again."); continue; }
                foreach (var (_, slot) in DdfPacks.AllSlots(pk))
                {
                    var rel = DdfPacks.VoicePath(ov, slot.EntryId, slot.Part, p.Gender, vtList);
                    if (rel == null) continue;
                    var topic = pk.Topics.First(t => t.Entries.Any(e => e.Id == slot.EntryId));
                    var ev = cat.Events.FirstOrDefault(e => e.Id == DdfPacks.EventId(pk.Id, topic.Name));
                    if (ev == null || ev.Slots.All(s => s.Id != slot.Id)) { unmatched++; continue; }
                    var st = State(p, ev.Id);
                    if (st.Lines.Any(l => l.Slot == slot.Id)) { kept++; continue; }
                    var key = rel.Replace('/', '\\').TrimStart('\\');
                    string? src = loose.TryGetValue(key, out var lf) ? lf : null;
                    if (src == null)
                    {
                        var inArchive = @"sound\" + key;
                        foreach (var a in opened)
                        {
                            var bytes = a.Read(inArchive);
                            if (bytes == null) continue;
                            src = Path.Combine(projectFolder, "audio", "imported", "ddf", Path.GetFileNameWithoutExtension(a.FilePath), key);
                            Directory.CreateDirectory(Path.GetDirectoryName(src)!);
                            File.WriteAllBytes(src, bytes);
                            break;
                        }
                    }
                    if (src == null) { missing++; continue; }
                    // Straight onto the slot: packs give one file to several lines with the same words, so a file already
                    // on another line of the topic is added again (AddFiles would skip it).
                    st.Lines.Add(new GruntLine { Source = src, Origin = "import", Text = slot.Text, Slot = slot.Id });
                    st.Skipped = false;
                    files++;
                    touched.Add(ev.Id);
                }
            }
            if (kept > 0) notes.Add($"{kept} line(s) already had audio and kept it.");
            if (missing > 0) notes.Add($"{missing} file(s) the voice pack names weren't found (loose under Sound, or in a BSA in that folder).");
            if (unmatched > 0) notes.Add($"{unmatched} file(s) are for lines that aren't in this project's packs any more.");
            return (files, touched.Count, notes);
        }
        finally { foreach (var a in opened) a.Dispose(); }
    }
}
