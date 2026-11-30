using System.Text;
using System.Text.Json;
using DbvoStudio.Core.Plugins;

namespace DbvoStudio.Core.Grunts;

/// <summary>OStim Standalone voice sets: planning the export (plugin, voice-set JSON, SEQ, audio) and importing a voice set.</summary>
public static partial class GruntService
{
    public const string SetupOstim = "Setup & export → OStim voice";

    /// <summary>The OStim voice set of a project: target, aliases and the reaction sets, from the plugin's form IDs.</summary>
    public static OStimPlugin.VoiceSet OStimVoiceSet(GruntProject p, OStimBuilt built, List<(GruntEventDef Ev, OStimCatalog.Condition Cond)> sounds, List<(GruntEventDef Ev, OStimCatalog.Condition Cond)> dialogue, List<string>? notes = null)
    {
        var w = p.Ostim;
        var plugin = OStimCatalog.PluginFile(p);
        var vt = new OStimFormRef(plugin, built.VoiceType);
        var v = new OStimPlugin.VoiceSet { Name = OStimCatalog.VoiceName(p), Voice = vt };
        v.Target = w.Who == "player" ? new OStimFormRef("Skyrim.esm", OStimCatalog.PlayerBase) : vt;
        if (w.Who == "npcs")
            foreach (var r in w.VoiceTypes.Concat(w.NpcIds).Concat(w.Races))
                if (NormalizeFormRef(r) is { } n) v.Aliases.Add(new OStimFormRef(n.Split('|')[0], Convert.ToUInt32(n.Split('|')[1], 16)));
        OStimPlugin.ReactionSet Set(string key) => v.Reactions.TryGetValue(key, out var r) ? r : v.Reactions[key] = new OStimPlugin.ReactionSet();
        OStimFormRef? Cond(OStimCatalog.Condition c) => built.Perks.TryGetValue(c.Id, out var f) ? f : null;

        // Entries are tried top to bottom and the first whose condition passes plays, so conditioned entries come first and
        // one entry without a condition last (the fallback): the moans of 25 to 60, else the first moan group there is.
        void Place(List<(GruntEventDef Ev, OStimCatalog.Condition Cond)> list, bool isDialogue)
        {
            foreach (var slotGroup in list.GroupBy(x => OStimCatalog.SlotOf(x.Ev)))
            {
                var slot = slotGroup.Key;
                if (slot == "postSceneDialogue") { v.PostSceneDialogue = new OStimFormRef(plugin, built.Topics[slotGroup.First().Ev.Id].Id); continue; }
                var dot = slot.LastIndexOf('.');
                var set = Set(slot[..dot]);
                var into = slot[(dot + 1)..] switch { "soundMuffled" => set.SoundMuffled, "dialogue" => set.Dialogue, _ => set.Sound };
                var items = slotGroup.ToList();
                // The project's groups without a condition are the list's fallback (the steps cover every excitement, so an entry
                // without a condition anywhere before them would shadow them); only the first fallback is ever reached.
                var ownFallbacks = items.Where(x => x.Ev.Origin != "built-in" && x.Cond.Id.Length == 0).ToList();
                var ordered = items.Where(x => x.Ev.Origin != "built-in" && x.Cond.Id.Length > 0)                  // the project's groups with a condition
                    .Concat(items.Where(x => x.Ev.Origin == "built-in" && x.Cond.Step > 0).OrderByDescending(x => x.Cond.Step)) // the excitement steps
                    .Concat(items.Where(x => x.Ev.Origin == "built-in" && x.Cond.Id.Length == 0))                       // built-in, any time
                    .Concat(ownFallbacks)
                    .ToList();
                // A broad condition (the partner, the voiced actor, place and time) above a narrower one in the same list hides it.
                var own = items.Where(x => x.Ev.Origin != "built-in" && x.Cond.Id.Length > 0).ToList();
                for (int a = 0; a < own.Count; a++)
                {
                    var narrow = own.Skip(a + 1).FirstOrDefault(x => !x.Cond.Broad && own[a].Cond.Broad);
                    if (narrow.Ev == null) continue;
                    notes?.Add($"{char.ToUpperInvariant(OStimCatalog.SlotWords(slot)[0])}{OStimCatalog.SlotWords(slot)[1..]}: \"{own[a].Ev.Label}\" ({own[a].Cond.FullLabel}) comes before \"{narrow.Ev.Label}\" ({narrow.Cond.FullLabel}). OStim plays the first group whose condition passes, so while the broader one passes the other never plays. Move \"{narrow.Ev.Label}\" up (its panel → Move up) if it should win.");
                    break;
                }
                if (ownFallbacks.Count > 1)
                    notes?.Add($"{OStimCatalog.SlotWords(slot)}: {ownFallbacks.Count} of your groups have no condition, so they are all fallbacks; only \"{ownFallbacks[0].Ev.Label}\" can play.");
                foreach (var (ev, c) in ordered)
                {
                    var form = new OStimFormRef(plugin, isDialogue ? built.Topics[ev.Id].Id : built.Sounds[ev.Id]);
                    var expr = isDialogue ? "" : slot == "moan.sound" ? "moan" : slot == "climax.sound" ? "climax" : "";
                    into.Add(new OStimPlugin.Entry { Form = form, Condition = Cond(c), Expression = expr, Comment = ev.Label });
                }
                // The fallback: without one, an actor whose excitement isn't known (or no condition passes) stays silent. The
                // dialogue lines have no step condition of their own (only the voice type), so a fallback topic can play too.
                if (ordered.Count > 0 && ordered[^1].Cond.Id.Length > 0)
                {
                    var fb = ordered.Where(x => x.Cond.Step == 2).Concat(ordered.Where(x => x.Cond.Step > 0).OrderBy(x => x.Cond.Step)).FirstOrDefault();
                    if (fb.Ev != null)
                        into.Add(new OStimPlugin.Entry
                        {
                            Form = new OStimFormRef(plugin, isDialogue ? built.Topics[fb.Ev.Id].Id : built.Sounds[fb.Ev.Id]),
                            Expression = !isDialogue && slot == "moan.sound" ? "moan" : "", Comment = fb.Ev.Label + " (fallback, no condition)",
                        });
                    else notes?.Add($"{OStimCatalog.SlotWords(slot)}: every group there has a condition and none is an excitement step, so there is no fallback: when none of the conditions passes, nothing plays there.");
                }
            }
        }
        Place(sounds, false);
        Place(dialogue, true);
        return v;
    }

    private static void PlanOstim(GruntProject p, List<(GruntEventDef Ev, GruntEventState St)> used, GruntCatalog cat, GruntExportPlan plan,
        Action<string, string?, string?> Err, Action<string, string?, string?> Warn, Action<string, string?> Info, AppTools tools, OStimContext ctx)
    {
        var w = p.Ostim;
        int errorsBefore = plan.Issues.Count(i => i.Severity == "error");
        bool NewErrors() => plan.Issues.Count(i => i.Severity == "error") > errorsBefore;
        var plugin = OStimCatalog.PluginFile(p);
        var vtId = OStimCatalog.VoiceTypeId(p);
        var root = OStimCatalog.Root(p);
        // The plugin's name is a file name the game and other tools must read: plain ASCII only.
        if (plugin.Any(c => c > 126 || c < 32)) Err($"The plugin's name \"{plugin}\" has letters outside plain ASCII (é, ü, curly quotes…), which some tools and the game's file lists don't handle. Use plain letters ({SetupOstim} → Plugin).", null, null);
        if (OStimCatalog.VoiceName(p).Any(c => c > 126)) Warn($"The name in OStim's menu \"{OStimCatalog.VoiceName(p)}\" has letters outside plain ASCII; OStim's menu may show boxes for them.", null, null);
        if (!OStimCatalog.ValidEditorId(vtId)) Err($"The voice type's editor ID \"{vtId}\" may only have letters, digits and _ and must start with a letter ({SetupOstim}).", null, null);
        if (!OStimCatalog.ValidRoot(root)) Err($"The sound folder \"{root}\" may only have letters, digits, _ and - ({SetupOstim}).", null, null);
        if (p.Gender is not ("female" or "male")) Err($"Choose Female or Male under Voice ({SetupProject}): the new voice type is one or the other.", null, null);
        if (w.Who is not ("mcm" or "player" or "npcs")) Err($"Choose who uses the voice ({SetupOstim}).", null, null);
        foreach (var r in w.VoiceTypes.Concat(w.NpcIds).Concat(w.Races).Where(x => x.Trim().Length > 0 && NormalizeFormRef(x) == null))
            Err($"\"{r}\" isn't a record reference: write it as Plugin|FormID, e.g. Skyrim.esm|013746.", null, null);
        if (w.Who == "npcs")
        {
            // What each reference is, where the plugin can be read (the OStim folder, the game's Data): an NPC must be a base
            // record (not a placed reference), a voice type a VTYP, a race a RACE; a light plugin's record its 3-digit local ID.
            void CheckRefs(IEnumerable<string> refs, string sig, string what)
            {
                foreach (var r in refs.Select(NormalizeFormRef).Where(x => x != null))
                {
                    var parts = r!.Split('|');
                    var id = Convert.ToUInt32(parts[1], 16);
                    var light = ctx.IsLight?.Invoke(parts[0]);
                    if (light == true && id > 0xFFF) Err($"{r}: {parts[0]} is ESL-flagged, so its records have a 3-digit local ID (the last three digits, e.g. {parts[0]}|{id & 0xFFF:X3}).", null, null);
                    else if (light == null && parts[0].EndsWith(".esp", StringComparison.OrdinalIgnoreCase) && id > 0xFFF)
                        Info($"{r}: {parts[0]} wasn't found in the folders the tool reads. If it is ESL-flagged, write its record with its 3-digit local ID instead.", null);
                    var found = ctx.RecordType?.Invoke(parts[0], light == true ? id & 0xFFF : id);
                    if (found != null && found != sig) Err($"{r} isn't {what} in {parts[0]} (it is a {found} record){(sig == "NPC_" && found == "ACHR" ? ": a placed reference. Use the NPC's base record (the ID the NPC has in the Actors list), e.g. Skyrim.esm|013BAB for Ysolda" : "")}.", null, null);
                    else if (found == null && ctx.RecordType != null && light != null)
                        Warn($"{r} wasn't found in {parts[0]} as {what}: check the ID{(sig == "NPC_" ? " (a placed reference has another ID than the NPC's base record: use the base record, e.g. Skyrim.esm|013BAB for Ysolda)" : "")}.", null, null);
                }
            }
            CheckRefs(w.NpcIds, "NPC_", "an NPC base record");
            CheckRefs(w.VoiceTypes, "VTYP", "a voice type");
            CheckRefs(w.Races, "RACE", "a race");
        }
        if (w.Who == "npcs" && w.VoiceTypes.Count + w.NpcIds.Count + w.Races.Count == 0)
            Err($"Add the voice types, NPCs or races that use this voice ({SetupOstim}), or pick \"Only when picked in OStim's menu\".", null, null);
        if (NewErrors()) return;

        // Sound groups: every take of a group goes into its sound descriptor (OStim picks one at random each time).
        var spec = new OStimBuildSpec
        {
            PluginFile = plugin, VoiceTypeEditorId = vtId, Female = p.Gender == "female", Prefix = OStimCatalog.Prefix(p), Ids = p.Ostim.Ids,
            QuestName = OStimCatalog.VoiceName(p) + " (OStim voice)",
            Description = "OStim voice set made with DBVO Studio (Player Grunts Tool): " + OStimCatalog.VoiceName(p),
        };
        var wavFiles = new List<PlannedFile>();
        var sounds = new List<(GruntEventDef, OStimCatalog.Condition)>();
        foreach (var (ev, st) in used.Where(u => u.Ev.Kind == "pool").OrderBy(u => cat.Events.IndexOf(u.Ev)))
        {
            if (!OStimCatalog.ValidRoot(ev.Folder)) { Err($"{ev.Label}: the group's folder \"{ev.Folder}\" can't be a sound folder (letters, digits, _ and -).", ev.Id, null); continue; }
            var files = new List<string>();
            for (int i = 0; i < st.Lines.Count; i++)
            {
                var name = $"{i + 1:D3}.wav";
                // Only the format and data parts (ffmpeg adds a LIST chunk), as OStim's and the game's own sounds.
                wavFiles.Add(new PlannedFile { Rel = $@"Sound\fx\{root}\{ev.Folder}\{name}", Kind = "audio", Line = st.Lines[i], EventId = ev.Id, Format = "cleanwav" });
                files.Add($@"data\sound\fx\{root}\{ev.Folder}\{name}");
            }
            var c = OStimCatalog.ConditionOf(ev);
            spec.Sounds.Add((ev, c, files));
            sounds.Add((ev, c));
        }

        // Dialogue groups: one INFO per written line that has audio; lines without audio aren't written (OStim would pick them
        // and play nothing for the player).
        var dialogue = new List<(GruntEventDef, OStimCatalog.Condition)>();
        var fuzLines = new List<(GruntEventDef Ev, GruntSlotDef Slot, GruntLine Line)>();
        int noAudio = 0, stale = 0;
        foreach (var ev in cat.Events.Where(e => e.Kind == "slots"))
        {
            var st = p.Events.TryGetValue(ev.Id, out var s) ? s : null;
            if (st?.Skipped == true) continue;
            var lines = new List<(string, string)>();
            foreach (var slot in ev.Slots)
            {
                var l = st?.Lines.FirstOrDefault(x => x.Slot == slot.Id);
                if (l == null) { noAudio++; continue; }
                if (AudioSaysOlderWords(l, slot)) stale++;
                var text = slot.Text.Trim();
                if (text.Length == 0) { Err($"{ev.Label}: a line has no text (it is the subtitle and the lip sync).", ev.Id, l.Id); continue; }
                try { FixPluginWriter.ZString(text); }
                catch { Err($"{ev.Label}: \"{text}\" has characters the game's fonts can't show (use plain quotes, dashes and letters).", ev.Id, l.Id); continue; }
                lines.Add((slot.Id, text));
                fuzLines.Add((ev, slot, l));
            }
            if (lines.Count == 0) continue;
            var c = OStimCatalog.ConditionOf(ev);
            spec.Dialogue.Add((ev, c, lines));
            dialogue.Add((ev, c));
        }
        if (noAudio > 0) Warn($"{noAudio} written line(s) have no audio yet, so they aren't in the plugin (OStim would pick them and play nothing).", null, null);
        if (stale > 0) Warn($"{stale} written line(s) were changed after their audio was made (marked \"audio says older words\"): the subtitle and the lip sync are the new words, the audio the old ones. Redo their audio.", null, null);
        if (spec.Sounds.Count == 0 && spec.Dialogue.Count == 0) { Err("No sound group and no dialogue line has audio yet.", null, null); return; }
        if (fuzLines.Count > 0 && !tools.Xwma) Err("Dialogue lines are .fuz files, which need xWMAEncode.exe. Pick it in Global Settings → General & tools → Tools.", null, null);
        if (fuzLines.Count > 0 && !tools.Lip) Warn("FaceFXWrapper or FonixData.cdf isn't set, so the dialogue .fuz files get no lip sync data.", null, null);
        if (NewErrors()) return;

        OStimBuilt built;
        try { built = OStimPlugin.Build(spec); }
        catch (Exception e) { Err(e.Message, null, null); return; }
        foreach (var problem in OStimPlugin.Validate(built.Bytes, built, spec)) Err($"{plugin}: {problem}", null, null);
        if (NewErrors()) return;

        plan.Files.Add(new PlannedFile { Rel = plugin, Kind = "plugin", Bytes = built.Bytes });
        plan.Files.Add(new PlannedFile { Rel = $@"SEQ\{OStimCatalog.PluginBase(p)}.seq", Kind = "config", Bytes = OStimPlugin.Seq(built.Masters.Count, built.Quest) });
        var setNotes = new List<string>();
        var set = OStimVoiceSet(p, built, sounds, dialogue, setNotes);
        foreach (var n in setNotes) Warn(n, null, null);
        plan.Files.Add(new PlannedFile { Rel = $@"{OStimCatalog.VoiceSetsFolder}\{OStimCatalog.PluginBase(p)}.json", Kind = "config", Bytes = new UTF8Encoding(false).GetBytes(OStimPlugin.ToJson(set)) });
        plan.Files.AddRange(wavFiles);
        foreach (var (ev, slot, l) in fuzLines)
        {
            var t = built.Topics[ev.Id];
            var rel = OStimPlugin.FuzPath(plugin, vtId, built.QuestEditorId, t.EditorId, built.Infos[ev.Id + "|" + slot.Id]);
            plan.Files.Add(new PlannedFile { Rel = rel, Kind = "audio", Line = WithText(l, slot.Text), EventId = ev.Id, Format = "fuz" });
        }

        if (w.Who == "npcs" && w.GiveNpcsVoiceType && w.NpcIds.Count > 0)
        {
            var sky = new StringBuilder("; SkyPatcher: give these NPCs the voice set's voice type. Requires iEnableNPCPatching=1 in SKSE\\Plugins\\SkyPatcher.ini.\r\n");
            foreach (var r in w.NpcIds.Select(NormalizeFormRef).Where(x => x != null))
            {
                var parts = r!.Split('|');
                sky.Append($"filterByNPCs={parts[0]}|{Convert.ToUInt32(parts[1], 16):X}:voiceType={plugin}|{built.VoiceType:X}\r\n");
            }
            plan.Files.Add(new PlannedFile { Rel = $@"SKSE\Plugins\SkyPatcher\npc\{OStimCatalog.PluginBase(p)}\{OStimCatalog.PluginBase(p)}.ini", Kind = "skypatcher", Bytes = Encoding.UTF8.GetBytes(sky.ToString()) });
            Warn($"{w.NpcIds.Count} NPC(s) get the voice type {vtId} (SkyPatcher). OStim then plays this voice's dialogue for them as normal dialogue (lip sync, subtitles), but the rest of their voiced dialogue (greetings, quests, combat) is made for their old voice type and plays silent for them. Not tested in game.", null, null);
        }

        // Checks against the installed OStim and other voice sets.
        if (!ctx.FolderSet) Info("Set the OStim folder (Installed mod folders) to check that OStim is installed and that no other voice set claims the same target.", null);
        else if (ctx.Plugin == null) Warn($"OStim.esp wasn't found in the OStim folder. {plugin} has it as a master: the game won't load the plugin without OStim Standalone.", null, null);
        var mine = new List<OStimFormRef> { set.Target! };
        mine.AddRange(set.Aliases);
        foreach (var (file, targets) in ctx.VoiceSets)
            foreach (var t in targets.Where(t => mine.Any(m => m.Same(new OStimFormRef(t.Mod, t.Id)))).DistinctBy(t => (t.Mod.ToLowerInvariant(), t.Id)))
                Warn($"{file} also claims {t.Mod}|{t.Id:X} (as its target or an alias). Only one voice set is used for a record: one that targets it wins over one that has it as an alias, and between two of the same kind the one OStim reads last wins.", null, null);

        int records = built.Records;
        plan.Notes.Add($"{plugin}: ESL-flagged, masters {string.Join(", ", built.Masters)}, {records} record(s) of {OStimPlugin.MaxRecords} an ESL can hold: the voice type {vtId}, {spec.Sounds.Count} sound descriptor(s), {built.Perks.Count(kv => kv.Value.Mod == plugin)} condition perk(s), a start-game-enabled quest ({built.QuestEditorId}, listed in SEQ\\{OStimCatalog.PluginBase(p)}.seq), {spec.Dialogue.Count} topic(s) with {spec.Dialogue.Sum(d => d.Lines.Count)} line(s).");
        plan.Notes.Add($"{OStimCatalog.VoiceSetsFolder}\\{OStimCatalog.PluginBase(p)}.json: the voice set \"{set.Name}\". " + w.Who switch
        {
            "player" => "Target: your player (Skyrim.esm 0x7) automatically, unless OStim's menu picks another voice for the player.",
            "npcs" => $"Target: the voice type {vtId}, with {set.Aliases.Count} alias(es) (voice types, NPCs, races) that get it automatically.",
            _ => $"Target: its own voice type {vtId}, so it is used only when you pick \"{set.Name}\" in OStim's menu (Sound → Player voice, or an actor's voice).",
        });
        if (dialogue.Count > 0)
        {
            plan.Notes.Add("Dialogue: OStim plays a line as normal dialogue (SayTo: lip sync, subtitles, emotion) only for an actor whose own voice type is this voice set's voice type. For your player and for actors given the voice in OStim's menu it picks the line itself and plays its .fuz (SpeakSound): only the first response, no emotion, and probably no subtitles (not tested in game).");
            plan.Notes.Add("Each line's only condition is the voice type (AND only: OStim Standalone 7.5.2a doesn't handle OR groups when it picks a line itself). When a topic plays is decided by its entry in the voice set (the excitement step), so the fallback topic can play too.");
            if (dialogue.Any(d => d.Item1.Folder is "climaxself" or "after")) plan.Notes.Add("\"After own climax\" and \"After the scene\" lines play for NPCs only: OStim never plays them for the player.");
        }
        plan.Notes.Add("Form IDs are kept between exports (new lines and groups get new ones, removed ones keep theirs until you renumber), so an update keeps every record's ID and every .fuz name.");
        plan.Notes.Add($"Sound files: WAV (mono, 16-bit, 44.1 kHz) under Sound\\fx\\{root}. Dialogue: .fuz under Sound\\Voice\\{plugin}\\{vtId}. None of this is tested in game by the tool.");
    }

    /// <summary>
    /// An OStim written line whose text changed after its audio was made: the audio still says the older words. The audio's own
    /// text is the line's text when it was made (empty: not known, not flagged).
    /// </summary>
    public static bool AudioSaysOlderWords(GruntLine audio, GruntSlotDef slot) =>
        audio.Text.Trim().Length > 0 && !string.Equals(audio.Text.Trim(), slot.Text.Trim(), StringComparison.Ordinal);

    /// <summary>A new written line's ID: random, so lines of two projects (copies, imports) never share one.</summary>
    public static string NewLineId() => "l" + Projects.NewId.Short(8);

    // ------------------------------------------------------------------ import an existing voice set

    /// <summary>
    /// The excitement step a tested range falls in (0 to 100). A range open at the top ("over 60") is the step it starts in;
    /// one open at the bottom ("under 61") the step it ends in, as voice sets list them top to bottom (Naughty Voices: OVMoan1
    /// under 25, OVMoan2 under 61, OVMoan3 over 60, OVMoan4 over 78); a closed range goes by its middle.
    /// </summary>
    public static int ExcitementStep(double lo, double hi)
    {
        static int Of(double v) => v < 25 ? 1 : v <= 60 ? 2 : v <= 78 ? 3 : 4;
        if (lo <= 0 && hi < 100) return Of(hi);
        if (hi >= 100 && lo > 0) return Of(lo);
        return Of((lo + hi) / 2);
    }

    /// <summary>The voice-set JSONs of a mod folder (SKSE\Plugins\OStim\voice sets, or the folder itself).</summary>
    public static List<string> OStimVoiceSetFiles(string folder)
    {
        if (File.Exists(folder) && folder.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return new List<string> { folder };
        var dir = FindDir(folder, "SKSE", "Plugins", "OStim", "voice sets") ?? folder;
        return Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList() : new List<string>();
    }

    /// <summary>
    /// Brings an installed OStim voice set (its JSON, its plugin and audio in the same mod folder) into the project as a starting
    /// point: each sound descriptor's files go into the matching sound group (moans by their excitement condition, muffled,
    /// climax, spank, wash), each topic's lines (text and .fuz) into the matching dialogue group. What can't be matched is listed.
    /// </summary>
    /// <param name="voiceTypeEditorId">The editor ID of a voice type outside the mod folder (Skyrim.esm's, read from the game), or null.</param>
    public static (int Files, int Lines, List<string> Notes) ImportOStimVoiceSet(GruntProject p, string jsonFile, string modFolder, Func<OStimFormRef, string?>? voiceTypeEditorId = null)
    {
        if (p.Target != GruntTargets.Ostim) throw new InvalidOperationException("Only OStim voice projects import OStim voice sets.");
        var notes = new List<string>();
        var set = OStimPlugin.Parse(File.ReadAllText(jsonFile), Path.GetFileName(jsonFile));
        foreach (var pr in set.Problems) notes.Add($"{Path.GetFileName(jsonFile)}: {pr}");
        if (set.Target == null) return (0, 0, notes);
        notes.Add("The imported audio and lines are another author's work: ask before you publish a pack that contains them.");

        var plugins = new Dictionary<string, PluginFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.EnumerateFiles(modFolder).Where(f => f.EndsWith(".esp", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".esm", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".esl", StringComparison.OrdinalIgnoreCase)))
        {
            try { plugins[Path.GetFileName(f)] = PluginFile.Read(f, OStimPlugin.Signatures); }
            catch (Exception e) { notes.Add($"{Path.GetFileName(f)} can't be read: {e.Message}"); }
        }
        PluginRecord? Find(OStimFormRef r, string sig)
        {
            if (!plugins.TryGetValue(r.Mod, out var pf)) return null;
            uint own = (uint)pf.Masters.Count;
            return pf.Records.FirstOrDefault(x => x.Signature == sig && x.FormId >> 24 == own && (x.FormId & 0xFFFFFF) == (r.Id & 0xFFFFFF));
        }
        // The voice set's own voice: "voice", else the target when it is a voice type. Its lines are the ones whose GetIsVoiceType
        // names it, and its files are under its editor ID's folder (one mod often holds many voices).
        OStimFormRef voice = set.Voice ?? set.Target;
        string? vtEdid = Find(voice, "VTYP")?.EditorId ?? voiceTypeEditorId?.Invoke(voice);
        if (vtEdid == null)
            notes.Add($"The voice set's voice type ({voice}) couldn't be read (not in a plugin of that folder or the game's Data), so its dialogue files can't be told apart from other voices': lines are imported without audio.");
        bool SameForm(PluginFile pf, uint formId, OStimFormRef r) =>
            pf.OwnerOf(formId).Equals(r.Mod, StringComparison.OrdinalIgnoreCase) && ((formId & 0xFFFFFF) == r.Id || (formId & 0xFFF) == r.Id && r.Id <= 0xFFF);

        // Loose files of the mod by their path relative to the mod folder (Data), any case.
        var loose = Directory.EnumerateFiles(modFolder, "*", SearchOption.AllDirectories)
            .GroupBy(f => Path.GetRelativePath(modFolder, f).Replace('/', '\\'), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        // The excitement step a condition perk tests (GetFactionRank on OStim's excitement faction), 0 = none or unknown.
        int StepOf(OStimFormRef? cond)
        {
            if (cond == null) return -1;
            if (!plugins.TryGetValue(cond.Mod, out var pf) || Find(cond, "PERK") is not { } perk) return 0;
            double lo = 0, hi = 100;
            bool any = false;
            foreach (var c in perk.Subrecords.Where(x => x.Type == "CTDA" && x.Data.Length >= 32))
            {
                var (op, val, fn, prm, or, _) = OStimPlugin.ReadCtda(c.Data);
                if (fn != OStimPlugin.GetFactionRank || or) continue;
                if (!pf.OwnerOf(prm).Equals(OStimCatalog.OStimPlugin, StringComparison.OrdinalIgnoreCase) || (prm & 0xFFFFFF) != OStimCatalog.ExcitementFaction) continue;
                any = true;
                switch (op) { case "<": hi = Math.Min(hi, val - 1); break; case "<=": hi = Math.Min(hi, val); break; case ">": lo = Math.Max(lo, val + 1); break; case ">=": lo = Math.Max(lo, val); break; }
            }
            if (!any) return 0;
            return ExcitementStep(lo, hi);
        }

        int files = 0, lines = 0;
        // A form listed twice (a fallback entry repeats a group without its condition) is imported once, where it is first listed.
        var seen = new HashSet<(string, uint)>();
        bool First(OStimFormRef f) => seen.Add((f.Mod.ToLowerInvariant(), f.Id));
        void AddSounds(OStimPlugin.Entry e, string group, string where)
        {
            if (e.Condition != null && StepOf(e.Condition) <= 0 && where != "moan.sound")
                notes.Add($"{where} {e.Form}: its condition {e.Condition} isn't carried over (the group plays without it).");
            if (e.MoanIntervalOverride is { } mi) notes.Add($"{where} {e.Form}: its moanIntervalOverride ({mi:0.##} s) isn't carried over.");
            if (!First(e.Form)) return;
            if (Find(e.Form, "SNDR") is not { } sd) { notes.Add($"{where}: the sound {e.Form} isn't in a plugin of that folder; not imported."); return; }
            var st = State(p, "ostim:" + group);
            int n = 0;
            foreach (var a in sd.Subrecords.Where(x => x.Type == "ANAM"))
            {
                var path = PluginRecord.ZString(a.Data).Replace('/', '\\');
                if (path.StartsWith("data\\", StringComparison.OrdinalIgnoreCase)) path = path[5..];
                if (!path.StartsWith("sound\\", StringComparison.OrdinalIgnoreCase)) path = "sound\\" + path;
                if (!loose.TryGetValue(path, out var src)) { notes.Add($"{where}: {path} isn't in that folder (a BSA isn't read); skipped."); continue; }
                if (st.Lines.Any(l => string.Equals(l.Source, src, StringComparison.OrdinalIgnoreCase))) continue;
                st.Lines.Add(new GruntLine { Source = src, Origin = "import" });
                n++;
            }
            if (n > 0) { files += n; st.Skipped = false; }
        }
        void AddDialogue(OStimFormRef topic, string group, string where)
        {
            if (!First(topic)) return;
            if (Find(topic, "DIAL") is not { } dial || !plugins.TryGetValue(topic.Mod, out var pf)) { notes.Add($"{where}: the topic {topic} isn't in a plugin of that folder; not imported."); return; }
            var quest = dial.Get("QNAM") is { } q ? pf.Records.FirstOrDefault(r => r.Signature == "QUST" && r.FormId == BitConverter.ToUInt32(q.Data))?.EditorId ?? "" : "";
            if (pf.IsLocalized) { notes.Add($"{where}: {topic.Mod} keeps its texts in strings files; its lines aren't imported."); return; }
            var evId = "ostim:" + group;
            if (!p.Ostim.Lines.TryGetValue(evId, out var list)) p.Ostim.Lines[evId] = list = new List<OStimLine>();
            var st = State(p, evId);
            var byForm = pf.Records.Where(r => r.Signature is "INFO" or "DIAL" or "QUST").GroupBy(r => r.FormId).ToDictionary(g => g.Key, g => g.First());
            int otherVoice = 0;
            foreach (var first in pf.Records.Where(r => r.Signature == "INFO" && r.ParentTopic == dial.FormId))
            {
                // A line for another voice (its GetIsVoiceType names other voice types only) isn't this voice set's.
                var vtConds = first.Subrecords.Where(x => x.Type == "CTDA" && x.Data.Length >= 32).Select(x => OStimPlugin.ReadCtda(x.Data)).Where(c => c.Function == OStimPlugin.GetIsVoiceType && c.Op == "==" && c.Value == 1).ToList();
                if (vtConds.Count > 0 && !vtConds.Any(c => SameForm(pf, c.Param, voice))) { otherVoice++; continue; }
                // A shared line (DNAM): its text and file are the shared INFO's, under that INFO's own topic and quest, as OStim plays it.
                var info = first;
                for (int hop = 0; hop < 4 && info.Get("DNAM") is { Data.Length: 4 } dn && byForm.TryGetValue(BitConverter.ToUInt32(dn.Data), out var shared) && shared.Signature == "INFO"; hop++) info = shared;
                var text = info.Get("NAM1") is { } t ? PluginRecord.ZString(t.Data).Trim() : "";
                if (text.Length == 0) continue;
                // A written line with the same text: it gets the file if it has no audio yet; otherwise this one is a repeat.
                var line = list.FirstOrDefault(x => x.Text == text);
                if (line != null && st.Lines.Any(l => l.Slot == line.Id)) continue;
                if (line == null)
                {
                    line = new OStimLine { Id = NewLineId(), Text = text };
                    list.Add(line);
                    lines++;
                }
                var infoTopic = info.ParentTopic is { } pt && byForm.TryGetValue(pt, out var it) ? it : dial;
                var infoQuest = infoTopic.Get("QNAM") is { } iq && byForm.TryGetValue(BitConverter.ToUInt32(iq.Data), out var qq) ? qq.EditorId ?? "" : quest;
                // The line's .fuz: under Sound\Voice\<plugin>\<this voice's voice type>\ with the engine's name.
                if (vtEdid == null) continue;
                var rel = OStimPlugin.FuzPath(topic.Mod, vtEdid, infoQuest, infoTopic.EditorId ?? "", info.FormId, pf.IsLight);
                if (loose.TryGetValue(rel, out var fuz)) { st.Lines.Add(new GruntLine { Source = fuz, Origin = "import", Slot = line.Id, Text = text }); files++; st.Skipped = false; }
            }
            if (otherVoice > 0) notes.Add($"{where}: {otherVoice} line(s) of {dial.EditorId} are for other voice types (their GetIsVoiceType names another voice); left out.");
        }

        foreach (var (key, r) in set.Reactions)
        {
            if (key == "moan")
            {
                foreach (var e in r.Sound)
                {
                    var step = StepOf(e.Condition);
                    if (step == 0) { notes.Add($"moan.sound {e.Form}: its condition isn't an excitement step this tool knows; put into \"Moans, 25 to 60\". Check it."); step = 2; }
                    AddSounds(e, "moan" + (step < 0 ? 2 : step), "moan.sound");
                }
                foreach (var e in r.SoundMuffled) AddSounds(e, "muffled", "moan.soundMuffled");
                foreach (var e in r.Dialogue)
                {
                    var step = StepOf(e.Condition);
                    if (step == 0) { notes.Add($"moan.dialogue {e.Form}: its condition isn't an excitement step this tool knows; put into \"Talk, 25 to 60\". Check it."); step = 2; }
                    AddDialogue(e.Form, "talk" + (step < 0 ? 2 : step), "moan.dialogue");
                }
            }
            else if (key == "climax")
            {
                foreach (var e in r.Sound) AddSounds(e, "climax", "climax.sound");
                foreach (var e in r.SoundMuffled) AddSounds(e, "climaxmuffled", "climax.soundMuffled");
                if (r.Dialogue.Count > 0) notes.Add($"climax.dialogue: {r.Dialogue.Count} topic(s) this tool has no group for; not imported.");
            }
            else if (key is "climaxCommentSelf" or "climaxCommentOther")
            {
                foreach (var e in r.Dialogue) AddDialogue(e.Form, key == "climaxCommentSelf" ? "climaxself" : "climaxother", key);
                if (r.Sound.Count + r.SoundMuffled.Count > 0) notes.Add($"{key}: {r.Sound.Count + r.SoundMuffled.Count} sound(s) this tool has no group for; not imported.");
            }
            else if (key.StartsWith("eventTargetReactions.spank", StringComparison.Ordinal) || key.StartsWith("eventTargetReactions.wash", StringComparison.Ordinal))
            {
                var g = key.Contains(".spank") ? "spank" : "wash";
                foreach (var e in r.Sound) AddSounds(e, g, key);
                if (r.SoundMuffled.Count + r.Dialogue.Count > 0) notes.Add($"{key}: {r.SoundMuffled.Count + r.Dialogue.Count} muffled sound(s) or topic(s) not imported (only the sounds of these reactions have groups).");
            }
            else notes.Add($"{key}: this tool has no group for it; not imported.");
        }
        if (set.PostSceneDialogue != null) AddDialogue(set.PostSceneDialogue, "after", "postSceneDialogue");
        notes.Insert(0, $"Voice set \"{set.Name}\" (target {set.Target}). This project's own settings (name, plugin, voice type, who uses it) stay as they are.");
        return (files, lines, notes);
    }

    /// <summary>
    /// OStim → OStim copy: the other project's own groups and written lines come along (written lines get new IDs here, so they
    /// never take the place of this project's lines), with their audio. Lines whose text this project has already are skipped.
    /// </summary>
    public static (int Groups, int Lines, int Audio) OStimCopyFrom(GruntProject into, GruntProject from, string fromFolder, string intoFolder)
    {
        if (into.Target != GruntTargets.Ostim || from.Target != GruntTargets.Ostim) return (0, 0, 0);
        int groups = 0, lines = 0, audioCount = 0;
        foreach (var g in from.Ostim.Groups.Where(g => into.Ostim.Groups.All(x => x.Id != g.Id)))
        {
            into.Ostim.Groups.Add(OStimCatalog.Clone(g));
            if (from.Ostim.Prompts.TryGetValue(g.Id, out var pr)) into.Ostim.Prompts[g.Id] = new PpaPrompts { Texts = pr.Texts.ToList(), Takes = pr.Takes };
            groups++;
        }
        foreach (var (evId, list) in from.Ostim.Lines)
        {
            if (!into.Ostim.Lines.TryGetValue(evId, out var mine)) into.Ostim.Lines[evId] = mine = new List<OStimLine>();
            var fromSt = from.Events.TryGetValue(evId, out var fs) ? fs : null;
            var st = State(into, evId);
            foreach (var l in list.Where(l => mine.All(m => !m.Text.Equals(l.Text, StringComparison.Ordinal))))
            {
                var nl = new OStimLine { Id = NewLineId(), Text = l.Text };
                mine.Add(nl);
                lines++;
                if (from.Ddf.Spoken.TryGetValue(SpokenKeyOf(evId, l.Id), out var sp)) into.Ddf.Spoken[SpokenKeyOf(evId, nl.Id)] = sp;
                if (fromSt?.Lines.FirstOrDefault(x => x.Slot == l.Id) is not { } audio) continue;
                var src = SourcePath(audio, fromFolder);
                if (!Path.IsPathRooted(audio.Source) && File.Exists(src))
                {
                    var dest = Path.Combine(intoFolder, "audio", "imported", Path.GetFileName(src));
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    if (!File.Exists(dest)) File.Copy(src, dest);
                    src = dest;
                }
                st.Lines.Add(new GruntLine { Source = src, Origin = audio.Origin, Text = audio.Text, Spoken = audio.Spoken, Slot = nl.Id, DurationSeconds = audio.DurationSeconds, SampleRate = audio.SampleRate, Channels = audio.Channels });
                audioCount++;
            }
        }
        return (groups, lines, audioCount);
    }

    private static string SpokenKeyOf(string eventId, string slotId) => GruntBulk.SpokenKey(eventId, slotId);
}
