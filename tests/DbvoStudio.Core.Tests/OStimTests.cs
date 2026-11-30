using System.Text;
using DbvoStudio.Core.Grunts;
using DbvoStudio.Core.Plugins;
using Xunit;

namespace DbvoStudio.Core.Tests;

/// <summary>Player Grunts Tool: OStim Standalone voice sets (plugin, voice-set JSON, SEQ, .fuz names, export plan).</summary>
public class OStimTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ostim-tests-" + Guid.NewGuid().ToString("N")[..8]);
    public OStimTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static GruntEventDef Ev(string folder) => OStimCatalog.BuiltInEvents().First(e => e.Folder == folder);
    private static OStimCatalog.Condition C(string id) => OStimCatalog.ConditionById(id)!;

    private static OStimBuildSpec Spec()
    {
        var s = new OStimBuildSpec { PluginFile = "Vera OStim Voice.esp", VoiceTypeEditorId = "VeraOStimVoice", Prefix = "Vera", QuestName = "Vera (OStim voice)", Description = "test" };
        s.Sounds.Add((Ev("moan1"), OStimCatalog.ConditionOf(Ev("moan1")), new List<string> { @"data\sound\fx\Vera\moan1\001.wav", @"data\sound\fx\Vera\moan1\002.wav" }));
        s.Sounds.Add((Ev("moan4"), OStimCatalog.ConditionOf(Ev("moan4")), new List<string> { @"data\sound\fx\Vera\moan4\001.wav" }));
        s.Sounds.Add((Ev("climax"), OStimCatalog.ConditionOf(Ev("climax")), new List<string> { @"data\sound\fx\Vera\climax\001.wav" }));
        s.Dialogue.Add((Ev("talk4"), OStimCatalog.ConditionOf(Ev("talk4")), new List<(string, string)> { ("l1", "Don't stop."), ("l2", "Yes, right there.") }));
        s.Dialogue.Add((Ev("climaxself"), OStimCatalog.ConditionOf(Ev("climaxself")), new List<(string, string)> { ("l3", "That was wonderful.") }));
        return s;
    }

    [Fact]
    public void The_plugin_is_an_esl_that_reads_back_with_its_records_conditions_and_editor_ids()
    {
        var spec = Spec();
        var b = OStimPlugin.Build(spec);
        Assert.Empty(OStimPlugin.Validate(b.Bytes, b, spec));
        var path = Path.Combine(_dir, spec.PluginFile);
        File.WriteAllBytes(path, b.Bytes);
        var pf = PluginFile.Read(path, OStimPlugin.Signatures);
        Assert.True(pf.IsLight);
        Assert.Equal(new[] { "Skyrim.esm", "OStim.esp" }, pf.Masters);
        Assert.All(pf.Records, r => Assert.InRange(r.FormId & 0xFFFFFF, 0x800u, 0xFFFu));
        Assert.All(pf.Records, r => Assert.Equal(2u, r.FormId >> 24));
        Assert.Equal(1, pf.Records.Count(r => r.Signature == "VTYP"));
        Assert.Equal(3, pf.Records.Count(r => r.Signature == "SNDR"));
        Assert.Equal(2, pf.Records.Count(r => r.Signature == "PERK")); // excitement 1 and 4
        Assert.Equal(2, pf.Records.Count(r => r.Signature == "DIAL"));
        Assert.Equal(2, pf.Records.Count(r => r.Signature == "DLBR")); // one branch per topic, as the CK makes them
        Assert.Equal(3, pf.Records.Count(r => r.Signature == "INFO"));
        Assert.Equal(b.Records, pf.Records.Count);

        var vt = pf.Records.Single(r => r.Signature == "VTYP");
        Assert.Equal("VeraOStimVoice", vt.EditorId);
        Assert.Equal(0x02000800u, vt.FormId);
        Assert.Equal(3, vt.Get("DNAM")!.Data[0]); // female, allow default dialogue
        var quest = pf.Records.Single(r => r.Signature == "QUST");
        Assert.Equal("VeraOStimDialogue", quest.EditorId);
        Assert.Equal(1, quest.Get("DNAM")!.Data[0] & 1); // start game enabled

        var p4 = pf.Records.Single(r => r.EditorId == "VeraExcitement4");
        var c4 = OStimPlugin.ReadCtda(p4.Get("CTDA")!.Data);
        Assert.Equal((">", 78f, OStimPlugin.GetFactionRank, 0x01000D93u, false, 0u), c4);
        var sd = pf.Records.Single(r => r.EditorId == "VeraMoan1SD");
        Assert.Equal(new[] { @"data\sound\fx\Vera\moan1\001.wav", @"data\sound\fx\Vera\moan1\002.wav" }, sd.Subrecords.Where(x => x.Type == "ANAM").Select(x => PluginRecord.ZString(x.Data)));
        Assert.Equal(0x01000E07u, BitConverter.ToUInt32(sd.Get("GNAM")!.Data));
        Assert.Equal(0x01000E06u, BitConverter.ToUInt32(sd.Get("ONAM")!.Data));

        var talk = pf.Records.Single(r => r.EditorId == "VeraTalk4");
        Assert.Equal(quest.FormId, BitConverter.ToUInt32(talk.Get("QNAM")!.Data));
        var infos = pf.Records.Where(r => r.Signature == "INFO" && r.ParentTopic == talk.FormId).ToList();
        Assert.Equal(new[] { "VeraTalk4_001", "VeraTalk4_002" }, infos.Select(i => i.EditorId));
        Assert.Equal("Don't stop.", PluginRecord.ZString(infos[0].Get("NAM1")!.Data));
        var conds = infos[0].Subrecords.Where(x => x.Type == "CTDA").Select(x => OStimPlugin.ReadCtda(x.Data)).ToList();
        Assert.Contains(("==", 1f, OStimPlugin.GetIsVoiceType, vt.FormId, false, 0u), conds);
        Assert.Single(conds); // only the voice type: the voice set's entry (its perk) decides when the topic plays
        Assert.DoesNotContain(infos.SelectMany(i => i.Subrecords.Where(x => x.Type == "CTDA")).Select(x => OStimPlugin.ReadCtda(x.Data)), c => c.Function == OStimPlugin.GetFactionRank);
        Assert.All(conds, c => Assert.False(c.Or)); // AND only
        Assert.Equal(infos[0].FormId, BitConverter.ToUInt32(infos[1].Get("PNAM")!.Data)); // the previous line
        var self = pf.Records.Single(r => r.EditorId == "VeraClimaxself_001");
        Assert.Single(self.Subrecords, x => x.Type == "CTDA"); // only the voice type
    }

    [Fact]
    public void An_esl_holds_2048_records_at_most()
    {
        var s = new OStimBuildSpec { PluginFile = "Big.esp", VoiceTypeEditorId = "BigVoice", Prefix = "Big" };
        s.Dialogue.Add((Ev("talk2"), OStimCatalog.ConditionOf(Ev("talk2")), Enumerable.Range(0, 2050).Select(i => ("l" + i, "Line " + i)).ToList()));
        var ex = Assert.Throws<InvalidOperationException>(() => OStimPlugin.Build(s));
        Assert.Contains("2048", ex.Message);
        s.Dialogue[0].Lines.RemoveRange(2030, 20); // 2030 lines + voice type, quest, perk (the voice set's step condition), topic, branch = 2035
        Assert.Equal(2035, OStimPlugin.Build(new OStimBuildSpec { PluginFile = s.PluginFile, VoiceTypeEditorId = s.VoiceTypeEditorId, Prefix = s.Prefix, Dialogue = { s.Dialogue[0] } }).Records);
    }

    [Fact]
    public void Fuz_names_follow_the_engine_rule()
    {
        // NaughtyHulda.esp (ESL): quest JB1NaughtyHulda, topic JB1NaughtyHuldaHello, line 0x801.
        Assert.Equal(@"Sound\Voice\NaughtyHulda.esp\FemaleNord\JB1Naughty_JB1NaughtyHulda_00000801_1.fuz",
            OStimPlugin.FuzPath("NaughtyHulda.esp", "FemaleNord", "JB1NaughtyHulda", "JB1NaughtyHuldaHello", 0x02000801));
        // A short quest ID leaves more room for the topic (25 letters together); a full plugin keeps 6 hex digits.
        Assert.Equal(@"Sound\Voice\A.esp\VT\Vera_VeraTalk4SomethingLon_00000805_1.fuz", OStimPlugin.FuzPath("A.esp", "VT", "Vera", "VeraTalk4SomethingLongerThanAllowed", 0x02000805));
        Assert.Equal(@"Sound\Voice\NaughtyVoices.esp\X\OVdial1_OVdial1SharedInfos_0004255F_1.fuz", OStimPlugin.FuzPath("NaughtyVoices.esp", "X", "OVdial1", "OVdial1SharedInfos", 0x0604255F, light: false));
    }

    [Fact]
    public void Seq_lists_the_start_game_enabled_quest_with_the_plugins_own_index()
    {
        Assert.Equal(new byte[] { 0x0B, 0x08, 0x00, 0x02 }, OStimPlugin.Seq(2, 0x80B)); // as NaughtyHulda.seq
        Assert.Equal(new byte[] { 0x01, 0x08, 0x00, 0x02 }, OStimPlugin.Seq(2, 0x801));
    }

    private (GruntProject P, OStimBuilt B, string Json) VoiceSetJson(string who)
    {
        var p = new GruntProject { Name = "Vera", Target = GruntTargets.Ostim, Gender = "female" };
        p.Ostim.Who = who;
        if (who == "npcs") { p.Ostim.VoiceTypes.Add("Skyrim.esm|013AD3"); p.Ostim.NpcIds.Add("Skyrim.esm|01A69A"); p.Ostim.Races.Add("Skyrim.esm|013746"); }
        var spec = Spec();
        var b = OStimPlugin.Build(spec);
        var set = GruntService.OStimVoiceSet(p, b, spec.Sounds.Select(x => (x.Ev, x.Cond)).ToList(), spec.Dialogue.Select(x => (x.Ev, x.Cond)).ToList());
        return (p, b, OStimPlugin.ToJson(set));
    }

    [Fact]
    public void The_voice_set_json_parses_with_ostims_rules_and_orders_conditioned_entries_first()
    {
        var (_, b, json) = VoiceSetJson("mcm");
        var v = OStimPlugin.Parse(json, "Vera OStim Voice.json");
        Assert.Empty(v.Problems);
        Assert.Equal("Vera", v.Name);
        Assert.Equal(new OStimFormRef("Vera OStim Voice.esp", 0x800), v.Target); // its own voice type: picked in the MCM
        Assert.Equal(v.Target, v.Voice);
        var moan = v.Reactions["moan"];
        // Excitement over 78 first, then under 25, then a fallback without a condition (the first moan group there is).
        Assert.Equal(new uint?[] { b.Perks["excitement4"].Id, b.Perks["excitement1"].Id, null }, moan.Sound.Select(e => e.Condition?.Id));
        Assert.Equal(new[] { b.Sounds["ostim:moan4"], b.Sounds["ostim:moan1"], b.Sounds["ostim:moan1"] }, moan.Sound.Select(e => e.Form.Id));
        Assert.All(moan.Sound, e => Assert.Equal("moan", e.Expression));
        Assert.Equal(b.Topics["ostim:talk4"].Id, moan.Dialogue[0].Form.Id);
        Assert.Null(moan.Dialogue[^1].Condition); // the fallback line
        Assert.Equal("climax", v.Reactions["climax"].Sound.Single().Expression);
        Assert.Equal(b.Topics["ostim:climaxself"].Id, v.Reactions["climaxCommentSelf"].Dialogue.Single().Form.Id);
        Assert.Contains("\"formid\": \"0x800\"", json);

        var (_, _, pj) = VoiceSetJson("player");
        Assert.Equal(new OStimFormRef("Skyrim.esm", 7), OStimPlugin.Parse(pj).Target);
        var (_, _, nj) = VoiceSetJson("npcs");
        var nv = OStimPlugin.Parse(nj);
        Assert.Equal(new[] { 0x13AD3u, 0x1A69Au, 0x13746u }, nv.Aliases.Select(a => a.Id));
    }

    [Fact]
    public void Parse_reports_what_ostim_would_skip()
    {
        Assert.Contains(OStimPlugin.Parse("{\"name\": \"x\"}").Problems, p => p.Contains("target"));
        Assert.Contains(OStimPlugin.Parse("{\"target\": {\"mod\": \"a.esp\", \"formid\": 2049}}").Problems, p => p.Contains("formid"));
        var legacy = OStimPlugin.Parse("{\"target\": {\"mod\": \"Skyrim.esm\", \"formid\": \"0x1\"}, \"moan\": {\"mod\": \"OStim.esp\", \"formid\": \"0xE08\"}, \"climax\": {\"mod\": \"OStim.esp\", \"formid\": \"0xE0E\"}}");
        Assert.Empty(legacy.Problems);
        Assert.Equal(0xE08u, legacy.Reactions["moan"].Sound.Single().Form.Id);
        var bad = OStimPlugin.Parse("{\"target\": {\"mod\": \"a.esp\", \"formid\": \"0x800\"}, \"moan\": {\"sound\": [{\"expression\": \"moan\"}]}}");
        Assert.Contains(bad.Problems, p => p.Contains("has no \"sound\""));
    }

    [Fact]
    public void The_export_plan_writes_plugin_json_seq_wavs_and_fuz_at_the_engine_paths()
    {
        var p = new GruntProject { Name = "Vera", Target = GruntTargets.Ostim, Gender = "female", OutputFolder = Path.Combine(_dir, "out") };
        p.Ostim.Lines["ostim:talk2"] = new List<OStimLine> { new() { Id = "l1", Text = "Mmm, yes." }, new() { Id = "l2", Text = "Not yet written audio." } };
        var wav = Path.Combine(_dir, "a.wav");
        File.WriteAllBytes(wav, new byte[100]);
        p.Events["ostim:moan2"] = new GruntEventState { Lines = { new GruntLine { Source = wav, DurationSeconds = 1 }, new GruntLine { Source = wav, DurationSeconds = 1 } } };
        p.Events["ostim:talk2"] = new GruntEventState { Lines = { new GruntLine { Source = wav, Slot = "l1", DurationSeconds = 1 } } };
        var cat = new GruntCatalog { Target = GruntTargets.Ostim, Events = OStimCatalog.Events(p) };
        var plan = GruntService.Plan(p, cat, _dir, null, new GruntService.AppTools(true, true, true), ostim: new OStimContext());
        Assert.False(plan.HasErrors, string.Join("\n", plan.Issues.Select(i => i.Text)));
        var rels = plan.Files.Select(f => f.Rel).ToList();
        Assert.Contains("Vera OStim Voice.esp", rels);
        Assert.Contains(@"SEQ\Vera OStim Voice.seq", rels);
        Assert.Contains(@"SKSE\Plugins\OStim\voice sets\Vera OStim Voice.json", rels);
        Assert.Contains(@"Sound\fx\Vera\moan2\001.wav", rels);
        Assert.Contains(@"Sound\fx\Vera\moan2\002.wav", rels);
        var fuz = plan.Files.Single(f => f.Format == "fuz");
        Assert.Matches(@"^Sound\\Voice\\Vera OStim Voice\.esp\\VeraOStimVoice\\VeraOStimD_VeraTalk2_00000[89A-F][0-9A-F]{2}_1\.fuz$", fuz.Rel);
        Assert.Equal("Mmm, yes.", fuz.Line!.Text); // the .lip text is the subtitle
        Assert.Contains(plan.Issues, i => i.Text.Contains("1 written line(s) have no audio"));
        Assert.Contains(plan.Issues, i => i.Text.Contains("Set the OStim folder"));
        // The plugin in the plan names exactly the files the plan writes.
        var plugin = plan.Files.Single(f => f.Kind == "plugin");
        File.WriteAllBytes(Path.Combine(_dir, "v.esp"), plugin.Bytes!);
        var pf = PluginFile.Read(Path.Combine(_dir, "v.esp"), OStimPlugin.Signatures);
        var anam = pf.Records.Where(r => r.Signature == "SNDR").SelectMany(r => r.Subrecords.Where(x => x.Type == "ANAM")).Select(x => PluginRecord.ZString(x.Data)[5..]).ToList();
        Assert.All(anam, a => Assert.Contains(rels, r => r.Equals(a, StringComparison.OrdinalIgnoreCase)));
        var info = pf.Records.Single(r => r.Signature == "INFO");
        var dial = pf.Records.Single(r => r.Signature == "DIAL");
        var quest = pf.Records.Single(r => r.Signature == "QUST");
        Assert.Equal(OStimPlugin.FuzPath("Vera OStim Voice.esp", "VeraOStimVoice", quest.EditorId!, dial.EditorId!, info.FormId), fuz.Rel);
        // SEQ names the plugin's quest.
        var seq = plan.Files.Single(f => f.Rel.StartsWith("SEQ")).Bytes!;
        Assert.Equal(quest.FormId, BitConverter.ToUInt32(seq));

        // Two voice sets claiming the same target are reported.
        var ctx = new OStimContext { FolderSet = true, Plugin = "OStim.esp" };
        ctx.VoiceSets.Add(("Other.json", new List<(string, uint)> { ("Vera OStim Voice.esp", 0x800) }));
        var plan2 = GruntService.Plan(p, cat, _dir, null, new GruntService.AppTools(true, true, true), ostim: ctx);
        Assert.Contains(plan2.Issues, i => i.Severity == "warning" && i.Text.Contains("Other.json also claims"));
    }

    [Fact]
    public void Bulk_tools_use_prompts_for_sound_groups_and_spoken_text_for_dialogue_lines()
    {
        var p = new GruntProject { Name = "Vera", Target = GruntTargets.Ostim, Gender = "female" };
        p.Ostim.Lines["ostim:talk1"] = new List<OStimLine> { new() { Id = "l1", Text = "Slowly." } };
        var events = OStimCatalog.Events(p).Where(e => e.Folder is "moan1" or "talk1").ToList();
        var c = GruntBulk.Count(p, events);
        Assert.Equal(2 + 1, c.Lines); // two starting prompts and one written line
        Assert.Equal(2, c.Topics);
        var plan = GruntBulk.MakePlan(p, events, redo: false);
        Assert.Equal(5 + 1, plan.Items.Count);
        Assert.Equal("Slowly.", plan.Items.Single(i => i.Slot == "l1").Spoken);
        var r = GruntBulk.ApplyTags(p, events, new GruntBulk.TagOp { Kind = "add-start", Tag = "whispers" }, write: true);
        Assert.Equal(3, r.Changed);
        Assert.Equal("[whispers] Slowly.", GruntBulk.SpokenFor(p, events[1], events[1].Slots[0]));
        Assert.StartsWith("[soft moan, whispers]", GruntBulk.PromptsFor(p, events[0]).Texts[0]);
        Assert.True(p.Ostim.Prompts.ContainsKey("ostim:moan1"));
        Assert.Empty(p.Ppa.Prompts);
    }

    [Fact]
    public void An_exported_voice_set_imports_back_into_its_groups()
    {
        // Our own export as an installed mod: plugin, JSON and the audio at the paths they name.
        var mod = Path.Combine(_dir, "mod");
        var spec = Spec();
        var b = OStimPlugin.Build(spec);
        var src = new GruntProject { Name = "Vera", Target = GruntTargets.Ostim };
        var set = GruntService.OStimVoiceSet(src, b, spec.Sounds.Select(x => (x.Ev, x.Cond)).ToList(), spec.Dialogue.Select(x => (x.Ev, x.Cond)).ToList());
        Directory.CreateDirectory(Path.Combine(mod, OStimCatalog.VoiceSetsFolder));
        File.WriteAllBytes(Path.Combine(mod, spec.PluginFile), b.Bytes);
        File.WriteAllText(Path.Combine(mod, OStimCatalog.VoiceSetsFolder, "Vera.json"), OStimPlugin.ToJson(set));
        foreach (var f in spec.Sounds.SelectMany(x => x.Files)) { var path = Path.Combine(mod, f[5..]); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, "wav"); }
        foreach (var (ev, _, lines) in spec.Dialogue)
            foreach (var (lineId, _) in lines)
            {
                var rel = OStimPlugin.FuzPath(spec.PluginFile, spec.VoiceTypeEditorId, b.QuestEditorId, b.Topics[ev.Id].EditorId, b.Infos[ev.Id + "|" + lineId]);
                var path = Path.Combine(mod, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "fuz");
            }
        var p = new GruntProject { Name = "New", Target = GruntTargets.Ostim };
        var (files, lineCount, notes) = GruntService.ImportOStimVoiceSet(p, GruntService.OStimVoiceSetFiles(mod).Single(), mod);
        Assert.Equal(4 + 3, files); // 2 + 1 + 1 sound files, 3 dialogue lines with their .fuz
        Assert.Equal(3, lineCount);
        Assert.Equal(2, p.Events["ostim:moan1"].Lines.Count);
        Assert.Single(p.Events["ostim:moan4"].Lines);
        Assert.Single(p.Events["ostim:climax"].Lines);
        Assert.Equal(new[] { "Don't stop.", "Yes, right there." }, p.Ostim.Lines["ostim:talk4"].Select(l => l.Text));
        Assert.Equal("That was wonderful.", p.Ostim.Lines["ostim:climaxself"].Single().Text);
        Assert.All(p.Events["ostim:talk4"].Lines, l => Assert.EndsWith("_1.fuz", l.Source));
        Assert.DoesNotContain(notes, n => n.Contains("isn't an excitement step"));
    }

    [Theory]
    [InlineData(0, 24, 1)]   // under 25 (OVMoan1)
    [InlineData(0, 60, 2)]   // under 61 (OVMoan2)
    [InlineData(61, 100, 3)] // over 60 (OVMoan3)
    [InlineData(79, 100, 4)] // over 78 (OVMoan4)
    [InlineData(25, 60, 2)]
    [InlineData(61, 78, 3)]
    public void Import_maps_an_excitement_range_to_its_step(double lo, double hi, int step) => Assert.Equal(step, GruntService.ExcitementStep(lo, hi));

    // ---------------------------------------------------------------- fix list (OStim sweeps)

    private static GruntEventDef Own(string folder, string kind, string cond) => new()
    {
        Id = "ostim:project:" + folder, Target = GruntTargets.Ostim, Label = folder, Kind = kind, Folder = folder, Origin = "project", Spoken = kind == "slots", Key = cond,
    };

    [Fact]
    public void Dialogue_lines_carry_only_the_voice_type_and_every_list_gets_a_fallback()
    {
        // Only "over 78" lines: the topic is gated by the voice set's perk, and a fallback entry without a condition follows it,
        // which can say its lines because the INFOs have no step condition of their own.
        var spec = new OStimBuildSpec { PluginFile = "Vera OStim Voice.esp", VoiceTypeEditorId = "VeraOStimVoice", Prefix = "Vera" };
        spec.Dialogue.Add((Ev("talk4"), OStimCatalog.ConditionOf(Ev("talk4")), new List<(string, string)> { ("l1", "Don't stop.") }));
        var b = OStimPlugin.Build(spec);
        File.WriteAllBytes(Path.Combine(_dir, "v.esp"), b.Bytes);
        var pf = PluginFile.Read(Path.Combine(_dir, "v.esp"), OStimPlugin.Signatures);
        var info = pf.Records.Single(r => r.Signature == "INFO");
        var c = Assert.Single(info.Subrecords.Where(x => x.Type == "CTDA").Select(x => OStimPlugin.ReadCtda(x.Data)));
        Assert.Equal(OStimPlugin.GetIsVoiceType, c.Function);
        var p = new GruntProject { Name = "Vera", Target = GruntTargets.Ostim };
        var set = GruntService.OStimVoiceSet(p, b, new(), spec.Dialogue.Select(x => (x.Ev, x.Cond)).ToList());
        var list = set.Reactions["moan"].Dialogue;
        Assert.Equal(2, list.Count);
        Assert.NotNull(list[0].Condition);
        Assert.Null(list[1].Condition); // the fallback
        Assert.Equal(list[0].Form, list[1].Form);

        // Sounds: own groups with a condition first, then the steps, then an own group without a condition as the fallback.
        var vampire = Own("myvamp", "pool", "vampire");
        var any = Own("myany", "pool", "");
        var any2 = Own("myany2", "pool", "");
        var s2 = new OStimBuildSpec { PluginFile = "Vera OStim Voice.esp", VoiceTypeEditorId = "VeraOStimVoice", Prefix = "Vera" };
        foreach (var ev in new[] { Ev("moan1"), Ev("moan3"), vampire, any, any2 })
            s2.Sounds.Add((ev, OStimCatalog.ConditionOf(ev), new List<string> { $@"data\sound\fx\Vera\{ev.Folder}\001.wav" }));
        var b2 = OStimPlugin.Build(s2);
        var notes = new List<string>();
        var set2 = GruntService.OStimVoiceSet(p, b2, s2.Sounds.Select(x => (x.Ev, x.Cond)).ToList(), new(), notes);
        var moans = set2.Reactions["moan"].Sound;
        Assert.Equal(new[] { b2.Sounds[vampire.Id], b2.Sounds["ostim:moan3"], b2.Sounds["ostim:moan1"], b2.Sounds[any.Id], b2.Sounds[any2.Id] }, moans.Select(m => m.Form.Id));
        Assert.Null(moans[3].Condition);
        Assert.Contains(notes, n => n.Contains("only \"myany\" can play"));
        Assert.Contains("fallback", OStimCatalog.OwnDescription(any));
    }

    [Fact]
    public void A_blowjob_sound_group_plays_with_the_muffled_moans_and_dialogue_cant_have_it()
    {
        var bj = OStimCatalog.ConditionById("blowjob")!;
        Assert.True(bj.SoundOnly);
        Assert.Contains("sounds only", bj.Label);
        Assert.Equal("moan.soundMuffled", OStimCatalog.SlotOf(Own("mysuck", "pool", "blowjob")));
        Assert.Equal("moan.sound", OStimCatalog.SlotOf(Own("myvamp", "pool", "vampire")));
        var p = new GruntProject { Name = "Vera", Target = GruntTargets.Ostim };
        var ex = Assert.Throws<InvalidOperationException>(() => OStimCatalog.NewGroup(p, "Sucking talk", bj, dialogue: true));
        Assert.Contains("sound groups only", ex.Message);
        Assert.Equal("moan.soundMuffled", OStimCatalog.SlotOf(OStimCatalog.NewGroup(p, "Sucking", bj, dialogue: false)));
        Assert.Equal(new[] { "blowjob", "givingoral", "kissing", "biting" }, OStimCatalog.Conditions.Where(x => x.SoundOnly).Select(x => x.Id)); // the mouth-busy ones
    }

    [Fact]
    public void Import_takes_only_the_voice_sets_own_voice_type_lines_and_files()
    {
        var mod = Path.Combine(_dir, "mod");
        var spec = Spec();
        var b = OStimPlugin.Build(spec);
        var src = new GruntProject { Name = "Vera", Target = GruntTargets.Ostim };
        var set = GruntService.OStimVoiceSet(src, b, spec.Sounds.Select(x => (x.Ev, x.Cond)).ToList(), spec.Dialogue.Select(x => (x.Ev, x.Cond)).ToList());
        Directory.CreateDirectory(Path.Combine(mod, OStimCatalog.VoiceSetsFolder));
        File.WriteAllBytes(Path.Combine(mod, spec.PluginFile), b.Bytes);
        File.WriteAllText(Path.Combine(mod, OStimCatalog.VoiceSetsFolder, "Vera.json"), OStimPlugin.ToJson(set));
        foreach (var (ev, _, lines) in spec.Dialogue)
            foreach (var (lineId, _) in lines)
                foreach (var vt in new[] { "OtherVoice", spec.VoiceTypeEditorId }) // another character's files with the same names come first
                {
                    var rel = OStimPlugin.FuzPath(spec.PluginFile, vt, b.QuestEditorId, b.Topics[ev.Id].EditorId, b.Infos[ev.Id + "|" + lineId]);
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(mod, rel))!);
                    File.WriteAllText(Path.Combine(mod, rel), vt);
                }
        var p = new GruntProject { Name = "New", Target = GruntTargets.Ostim };
        var (_, lines1, notes) = GruntService.ImportOStimVoiceSet(p, Path.Combine(mod, OStimCatalog.VoiceSetsFolder, "Vera.json"), mod);
        Assert.Equal(3, lines1);
        var fuz = p.Events.Values.SelectMany(s => s.Lines).Where(l => l.Source.EndsWith(".fuz")).ToList();
        Assert.Equal(3, fuz.Count);
        Assert.All(fuz, l => Assert.Contains(@"\VeraOStimVoice\", l.Source));
        Assert.Contains(notes, n => n.Contains("another author"));

        // The same plugin under a voice set for another voice (a Skyrim voice type): Vera's lines are another voice's.
        set.Voice = new OStimFormRef("Skyrim.esm", 0x13ADC);
        set.Target = set.Voice;
        File.WriteAllText(Path.Combine(mod, OStimCatalog.VoiceSetsFolder, "Vera.json"), OStimPlugin.ToJson(set));
        var q = new GruntProject { Name = "Other", Target = GruntTargets.Ostim };
        var (_, lines2, notes2) = GruntService.ImportOStimVoiceSet(q, Path.Combine(mod, OStimCatalog.VoiceSetsFolder, "Vera.json"), mod, r => r.Id == 0x13ADC ? "FemaleYoungEager" : null);
        Assert.Equal(0, lines2);
        Assert.DoesNotContain(q.Events.Values.SelectMany(s => s.Lines), l => l.Source.EndsWith(".fuz"));
        Assert.Contains(notes2, n => n.Contains("other voice types"));
    }

    [Fact]
    public void Import_notes_conditions_and_moan_interval_it_cant_carry_over()
    {
        var mod = Path.Combine(_dir, "mc");
        Directory.CreateDirectory(Path.Combine(mod, OStimCatalog.VoiceSetsFolder));
        var spec = new OStimBuildSpec { PluginFile = "Mc.esp", VoiceTypeEditorId = "McVoice", Prefix = "Mc" };
        spec.Sounds.Add((Ev("climax"), OStimCatalog.ConditionOf(Ev("climax")), new List<string> { @"data\sound\fx\Mc\climax\001.wav" }));
        var b = OStimPlugin.Build(spec);
        File.WriteAllBytes(Path.Combine(mod, "Mc.esp"), b.Bytes);
        var set = GruntService.OStimVoiceSet(new GruntProject { Name = "Mc", Target = GruntTargets.Ostim }, b, spec.Sounds.Select(x => (x.Ev, x.Cond)).ToList(), new());
        var e = set.Reactions["climax"].Sound.Single();
        e.Condition = new OStimFormRef(OStimCatalog.OStimPlugin, 0xEA6); // as Mad Catter's muffled blowjob climax
        e.MoanIntervalOverride = 2.5;
        var json = OStimPlugin.ToJson(set);
        File.WriteAllText(Path.Combine(mod, OStimCatalog.VoiceSetsFolder, "Mc.json"), json);
        var p = new GruntProject { Name = "New", Target = GruntTargets.Ostim };
        var (_, _, notes) = GruntService.ImportOStimVoiceSet(p, Path.Combine(mod, OStimCatalog.VoiceSetsFolder, "Mc.json"), mod);
        Assert.Contains(notes, n => n.Contains("isn't carried over") && n.Contains("condition"));
        Assert.Contains(notes, n => n.Contains("moanIntervalOverride"));
    }

    [Fact]
    public void A_light_plugin_written_with_a_six_digit_id_and_a_placed_reference_are_reported()
    {
        var errs = new List<string>(); var infos = new List<string>();
        GruntService.CheckLightRef("Mod.esp|012801", n => n == "Mod.esp" ? true : null, errs.Add, infos.Add);
        Assert.Contains(errs, e => e.Contains("ESL-flagged") && e.Contains("Mod.esp|801"));
        errs.Clear();
        GruntService.CheckLightRef("Unknown.esp|012801", _ => null, errs.Add, infos.Add);
        Assert.Empty(errs);
        Assert.Contains(infos, i => i.Contains("3-digit local ID"));
        infos.Clear();
        GruntService.CheckLightRef("Mod.esp|000801", _ => true, errs.Add, infos.Add); // already local
        GruntService.CheckLightRef("Big.esp|012801", _ => false, errs.Add, infos.Add); // a full plugin
        GruntService.CheckLightRef("Skyrim.esm|013BAB", _ => null, errs.Add, infos.Add); // .esm, not found: nothing to say
        Assert.Empty(errs); Assert.Empty(infos);

        // OStim NPCs: a placed reference (ACHR) instead of the NPC's base record, and an ESL .esp with a 6-digit ID.
        var p = new GruntProject { Name = "Vera", Target = GruntTargets.Ostim, Gender = "female" };
        p.Ostim.Who = "npcs";
        p.Ostim.NpcIds = new() { "Skyrim.esm|01A69A", "Mod.esp|012801", "Skyrim.esm|013BAB" };
        var cat = new GruntCatalog { Target = GruntTargets.Ostim, Events = OStimCatalog.Events(p) };
        var ctx = new OStimContext
        {
            IsLight = n => n == "Mod.esp" ? true : n == "Skyrim.esm" ? false : null,
            RecordType = (n, id) => n == "Skyrim.esm" && id == 0x1A69A ? "ACHR" : n == "Skyrim.esm" && id == 0x13BAB ? "NPC_" : null,
        };
        var plan = GruntService.Plan(p, cat, _dir, null, new GruntService.AppTools(true, true, true), ostim: ctx);
        Assert.Contains(plan.Issues, i => i.Severity == "error" && i.Text.Contains("01A69A") && i.Text.Contains("placed reference"));
        Assert.Contains(plan.Issues, i => i.Severity == "error" && i.Text.Contains("Mod.esp|801"));
        Assert.DoesNotContain(plan.Issues, i => i.Text.Contains("013BAB isn't"));
    }

    [Fact]
    public void Form_ids_and_fuz_names_stay_the_same_after_adding_a_line_and_a_group()
    {
        var p = new GruntProject { Name = "Vera", Target = GruntTargets.Ostim, Gender = "female", OutputFolder = Path.Combine(_dir, "out") };
        var wav = Path.Combine(_dir, "a.wav");
        File.WriteAllBytes(wav, new byte[100]);
        p.Ostim.Lines["ostim:talk2"] = new List<OStimLine> { new() { Id = "la", Text = "First." }, new() { Id = "lb", Text = "Second." } };
        p.Events["ostim:talk2"] = new GruntEventState { Lines = { new GruntLine { Source = wav, Slot = "la", DurationSeconds = 1 }, new GruntLine { Source = wav, Slot = "lb", DurationSeconds = 1 } } };
        p.Events["ostim:moan2"] = new GruntEventState { Lines = { new GruntLine { Source = wav, DurationSeconds = 1 } } };
        List<string> Fuz(GruntExportPlan plan) => plan.Files.Where(f => f.Format == "fuz").Select(f => f.Rel).ToList();
        Dictionary<string, uint> Forms(GruntExportPlan plan)
        {
            var path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".esp");
            File.WriteAllBytes(path, plan.Files.Single(f => f.Kind == "plugin").Bytes!);
            return PluginFile.Read(path, OStimPlugin.Signatures).Records.Where(r => r.EditorId != null && r.Signature != "INFO").ToDictionary(r => r.Signature + ":" + r.EditorId, r => r.FormId);
        }
        GruntExportPlan Plan() => GruntService.Plan(p, new GruntCatalog { Target = GruntTargets.Ostim, Events = OStimCatalog.Events(p) }, _dir, null, new GruntService.AppTools(true, true, true), ostim: new OStimContext());
        var first = Plan();
        Assert.False(first.HasErrors, string.Join("\n", first.Issues.Select(i => i.Text)));
        var fuz1 = Fuz(first); var forms1 = Forms(first);
        Assert.NotEmpty(p.Ostim.Ids);

        // A new line at the top and a new sound group: every earlier record and .fuz keeps its ID and name.
        p.Ostim.Lines["ostim:talk2"].Insert(0, new OStimLine { Id = "lnew", Text = "New one." });
        p.Events["ostim:talk2"].Lines.Add(new GruntLine { Source = wav, Slot = "lnew", DurationSeconds = 1 });
        p.Events["ostim:moan4"] = new GruntEventState { Lines = { new GruntLine { Source = wav, DurationSeconds = 1 } } };
        var second = Plan();
        Assert.False(second.HasErrors);
        var fuz2 = Fuz(second); var forms2 = Forms(second);
        Assert.All(fuz1, f => Assert.Contains(f, fuz2));
        Assert.Equal(3, fuz2.Count);
        foreach (var (k, v) in forms1) Assert.Equal(v, forms2[k]);
        Assert.True(forms2.Values.Max() > forms1.Values.Max());

        // Removing a line frees nothing: a line added later gets a new ID, not the removed one's.
        uint removed = p.Ostim.Ids["info:ostim:talk2|la"];
        p.Ostim.Lines["ostim:talk2"].RemoveAll(l => l.Id == "la");
        p.Ostim.Lines["ostim:talk2"].Add(new OStimLine { Id = "lc", Text = "Third." });
        p.Events["ostim:talk2"].Lines.Add(new GruntLine { Source = wav, Slot = "lc", DurationSeconds = 1 });
        Plan();
        Assert.NotEqual(removed, p.Ostim.Ids["info:ostim:talk2|lc"]);
        // Renumber: the IDs are given again from 0x800.
        p.Ostim.Ids.Clear();
        Plan();
        Assert.Equal(0x800u, p.Ostim.Ids.Values.Min());
    }

    [Fact]
    public void Copying_from_another_ostim_project_keeps_each_audio_on_its_own_line()
    {
        var into = new GruntProject { Name = "Mine", Target = GruntTargets.Ostim };
        var from = new GruntProject { Name = "Theirs", Target = GruntTargets.Ostim };
        string Wav(string n) { var f = Path.Combine(_dir, n + ".wav"); File.WriteAllText(f, n); return f; }
        into.Ostim.Lines["ostim:talk2"] = new() { new() { Id = "l1", Text = "Mine." } };
        into.Events["ostim:talk2"] = new GruntEventState { Lines = { new GruntLine { Source = Wav("mine"), Slot = "l1" } } };
        // An older project numbered l1, l2 as well.
        from.Ostim.Lines["ostim:talk2"] = new() { new() { Id = "l1", Text = "Theirs one." }, new() { Id = "l2", Text = "Theirs two." } };
        from.Events["ostim:talk2"] = new GruntEventState { Lines = { new GruntLine { Source = Wav("t1"), Slot = "l1", Text = "Theirs one." }, new GruntLine { Source = Wav("t2"), Slot = "l2", Text = "Theirs two." } } };
        from.Ostim.Groups.Add(Own("myvamp", "pool", "vampire"));
        var (groups, lines, audio) = GruntService.OStimCopyFrom(into, from, Path.Combine(_dir, "from"), Path.Combine(_dir, "into"));
        Assert.Equal((1, 2, 2), (groups, lines, audio));
        var list = into.Ostim.Lines["ostim:talk2"];
        Assert.Equal(new[] { "Mine.", "Theirs one.", "Theirs two." }, list.Select(l => l.Text));
        Assert.Equal(3, list.Select(l => l.Id).Distinct().Count());
        string AudioOf(string text) => File.ReadAllText(into.Events["ostim:talk2"].Lines.Single(a => a.Slot == list.Single(l => l.Text == text).Id).Source);
        Assert.Equal("mine", AudioOf("Mine."));
        Assert.Equal("t1", AudioOf("Theirs one."));
        Assert.Equal("t2", AudioOf("Theirs two."));
        Assert.Single(into.Events["ostim:talk2"].Lines, a => a.Slot == "l1");
        Assert.Contains(into.Ostim.Groups, g => g.Id == "ostim:project:myvamp");
        Assert.Matches("^l[0-9a-zA-Z]{8}$", GruntService.NewLineId());
    }

    [Fact]
    public void A_written_line_changed_after_its_audio_was_made_is_flagged()
    {
        var slot = new GruntSlotDef { Id = "l1", Text = "New words." };
        Assert.True(GruntService.AudioSaysOlderWords(new GruntLine { Text = "Old words." }, slot));
        Assert.False(GruntService.AudioSaysOlderWords(new GruntLine { Text = "New words." }, slot));
        Assert.False(GruntService.AudioSaysOlderWords(new GruntLine { Text = "" }, slot)); // not known: not flagged

        var p = new GruntProject { Name = "Vera", Target = GruntTargets.Ostim, Gender = "female", OutputFolder = Path.Combine(_dir, "out") };
        var wav = Path.Combine(_dir, "a.wav");
        File.WriteAllBytes(wav, new byte[100]);
        p.Ostim.Lines["ostim:talk2"] = new() { new() { Id = "l1", Text = "New words." }, new() { Id = "l2", Text = "Same." } };
        p.Events["ostim:talk2"] = new GruntEventState { Lines = { new GruntLine { Source = wav, Slot = "l1", Text = "Old words.", DurationSeconds = 1 }, new GruntLine { Source = wav, Slot = "l2", Text = "Same.", DurationSeconds = 1 } } };
        var events = OStimCatalog.Events(p);
        var plan = GruntService.Plan(p, new GruntCatalog { Target = GruntTargets.Ostim, Events = events }, _dir, null, new GruntService.AppTools(true, true, true), ostim: new OStimContext());
        Assert.Contains(plan.Issues, i => i.Severity == "warning" && i.Text.StartsWith("1 written line(s) were changed after their audio was made"));
        Assert.Equal(1, GruntBulk.MakePlan(p, events.Where(e => e.Folder == "talk2").ToList(), redo: false).AudioStale);
    }

    [Fact]
    public void A_new_group_never_takes_over_a_removed_groups_lines()
    {
        var p = new GruntProject { Name = "Vera", Target = GruntTargets.Ostim };
        var c = OStimCatalog.ConditionById("")!;
        var g1 = OStimCatalog.NewGroup(p, "Giggles", c, dialogue: false);
        Assert.Equal("ostim:project:mygiggles", g1.Id);
        p.Ostim.Groups.Add(g1);
        p.Events[g1.Id] = new GruntEventState { Lines = { new GruntLine { Source = "x.wav" } } };
        // Removed: kept for Restore; a new group of the same name gets another folder and ID.
        p.Ostim.Groups.Remove(g1); p.Ostim.RemovedGroups.Add(g1);
        var g2 = OStimCatalog.NewGroup(p, "Giggles", c, dialogue: false);
        Assert.NotEqual(g1.Id, g2.Id);
        Assert.Equal("mygiggles2", g2.Folder);
        // Gone from the removed list too, but its audio is still stored under the old ID: still not reused.
        p.Ostim.RemovedGroups.Clear();
        Assert.Equal("mygiggles2", OStimCatalog.NewGroup(p, "Giggles", c, dialogue: true).Folder);
        p.Ostim.Lines["ostim:project:mygiggles2"] = new() { new() { Id = "l1", Text = "x" } };
        Assert.Equal("mygiggles3", OStimCatalog.NewGroup(p, "Giggles!", c, dialogue: true).Folder);
        Assert.Equal("mygroup", OStimCatalog.NewGroup(p, "♥♥", c, dialogue: false).Folder);
    }

    // ---------------------------------------------------------------- the longer condition list

    [Fact]
    public void Every_condition_with_tests_writes_a_perk_with_its_functions_parameters_and_run_on()
    {
        var spec = new OStimBuildSpec { PluginFile = "Vera OStim Voice.esp", VoiceTypeEditorId = "VeraOStimVoice", Prefix = "Vera" };
        var withTests = OStimCatalog.Conditions.Where(c => c.Checks is { Length: > 0 }).ToList();
        Assert.True(withTests.Count >= 30);
        foreach (var c in withTests)
        {
            var ev = Own("my" + c.Id, "pool", c.Id);
            spec.Sounds.Add((ev, OStimCatalog.ConditionOf(ev), new List<string> { $@"data\sound\fx\Vera\my{c.Id}\001.wav" }));
        }
        var b = OStimPlugin.Build(spec);
        Assert.Empty(OStimPlugin.Validate(b.Bytes, b, spec));
        var path = Path.Combine(_dir, "conds.esp");
        File.WriteAllBytes(path, b.Bytes);
        var pf = PluginFile.Read(path, OStimPlugin.Signatures);
        foreach (var c in withTests)
        {
            var perk = pf.Records.Single(r => r.Signature == "PERK" && r.EditorId == "VeraCond" + OStimPlugin.Edid(c.Id));
            Assert.Equal(new OStimFormRef(spec.PluginFile, perk.FormId & 0xFFFFFF), b.Perks[c.Id]);
            var got = perk.Subrecords.Where(x => x.Type == "CTDA").Select(x => OStimPlugin.ReadCtda(x.Data)).ToList();
            Assert.Equal(c.Checks!.Length, got.Count);
            for (int i = 0; i < got.Count; i++)
            {
                var k = c.Checks[i];
                uint master = k.Mod switch { "Skyrim.esm" => 0u, "OStim.esp" => 1u, _ => 0u };
                uint param = k.Mod.Length > 0 ? master << 24 | k.Param : k.Param;
                Assert.Equal((k.Op, k.Value, k.Function, param, k.Or, k.OnPartner ? 1u : 0u), got[i]);
            }
        }
        // Spot checks with the numbers spelled out (function indices as NaughtyVoices.esp / OStim.esp / Skyrim.esm encode them).
        (string, float, ushort, uint, bool, uint)[] Of(string id) => pf.Records.Single(r => r.EditorId == "VeraCond" + OStimPlugin.Edid(id)).Subrecords.Where(x => x.Type == "CTDA").Select(x => OStimPlugin.ReadCtda(x.Data)).ToArray();
        Assert.Equal(new[] { ("==", 1f, (ushort)71, 0x01000EA7u, false, 0u) }, Of("givingoral"));
        Assert.Equal(new[] { ("==", 1f, (ushort)136, 0x00000014u, false, 1u) }, Of("partnerplayer"));
        Assert.Equal(new[] { ("==", 1f, (ushort)70, 1u, false, 1u) }, Of("partnerwoman"));
        Assert.Equal(new[] { ("==", 1f, (ushort)70, 0u, false, 1u) }, Of("partnerman"));
        Assert.Equal(new[] { ("==", 1f, (ushort)71, 0x01000E9Cu, false, 1u) }, Of("partnerpenis"));
        Assert.Equal(new[] { (">=", 20f, (ushort)18, 0u, true, 0u), ("<", 5f, (ushort)18, 0u, false, 0u) }, Of("night"));
        Assert.Equal(new[] { ("==", 1f, (ushort)562, 0x0001CB87u, false, 0u) }, Of("inn"));
        Assert.Equal(new[] { ("==", 0f, (ushort)300, 0u, false, 0u), ("==", 0f, (ushort)562, 0x00039793u, false, 0u) }, Of("wild"));
        Assert.Equal(new[] { (">=", 3f, (ushort)73, 0x01000ECAu, false, 0u) }, Of("threesome"));
        Assert.Equal(new[] { ("==", 1f, (ushort)453, 0u, false, 0u) }, Of("follower"));
        Assert.Equal(new[] { ("==", 1f, (ushort)71, 0x000C6472u, false, 0u), ("==", 1f, (ushort)136, 0x00000014u, false, 1u) }, Of("spouseplayer"));
        Assert.Equal(new[] { ("==", 1f, (ushort)560, 0x000A82BBu, false, 1u) }, Of("partnervampire"));
        Assert.Equal(new[] { ("==", 1f, (ushort)562, 0x000130DBu, true, 0u), ("==", 1f, (ushort)562, 0x000130E7u, false, 0u) }, Of("dungeon")); // dungeon OR military fort
        Assert.Equal(new[] { ("==", 1f, (ushort)71, 0x01000F24u, false, 0u), ("==", 0f, (ushort)71, 0x01000EC9u, false, 0u) }, Of("penispleasured")); // not during intercourse
        Assert.Equal(new[] { "Skyrim.esm", "OStim.esp" }, pf.Masters);
    }

    [Fact]
    public void Conditions_go_where_they_can_play_and_old_values_keep_their_meaning()
    {
        // Values saved by earlier versions keep their condition.
        Assert.Equal(new[] { "", "excitement1", "excitement2", "excitement3", "excitement4", "blowjob", "vampire", "beast", "water" }.Select(id => OStimCatalog.ConditionById(id)!.Id), new[] { "", "excitement1", "excitement2", "excitement3", "excitement4", "blowjob", "vampire", "beast", "water" });
        Assert.Equal(0xEA6u, OStimCatalog.ConditionById("blowjob")!.OStimPerk);
        Assert.Equal(0xEDAu, OStimCatalog.ConditionById("vampire")!.OStimPerk);
        Assert.Equal(0xEDBu, OStimCatalog.ConditionById("beast")!.OStimPerk);
        Assert.Equal(0xEE0u, OStimCatalog.ConditionById("water")!.OStimPerk);
        Assert.All(OStimCatalog.Conditions, c => Assert.True(c.Id.Length == 0 || c.Group.Length > 0, c.Id + " has a heading"));
        Assert.Equal(OStimCatalog.Conditions.Length, OStimCatalog.Conditions.Select(c => c.Id).Distinct().Count());
        // Mouth busy: muffled moans for sounds, refused for dialogue.
        var p = new GruntProject { Name = "Vera", Target = GruntTargets.Ostim };
        foreach (var id in new[] { "givingoral", "kissing", "biting", "blowjob" })
        {
            var c = OStimCatalog.ConditionById(id)!;
            Assert.True(c.SoundOnly, id);
            Assert.Equal("moan.soundMuffled", OStimCatalog.SlotOf(OStimCatalog.NewGroup(p, "x" + id, c, dialogue: false)));
            Assert.Throws<InvalidOperationException>(() => OStimCatalog.NewGroup(p, "y" + id, c, dialogue: true));
        }
        Assert.Equal("moan.sound", OStimCatalog.SlotOf(OStimCatalog.NewGroup(p, "Rain", OStimCatalog.ConditionById("rain")!, dialogue: false)));
        Assert.Equal("moan.dialogue", OStimCatalog.SlotOf(OStimCatalog.NewGroup(p, "To the player", OStimCatalog.ConditionById("partnerplayer")!, dialogue: true)));

        // The voice set: each own group's entry names its own perk, before the excitement steps; muffled ones in soundMuffled.
        var kiss = Own("mykiss", "pool", "kissing");
        var night = Own("mynight", "pool", "night");
        var talk = Own("mytalk", "slots", "partnerplayer");
        var spec = new OStimBuildSpec { PluginFile = "Vera OStim Voice.esp", VoiceTypeEditorId = "VeraOStimVoice", Prefix = "Vera" };
        foreach (var ev in new[] { Ev("moan2"), kiss, night })
            spec.Sounds.Add((ev, OStimCatalog.ConditionOf(ev), new List<string> { $@"data\sound\fx\Vera\{ev.Folder}\001.wav" }));
        spec.Dialogue.Add((Ev("talk2"), OStimCatalog.ConditionOf(Ev("talk2")), new List<(string, string)> { ("l1", "Mm.") }));
        spec.Dialogue.Add((talk, OStimCatalog.ConditionOf(talk), new List<(string, string)> { ("l2", "Just you and me.") }));
        var b = OStimPlugin.Build(spec);
        Assert.Empty(OStimPlugin.Validate(b.Bytes, b, spec));
        var set = GruntService.OStimVoiceSet(p, b, spec.Sounds.Select(x => (x.Ev, x.Cond)).ToList(), spec.Dialogue.Select(x => (x.Ev, x.Cond)).ToList());
        var moan = set.Reactions["moan"];
        Assert.Equal(b.Sounds[kiss.Id], Assert.Single(moan.SoundMuffled).Form.Id);
        Assert.Equal(b.Perks["kissing"], moan.SoundMuffled[0].Condition);
        Assert.Equal(new[] { b.Sounds[night.Id], b.Sounds["ostim:moan2"], b.Sounds["ostim:moan2"] }, moan.Sound.Select(x => x.Form.Id));
        Assert.Equal(b.Perks["night"], moan.Sound[0].Condition);
        Assert.Null(moan.Sound[^1].Condition); // the fallback
        Assert.Equal(b.Topics[talk.Id].Id, moan.Dialogue[0].Form.Id);
        Assert.Equal(b.Perks["partnerplayer"], moan.Dialogue[0].Condition);
        // A perk is reused by every group with the same condition, and its ID is kept between builds.
        var again = OStimPlugin.Build(new OStimBuildSpec { PluginFile = spec.PluginFile, VoiceTypeEditorId = spec.VoiceTypeEditorId, Prefix = spec.Prefix, Ids = spec.Ids, Sounds = { spec.Sounds[2] } });
        Assert.Equal(b.Perks["night"], again.Perks["night"]);
    }

    [Fact]
    public void Conditions_read_plainly_with_their_heading_and_the_order_of_own_groups_is_kept_and_checked()
    {
        // Plain words only in what the page shows.
        var code = new System.Text.RegularExpressions.Regex(@"Get[A-Z]|Is[A-Z][a-z]+[A-Z]|PlayerRef|LocType|LocationHas|Faction\b|0x[0-9A-F]|OStim[A-Z][a-z]+Condition|perk", System.Text.RegularExpressions.RegexOptions.None);
        Assert.All(OStimCatalog.Conditions, c => Assert.False(code.IsMatch(c.Label + " " + c.Description), c.Id + ": " + c.Description));
        // The heading where it isn't shown.
        Assert.Equal("The voiced actor: vampire", OStimCatalog.ConditionById("vampire")!.FullLabel);
        Assert.Equal("Place and time: in an inn", OStimCatalog.ConditionById("inn")!.FullLabel);
        Assert.Equal("Partner is the player", OStimCatalog.ConditionById("partnerplayer")!.FullLabel);
        Assert.Equal("Excitement under 25", OStimCatalog.ConditionById("excitement1")!.FullLabel);
        Assert.Contains("when: The voiced actor: vampire.", OStimCatalog.OwnDescription(Own("myv", "pool", "vampire")));
        Assert.DoesNotContain("my spouse", OStimCatalog.ConditionById("spouseplayer")!.Label);

        // Stored order = the order OStim tries them in; Move up / down skips groups of other lists.
        var p = new GruntProject { Name = "Vera", Target = GruntTargets.Ostim };
        var broad = OStimCatalog.NewGroup(p, "To the player", OStimCatalog.ConditionById("partnerplayer")!, dialogue: false); p.Ostim.Groups.Add(broad);
        var talk = OStimCatalog.NewGroup(p, "Talk", OStimCatalog.ConditionById("partnerplayer")!, dialogue: true); p.Ostim.Groups.Add(talk);
        var narrow = OStimCatalog.NewGroup(p, "Near climax", OStimCatalog.ConditionById("nearclimax")!, dialogue: false); p.Ostim.Groups.Add(narrow);
        string Warn()
        {
            var spec = new OStimBuildSpec { PluginFile = "Vera OStim Voice.esp", VoiceTypeEditorId = "VeraOStimVoice", Prefix = "Vera" };
            foreach (var ev in OStimCatalog.Events(p).Where(e => e.Origin == "project" && e.Kind == "pool"))
                spec.Sounds.Add((ev, OStimCatalog.ConditionOf(ev), new List<string> { $@"data\sound\fx\Vera\{ev.Folder}\001.wav" }));
            var b = OStimPlugin.Build(spec);
            var notes = new List<string>();
            var set = GruntService.OStimVoiceSet(p, b, spec.Sounds.Select(x => (x.Ev, x.Cond)).ToList(), new(), notes);
            Assert.Equal(spec.Sounds.Select(x => b.Sounds[x.Ev.Id]), set.Reactions["moan"].Sound.Take(spec.Sounds.Count).Select(x => x.Form.Id));
            return string.Join("\n", notes);
        }
        Assert.Contains("\"To the player\" (Partner is the player) comes before \"Near climax\" (The scene: about to climax)", Warn());
        Assert.True(OStimCatalog.MoveGroup(p, narrow.Id, -1));
        Assert.Equal(new[] { narrow.Id, broad.Id, talk.Id }, p.Ostim.Groups.Select(g => g.Id)); // past the dialogue group, before the broad one
        Assert.DoesNotContain("comes before", Warn());
        Assert.False(OStimCatalog.MoveGroup(p, narrow.Id, -1)); // already first of its list
        Assert.False(OStimCatalog.MoveGroup(p, talk.Id, 1));
        Assert.False(OStimCatalog.MoveGroup(p, talk.Id, -1)); // the only one in its list
    }

    [Fact]
    public void Real_data_condition_bytes_match_naughty_voices_and_ostim()
    {
        if (Mods is not { } mods) return;
        var nvPath = Path.Combine(mods, "Naughty Voices", "NaughtyVoices.esp");
        var osPath = Path.Combine(mods, "OStim Standalone - Advanced Adult Animation Framework", "OStim.esp");
        if (!File.Exists(nvPath) || !File.Exists(osPath)) return;
        var nv = PluginFile.Read(nvPath, OStimPlugin.Signatures);
        var os = PluginFile.Read(osPath, OStimPlugin.Signatures);
        byte[] Ctda(PluginFile pf, uint localId, int n) => pf.Records.Single(r => (r.FormId & 0xFFFFFF) == localId && r.FormId >> 24 == pf.Masters.Count).Subrecords.Where(x => x.Type == "CTDA").ElementAt(n).Data;
        // NaughtyVoices.esp has OStim.esp as master 5; ours is master 1: the bytes match once that index is swapped.
        byte[] WithMaster(byte[] d, byte m) { var c = (byte[])d.Clone(); c[15] = m; return c; }
        uint nvOStim = (uint)nv.Masters.ToList().IndexOf("OStim.esp");
        Assert.Equal(5u, nvOStim);
        // OVCSI 6D155F: GetInFaction(VaginalSexTarget) == 1 OR (Subject); GetInFaction(TribbingMate) on Target, OR.
        Assert.Equal(WithMaster(Ctda(nv, 0x6D155F, 0), 1), OStimPlugin.Ctda("==", 1, OStimCatalog.Fn.GetInFaction, 0x01000E91, or: true));
        Assert.Equal(WithMaster(Ctda(nv, 0x6D155F, 2), 1), OStimPlugin.Ctda("==", 1, OStimCatalog.Fn.GetInFaction, 0x01000E8B, or: true, runOn: 1));
        // OVCSO 6D1560: GetIsSex(Male) == 1 on Target (no form: exact).
        Assert.Equal(Ctda(nv, 0x6D1560, 2), OStimPlugin.Ctda("==", 1, OStimCatalog.Fn.GetIsSex, 0, runOn: 1));
        // INFO 530D33: GetPlayerTeammate == 0; GetInFaction(PlayerMarriedFaction) == 1 (Skyrim.esm is master 0 in both: exact).
        Assert.Equal(Ctda(nv, 0x530D33, 1), OStimPlugin.Ctda("==", 0, OStimCatalog.Fn.GetPlayerTeammate, 0));
        Assert.Equal(Ctda(nv, 0x530D33, 3), OStimPlugin.CtdaOf(new OStimCatalog.Check(OStimCatalog.Fn.GetInFaction, "==", 1, "Skyrim.esm", 0x0C6472), OStimPlugin.MastersList));
        // OStim.esp's own perks (Skyrim.esm is master 0 there too): HasKeyword(Vampire), GetIsSex(Female), GetInFaction(own faction).
        Assert.Equal(Ctda(os, 0xEDA, 0), OStimPlugin.CtdaOf(new OStimCatalog.Check(OStimCatalog.Fn.HasKeyword, "==", 1, "Skyrim.esm", 0x0A82BB), OStimPlugin.MastersList));
        Assert.Equal(Ctda(os, 0xEDC, 0), OStimPlugin.Ctda("==", 1, OStimCatalog.Fn.GetIsSex, 1));
        Assert.Equal(WithMaster(Ctda(os, 0xEDD, 0), 1), OStimPlugin.CtdaOf(new OStimCatalog.Check(OStimCatalog.Fn.GetInFaction, "==", 1, "OStim.esp", 0xE9C), OStimPlugin.MastersList));
    }


    // ---------------------------------------------------------------- real data (read only)

    private static string? Mods => Environment.GetEnvironmentVariable("DBVO_OSTIM_MODS") is { Length: > 0 } m && Directory.Exists(m) ? m : null;

    [Fact]
    public void Real_data_installed_voice_sets_parse_and_have_the_structure_we_write()
    {
        if (Mods is not { } mods) return;
        var files = new[] { "Naughty Voices", "Mad Catter's OStim Voices", "OStim Standalone - Advanced Adult Animation Framework" }
            .Select(m => Path.Combine(mods, m, "SKSE", "Plugins", "OStim", "voice sets")).Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "*.json")).ToList();
        Assert.NotEmpty(files);
        var keys = new HashSet<string>();
        foreach (var f in files)
        {
            var v = OStimPlugin.Parse(File.ReadAllText(f), Path.GetFileName(f));
            Assert.True(v.Problems.Count == 0, f + ": " + string.Join("; ", v.Problems));
            Assert.NotNull(v.Target);
            foreach (var k in v.Reactions.Keys) keys.Add(k.Split('.')[0]);
        }
        // Everything our JSON uses appears in the installed ones (moan, climax, climax comments, target reactions).
        var (_, _, ours) = VoiceSetJson("mcm");
        foreach (var k in OStimPlugin.Parse(ours).Reactions.Keys.Select(k => k.Split('.')[0])) Assert.Contains(k, keys);
    }

    [Fact]
    public void Real_data_naughtyhulda_fuz_names_and_seq_match_ours()
    {
        if (Mods is not { } mods) return;
        var dir = Path.Combine(mods, "NaughtyHulda");
        if (!Directory.Exists(dir)) return;
        var pf = PluginFile.Read(Path.Combine(dir, "NaughtyHulda.esp"), OStimPlugin.Signatures);
        var quest = pf.Records.Single(r => r.Signature == "QUST");
        foreach (var info in pf.Records.Where(r => r.Signature == "INFO"))
        {
            var dial = pf.Records.Single(r => r.FormId == info.ParentTopic);
            var rel = OStimPlugin.FuzPath("NaughtyHulda.esp", "FemaleNord", quest.EditorId!, dial.EditorId!, info.FormId, pf.IsLight);
            Assert.True(File.Exists(Path.Combine(dir, rel.Replace(@"Sound\Voice", @"sound\voice"))), rel);
        }
        Assert.Equal(File.ReadAllBytes(Path.Combine(dir, "Seq", "NaughtyHulda.seq")), OStimPlugin.Seq(pf.Masters.Count, quest.FormId));
    }
}
