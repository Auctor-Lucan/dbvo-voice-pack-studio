using System.Text;
using System.Text.Json.Nodes;
using DbvoStudio.Core.Audio;
using DbvoStudio.Core.Grunts;
using Xunit;

namespace DbvoStudio.Core.Tests;

/// <summary>Player Grunts Tool: DDF (Dynamic Dialogue Framework) and PPA (Penetration Physics) packs.</summary>
public class DdfPpaTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ddfppa-tests-" + Guid.NewGuid().ToString("N")[..8]);
    public DdfPpaTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static readonly GruntService.AppTools Tools = new(true, true, false);

    /// <summary>A dialogue pack shaped like the NSFW Vol.1 packs (made-up lines), with fields the tool doesn't know.</summary>
    private const string Dialogue = """
    {
      "pack": { "id": "test.dlg.001", "name": "Test Dialogue", "type": "dialogue", "schemaVersion": "3.1", "priority": 5 },
      "DISABLED": false,
      "Topic_A": {
        "event": "scene",
        "actions": ["vaginalsex", "analsex"],
        "actorCount": 2,
        "relationship223": [">=0", "<=4"],
        "lines": [
          { "id": "t.a.1", "speaker": "target", "mouthOccupied": "free", "text": "You feel so good inside me.", "customField": { "x": 1 } },
          { "id": "t.a.2", "speaker": "actor", "mouthOccupied": "occupied", "text": "Mmm, {partnerName}." }
        ]
      },
      "Topic_QA": {
        "events": ["scene", "orgasm"],
        "pairs": [
          { "id": "t.qa.1", "questionSpeaker": "actor", "questionMouthOccupied": "free", "question": "Do you like it?", "answerSpeaker": "target", "answerMouthOccupied": "free", "answer": "Yes. I love it." }
        ]
      },
      "Topic_Old": { "event": "idle", "text": [ "A line without an ID", { "id": "t.old.1", "text": "Old style line." } ] }
    }
    """;

    private string Wav(string name)
    {
        var path = Path.Combine(_dir, "src", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var s = new short[4410];
        for (int i = 0; i < s.Length; i++) s[i] = (short)(6000 * Math.Sin(2 * Math.PI * 220 * i / 44100));
        new WavFile { SampleRate = 44100, Channels = 1, Samples = s }.Write(path);
        return path;
    }

    private static DdfPack Pack(string origin = "installed") => DdfPacks.Parse(Dialogue, "C:\\x\\TMSDynamicDialogue\\Packs\\Test\\Test_Dialogue.json", origin)!;

    [Fact]
    public void Ddf_dialogue_pack_is_read_with_lines_and_pair_slots()
    {
        var p = Pack();
        Assert.Equal("test.dlg.001", p.Id);
        Assert.Equal("dialogue", p.Type);
        Assert.Equal(3, p.Topics.Count);
        Assert.Equal(3, p.Lines);   // two in "lines", one in the old "text" list
        Assert.Equal(1, p.Pairs);
        Assert.Equal(1, p.Topics.Single(t => t.Name == "Topic_Old").WithoutId);
        Assert.Equal("scene, orgasm", p.Topics.Single(t => t.Name == "Topic_QA").Event);

        var events = DdfPacks.Events(p);
        Assert.Equal(3, events.Count);
        var qa = events.Single(e => e.Topic == "Topic_QA");
        Assert.Equal("ddf:test.dlg.001:Topic_QA", qa.Id);
        Assert.Equal("slots", qa.Kind);
        // A pair is two slots: its question and its answer, each with its own text and speaker.
        Assert.Equal(new[] { "t.qa.1~q", "t.qa.1~a" }, qa.Slots.Select(s => s.Id));
        Assert.Equal("Do you like it?", qa.Slots[0].Text);
        Assert.Equal("target", qa.Slots[1].Speaker);
        Assert.Equal(("t.qa.1", "answer"), DdfPacks.SplitSlot("t.qa.1~a"));
        Assert.Contains("mouth full", events.Single(e => e.Topic == "Topic_A").Slots[1].Label);
    }

    [Fact]
    public void Ddf_copy_and_edits_keep_every_unknown_field()
    {
        var orig = Pack();
        var copy = DdfPacks.MakeCopy(orig, "test.dlg.001.mine", "Test Dialogue (mine)", Path.Combine(_dir, "copy.json"));
        Assert.Equal("copy", copy.Origin);
        Assert.Equal("test.dlg.001", copy.CopiedFrom);
        copy = DdfPacks.SetText(copy, "t.a.1", "line", "You're amazing.");
        copy = DdfPacks.SetText(copy, "t.qa.1", "answer", "Yes!");
        var (added, newId) = DdfPacks.AddLine(copy, "Topic_A", "target", "free", "A new line.");
        copy = DdfPacks.RemoveEntry(added, "t.a.2");
        Assert.Throws<InvalidOperationException>(() => DdfPacks.SetText(copy, "t.qa.1", "line", "x")); // a pair has no single text

        var text = DdfPacks.Serialize(copy);
        var back = DdfPacks.Parse(text, "copy.json", "copy")!;
        var root = JsonNode.Parse(text)!.AsObject();
        // Header: own ID and name, every other header field kept.
        Assert.Equal("test.dlg.001.mine", (string)root["pack"]!["id"]!);
        Assert.Equal(5, (int)root["pack"]!["priority"]!);
        Assert.Equal("3.1", (string)root["pack"]!["schemaVersion"]!);
        // Topic conditions and unknown line fields are kept as they were.
        Assert.Equal(2, (int)root["Topic_A"]!["actorCount"]!);
        Assert.Equal("<=4", (string)root["Topic_A"]!["relationship223"]![1]!);
        Assert.Equal(1, (int)root["Topic_A"]!["lines"]![0]!["customField"]!["x"]!);
        Assert.Equal("A line without an ID", (string)root["Topic_Old"]!["text"]![0]!);
        Assert.Contains("You're amazing.", text); // relaxed escaping: the apostrophe as it is
        Assert.DoesNotContain("\\u0027", text);
        // The edits.
        Assert.Equal("You're amazing.", back.Topics[0].Entries.Single(e => e.Id == "t.a.1").Text);
        Assert.Equal("Yes!", back.Topics[1].Entries.Single().Answer);
        Assert.Contains(back.Topics[0].Entries, e => e.Id == newId && e.Text == "A new line." && newId.StartsWith("ddf.studio."));
        Assert.DoesNotContain(back.Topics[0].Entries, e => e.Id == "t.a.2");
        // Undo of the removal: the entry comes back at its old place.
        var restored = DdfPacks.RestoreEntry(back, orig, "t.a.2");
        Assert.Equal(new[] { "t.a.1", "t.a.2", newId }, restored.Topics[0].Entries.Select(e => e.Id));
        Assert.Empty(DdfPacks.Missing(restored, orig));
        // The original wasn't touched.
        Assert.Equal("You feel so good inside me.", orig.Topics[0].Entries[0].Text);
        Assert.Throws<InvalidOperationException>(() => DdfPacks.SetText(orig, "t.a.1", "line", "x"));
    }

    private GruntProject DdfProject(string mode, out GruntCatalog cat, out DdfContext ctx, DdfPack? pack = null)
    {
        pack ??= Pack();
        var p = new GruntProject { Name = "Vampira", Target = GruntTargets.Ddf, Gender = "female", OutputFolder = Path.Combine(_dir, "out") };
        p.Audio.Format = "fuz";
        p.Ddf.Mode = mode;
        p.Ddf.Root = "VampiraVoice";
        p.Ddf.VoiceProfile = "Vampiravoice.player";
        p.Ddf.DisplayName = "Vampira Voice";
        p.Ddf.Packs.Add(pack.Id);
        cat = new GruntCatalog { Target = GruntTargets.Ddf, Events = DdfPacks.Events(pack) };
        ctx = new DdfContext();
        ctx.Packs[pack.Id] = pack;
        return p;
    }

    private void Assign(GruntProject p, GruntCatalog cat, string topic, string slot)
    {
        var ev = cat.Events.Single(e => e.Topic == topic);
        Assert.Single(GruntService.AddFiles(p, ev, new[] { Wav(slot + ".wav") }, slot));
    }

    [Fact]
    public void Ddf_player_voice_json_has_the_structure_of_the_Vampira_pack()
    {
        var p = DdfProject("player", out var cat, out var ctx);
        Assign(p, cat, "Topic_A", "t.a.1");
        Assign(p, cat, "Topic_QA", "t.qa.1~q");
        Assign(p, cat, "Topic_QA", "t.qa.1~a");
        var plan = GruntService.Plan(p, cat, _dir, null, Tools, null, ctx);
        Assert.False(plan.HasErrors, string.Join("\n", plan.Issues.Where(i => i.Severity == "error").Select(i => i.Text)));

        var json = plan.Files.Single(f => f.Kind == "config");
        Assert.Equal(@"TMSDynamicDialogue\Packs\VampiraVoice\Test_Dialogue_PlayerVoice.json", json.Rel);
        var root = JsonNode.Parse(Encoding.UTF8.GetString(json.Bytes!))!.AsObject();
        var pk = root["pack"]!.AsObject();
        Assert.Equal(new[] { "id", "name", "type", "voiceProfile", "targetPack" }, pk.Select(kv => kv.Key));
        Assert.Equal("test.dlg.001.VampiraVoice", (string)pk["id"]!);
        Assert.Equal("Vampira Voice", (string)pk["name"]!);
        Assert.Equal("voice", (string)pk["type"]!);
        Assert.Equal("Vampiravoice.player", (string)pk["voiceProfile"]!);
        Assert.Equal("test.dlg.001", (string)pk["targetPack"]!);
        Assert.False((bool)root["DISABLED"]!);
        var vo = root["voiceOverrides"]!.AsObject();
        // Lines: voiceFemale with a path relative to Data\Sound, forward slashes, number + first four words.
        Assert.Equal("TMSDynamicDialogue/VampiraVoice/Test_Dialogue/0001_You_feel_so_good.fuz", (string)vo["t.a.1"]!["voiceFemale"]!);
        Assert.Equal(new[] { "voiceFemale" }, vo["t.a.1"]!.AsObject().Select(kv => kv.Key));
        // Pairs: questionVoiceFemale and answerVoiceFemale.
        Assert.Equal(new[] { "questionVoiceFemale", "answerVoiceFemale" }, vo["t.qa.1"]!.AsObject().Select(kv => kv.Key));
        Assert.Equal("TMSDynamicDialogue/VampiraVoice/Test_Dialogue/0004_Yes._I_love_it.fuz", (string)vo["t.qa.1"]!["answerVoiceFemale"]!);
        // Every path in the JSON is a file the export writes (under Sound).
        var audio = plan.Files.Where(f => f.Kind == "audio").Select(f => f.Rel).ToHashSet();
        foreach (var path in vo.SelectMany(kv => kv.Value!.AsObject()).Select(kv => (string)kv.Value!))
            Assert.Contains("Sound\\" + path.Replace('/', '\\'), audio);
        // The line's lip sync text is the pack's text.
        Assert.Equal("You feel so good inside me.", plan.Files.First(f => f.Kind == "audio").Line!.Text);

        // Both voices: the same file in voiceFemale and voiceMale (as the official vanilla player packs do).
        p.Gender = "both";
        var both = JsonNode.Parse(Encoding.UTF8.GetString(GruntService.Plan(p, cat, _dir, null, Tools, null, ctx).Files.Single(f => f.Kind == "config").Bytes!))!;
        Assert.Equal((string)both["voiceOverrides"]!["t.a.1"]!["voiceFemale"]!, (string)both["voiceOverrides"]!["t.a.1"]!["voiceMale"]!);
    }

    [Fact]
    public void Ddf_player_coverage_and_duplicate_checks()
    {
        var p = DdfProject("player", out var cat, out var ctx);
        Assign(p, cat, "Topic_A", "t.a.1");
        var plan = GruntService.Plan(p, cat, _dir, null, Tools, null, ctx);
        var cov = Assert.Single(plan.Issues, i => i.Text.Contains("have no audio"));
        Assert.Equal("warning", cov.Severity);
        Assert.Contains("4 of 5 lines", cov.Text);
        Assert.Contains("t.a.2", cov.Text);
        Assert.Contains("t.qa.1 (question)", cov.Text);

        // A voice pack with the same ID, or another pack with the same voice profile for this dialogue pack: DDF refuses both.
        ctx.Installed.Add(new DdfPack { Id = "test.dlg.001.VampiraVoice", Type = "voice", Path = "C:\\other\\a.json" });
        ctx.Installed.Add(new DdfPack { Id = "other.id", Type = "voice", TargetPack = "test.dlg.001", VoiceProfile = "Vampiravoice.player", Path = "C:\\other\\b.json" });
        var dup = GruntService.Plan(p, cat, _dir, null, Tools, null, ctx);
        Assert.Contains(dup.Issues, i => i.Severity == "error" && i.Text.Contains("installed already"));
        Assert.Contains(dup.Issues, i => i.Severity == "error" && i.Text.Contains("same voice"));

        p.Ddf.VoiceProfile = "auto";
        Assert.Contains(GruntService.Plan(p, cat, _dir, null, Tools, null, new DdfContext { Packs = { [Pack().Id] = Pack() } }).Issues, i => i.Severity == "error" && i.Text.Contains("\"auto\""));
    }

    [Fact]
    public void Ddf_npc_voice_type_follows_the_packs_template_and_packs_a_bsa()
    {
        var p = DdfProject("voicetype", out var cat, out var ctx);
        p.Ddf.VoiceTypes.AddRange(new[] { "FemaleSultry", "FemaleYoungEager" });
        Assign(p, cat, "Topic_A", "t.a.1");
        Assign(p, cat, "Topic_QA", "t.qa.1~a");
        // Without the pack's NPC voice file there is nowhere to put the files.
        Assert.Contains(GruntService.Plan(p, cat, _dir, null, Tools, null, ctx).Issues, i => i.Severity == "error" && i.Text.Contains("no NPC voice file"));

        var tpl = DdfPacks.Parse("""
        { "pack": { "id": "test.dlg.001.VoiceNPC", "name": "NPC", "type": "voice", "targetPack": "test.dlg.001" }, "DISABLED": false,
          "voiceOverrides": {
            "t.a.1": { "voiceTypes": { "[VOICE_TYPE]": "TMSDynamicDialogue\\Test\\VoiceTypes\\[VOICE_TYPE]\\Base\\0001_You_feel_so_good.fuz" } },
            "t.qa.1": { "questionVoiceTypes": { "[VOICE_TYPE]": "TMSDynamicDialogue\\Test\\VoiceTypes\\[VOICE_TYPE]\\QA\\0001_Do.fuz" },
                        "answerVoiceTypes": { "[VOICE_TYPE]": "TMSDynamicDialogue\\Test\\VoiceTypes\\[VOICE_TYPE]\\QA\\0002_Yes.fuz" } } } }
        """, "npc.json", "installed")!;
        Assert.True(tpl.IsTemplate);
        ctx.Templates["test.dlg.001"] = tpl;
        var plan = GruntService.Plan(p, cat, _dir, null, Tools, null, ctx);
        Assert.False(plan.HasErrors, string.Join("\n", plan.Issues.Where(i => i.Severity == "error").Select(i => i.Text)));
        var audio = plan.Files.Where(f => f.Kind == "audio").ToList();
        Assert.Equal(4, audio.Count); // 2 lines × 2 voice types
        Assert.Contains(audio, f => f.Rel == @"Sound\TMSDynamicDialogue\Test\VoiceTypes\FemaleSultry\Base\0001_You_feel_so_good.fuz");
        Assert.Contains(audio, f => f.Rel == @"Sound\TMSDynamicDialogue\Test\VoiceTypes\FemaleYoungEager\QA\0002_Yes.fuz");
        Assert.All(audio, f => Assert.Equal("DDF - Vampira.bsa", f.Bsa));
        Assert.DoesNotContain(plan.Files, f => f.Kind == "config"); // the pack's own NPC voice file names these paths
        var esp = Assert.Single(plan.Files, f => f.Kind == "plugin");
        Assert.Equal("DDF - Vampira.esp", esp.Rel);
        Assert.Equal(Core.Plugins.FixPluginWriter.LoaderBytes(), esp.Bytes);
    }

    [Fact]
    public void Ddf_npc_by_id_writes_voice_types_skypatcher_and_its_own_npc_file_for_a_copy()
    {
        var copy = DdfPacks.MakeCopy(Pack(), "test.dlg.001.mine", "Mine", Path.Combine(_dir, "mine.json"));
        var p = DdfProject("npc", out var cat, out var ctx, copy);
        p.Ddf.Bsa = false;
        p.Ddf.Npcs.Add(new DdfNpc { Ref = "Skyrim.esm|01A69A", Name = "Ysolda", VoiceType = "DDF_Ysolda" });
        Assign(p, cat, "Topic_A", "t.a.1");
        var plan = GruntService.Plan(p, cat, _dir, null, Tools, null, ctx);
        Assert.False(plan.HasErrors, string.Join("\n", plan.Issues.Where(i => i.Severity == "error").Select(i => i.Text)));
        Assert.Contains(plan.Issues, i => i.Severity == "warning" && i.Text.Contains("new voice type"));
        // The copy's dialogue file, and its own NPC voice file covering every line with [VOICE_TYPE].
        Assert.Contains(plan.Files, f => f.Rel == @"TMSDynamicDialogue\Packs\test_dlg_001_mine\test_dlg_001_mine.json");
        var npcJson = plan.Files.Single(f => f.Rel.EndsWith("_NPCVoices.json"));
        var vo = JsonNode.Parse(Encoding.UTF8.GetString(npcJson.Bytes!))!["voiceOverrides"]!.AsObject();
        Assert.Equal(4, vo.Count); // every entry of the copy
        Assert.Equal(@"TMSDynamicDialogue\test_dlg_001_mine\VoiceTypes\[VOICE_TYPE]\0001_You_feel_so_good.fuz", (string)vo["t.a.1"]!["voiceTypes"]!["[VOICE_TYPE]"]!);
        var a = Assert.Single(plan.Files, f => f.Kind == "audio");
        Assert.Equal(@"Sound\TMSDynamicDialogue\test_dlg_001_mine\VoiceTypes\DDF_Ysolda\0001_You_feel_so_good.fuz", a.Rel);
        Assert.Null(a.Bsa);
        var ini = Encoding.UTF8.GetString(plan.Files.Single(f => f.Kind == "skypatcher").Bytes!);
        Assert.Contains("filterByNPCs=Skyrim.esm|1A69A:voiceType=DDF - Vampira.esp|800", ini);
        var esp = plan.Files.Single(f => f.Kind == "plugin");
        Assert.Contains("DDF_Ysolda", Encoding.ASCII.GetString(esp.Bytes!));
    }

    // ------------------------------------------------------------------ PPA

    [Fact]
    public void Ppa_toml_reader_handles_trailing_commas_lists_over_lines_and_comments()
    {
        var problems = new List<string>();
        var doc = PpaCatalog.ParseToml("""
        Inherits = ["base"]
        [Settings]
        MasterVolume = 1.0 # loud
        [[VoicePreset]]
        Name = "a"
        Priority = -990
        Sounds = [
          "Sound\\Fx\\x\\a-*.wav", # first
        ]
        [VoicePreset.Predicates]
        PenetratedSites = ["Vagina", "!Mouth",]
        [[VoicePreset.Triggers]]
        Type = 'Speed'
        Gap = [0.5, 0.1]
        """, problems);
        Assert.Empty(problems);
        var preset = (Dictionary<string, object?>)((List<object?>)doc["VoicePreset"]!)[0]!;
        Assert.Equal(-990L, preset["Priority"]);
        Assert.Equal(new object?[] { @"Sound\Fx\x\a-*.wav" }, (List<object?>)preset["Sounds"]!);
        Assert.Equal(2, ((List<object?>)((Dictionary<string, object?>)preset["Predicates"]!)["PenetratedSites"]!).Count);
        Assert.Equal("Speed", ((Dictionary<string, object?>)((List<object?>)preset["Triggers"]!)[0]!)["Type"]);
    }

    private GruntProject PpaProject(out GruntCatalog cat)
    {
        var p = new GruntProject { Name = "Vaelira", Target = GruntTargets.Ppa, Gender = "female", OutputFolder = Path.Combine(_dir, "out") };
        p.Audio.Format = "wav";
        p.Ppa.PackName = "Vaelira";
        cat = GruntCatalogs.BuiltIn(GruntTargets.Ppa);
        return p;
    }

    [Fact]
    public void Ppa_export_toml_parses_and_matches_the_example_structure()
    {
        var p = PpaProject(out var cat);
        Assert.Equal(16, cat.Events.Count);
        GruntService.AddFiles(p, cat.Events.Single(e => e.Folder == "moan_calm"), new[] { Wav("m1.wav"), Wav("m2.wav") });
        GruntService.AddFiles(p, cat.Events.Single(e => e.Folder == "cum_mouth"), new[] { Wav("c1.wav") });
        var plan = GruntService.Plan(p, cat, _dir, null, Tools);
        Assert.False(plan.HasErrors, string.Join("\n", plan.Issues.Where(i => i.Severity == "error").Select(i => i.Text)));
        Assert.Contains(plan.Files, f => f.Rel == @"Sound\Fx\Vaelira\moan_calm\moan_calm-01.wav" && f.Format == "ppawav");
        var toml = plan.Files.Single(f => f.Kind == "config");
        Assert.Equal(@"SKSE\Plugins\ppa-voice-configs\Vaelira.toml", toml.Rel);
        var text = Encoding.UTF8.GetString(toml.Bytes!);
        Assert.Contains("[Settings]\r\nMasterVolume = 1.0", text);
        var cfg = PpaCatalog.ReadConfig(text);
        Assert.Empty(cfg.Problems);
        Assert.Equal(2, cfg.Presets.Count);
        var (moan, sounds) = cfg.Presets[0];
        Assert.Equal("moan_calm", moan.Name);
        Assert.Equal(20, moan.Priority);
        Assert.Equal(new[] { @"Sound\Fx\Vaelira\moan_calm\moan_calm-*.wav" }, sounds);
        Assert.Equal(new[] { 1 }, moan.Sex);
        Assert.Equal(new[] { "Skyrim.esm|000007" }, moan.BaseIds);
        Assert.Equal(new[] { "Vagina", "Anus", "!Mouth" }, moan.PenetratedSites);
        Assert.Equal(1.0, moan.SpeedMin);
        Assert.Equal(24.5, moan.SpeedMax);
        var t = Assert.Single(moan.Triggers);
        Assert.Equal("Speed", t.Type);
        Assert.Equal(new[] { 1.0, 24.5 }, t.SpeedRange);
        Assert.Equal(new[] { 0.5, 0.1 }, t.Gap);
        var cum = cfg.Presets[1].Preset;
        Assert.Equal("CumInMouth", cum.Triggers.Single().Type);
        Assert.Equal(3.0, cum.Triggers.Single().Delay);

        // NPCs: voice types OR races (PPA needs all of a preset's lists to match, so each list gets its own preset).
        p.Ppa.Who = "npc"; p.Ppa.Sex = "male"; p.Ppa.Races.Add("Skyrim.esm|FF013746"); p.Ppa.VoiceTypes.Add("MaleNord");
        var npcCfg = PpaCatalog.ReadConfig(Encoding.UTF8.GetString(GruntService.Plan(p, cat, _dir, null, Tools).Files.Single(f => f.Kind == "config").Bytes!));
        var byVt = npcCfg.Presets.Single(x => x.Preset.Name == "moan_calm_voicetypes").Preset;
        var byRace = npcCfg.Presets.Single(x => x.Preset.Name == "moan_calm_races").Preset;
        Assert.Empty(byVt.BaseIds);
        Assert.Equal(new[] { 0 }, byVt.Sex);
        Assert.Equal(new[] { "MaleNord" }, byVt.VoiceTypes);
        Assert.Empty(byVt.Races);
        Assert.Equal(new[] { "Skyrim.esm|013746" }, byRace.Races); // the typed load-order byte is dropped
        Assert.Empty(byRace.VoiceTypes);
        Assert.Equal(4, npcCfg.Presets.Count); // two groups, two lists each
        // NPCs with no list at all: a warning that the groups play for every actor, the player too.
        p.Ppa.Races.Clear(); p.Ppa.VoiceTypes.Clear();
        Assert.Contains(GruntService.Plan(p, cat, _dir, null, Tools).Issues, i => i.Severity == "warning" && i.Text.Contains("your player too"));
    }

    [Fact]
    public void Ppa_import_maps_built_in_groups_keeps_project_settings_and_reimports_without_doubles()
    {
        var mod = Path.Combine(_dir, "mod");
        var cfgDir = Path.Combine(mod, "SKSE", "Plugins", "ppa-voice-configs");
        Directory.CreateDirectory(cfgDir);
        var snd = Path.Combine(mod, "Sound", "Fx", "myvoices", "moan");
        Directory.CreateDirectory(snd);
        foreach (var n in new[] { "moans-1.wav", "moans-2.wav", "other.wav" }) File.Copy(Wav(n), Path.Combine(snd, n));
        Directory.CreateDirectory(Path.Combine(mod, "Sound", "Fx", "myvoices", "odd"));
        File.Copy(Wav("odd1.wav"), Path.Combine(mod, "Sound", "Fx", "myvoices", "odd", "odd-1.wav"));
        var toml = Path.Combine(cfgDir, "my_first_voice.toml");
        File.WriteAllText(toml, """
        [Settings]
        MasterVolume = 0.8

        [[VoicePreset]]
        Name = "Moancalm"
        Priority = 20
        Sounds = ["Sound\\Fx\\myvoices\\moan\\moans-*.wav"]

        [VoicePreset.Predicates]
        Sex = [1]
        BaseIDs = ["Skyrim.esm|000007"]
        PenetratedSites = ["Vagina", "Anus", "!Mouth",]
        SomethingNew = 3

        [[VoicePreset.Triggers]]
        Type = "Speed"
        SpeedRange = [1.0, 24.5]
        Gap = [0.5, 0.1]

        [[VoicePreset]]
        Name = "Something odd"
        Priority = 5
        Sounds = ["Sound\\Fx\\myvoices\\odd\\odd-*.wav"]

        [[VoicePreset.Triggers]]
        Type = "Interval"
        Interval = 3.0
        """);
        var p = PpaProject(out var cat);
        p.Ppa.PackName = "Keep"; p.Ppa.Who = "player"; p.Gender = "both";
        var (files, groups, notes) = GruntService.ImportPpaPack(p, cat, mod);
        Assert.Equal(3, files); // other.wav doesn't match moans-*.wav
        Assert.Equal(2, groups);
        // The project's own settings stay.
        Assert.Equal("Keep", p.Ppa.PackName);
        Assert.Equal("both", p.Gender);
        Assert.Equal(1.0, p.Ppa.MasterVolume);
        Assert.Contains(notes, n => n.Contains("master volume"));
        // Moancalm is the built-in "Calm moans" group: it takes the pack's settings; the other preset becomes a project group.
        var calm = cat.Events.Single(e => e.Folder == "moan_calm");
        Assert.Equal(2, GruntService.State(p, calm.Id).Lines.Count);
        Assert.Equal("Moancalm", p.Ppa.Presets[calm.Id].Name);
        Assert.Contains("SomethingNew = 3", p.Ppa.Presets[calm.Id].ExtraPredicates);
        Assert.Contains(notes, n => n.Contains("Moancalm → Calm moans"));
        var odd = Assert.Single(p.Ppa.Groups);
        Assert.Equal("Something odd", odd.Label);
        // Importing again adds nothing and makes no second group.
        var again = GruntService.ImportPpaPack(p, cat, mod);
        Assert.Equal(0, again.Files);
        Assert.Single(p.Ppa.Groups);
        // Exported again: the pack's own who-settings and the unknown predicate are kept.
        var back = PpaCatalog.ReadConfig(GruntService.BuildPpaToml(p, new[] { (calm, 2) })).Presets.Single().Preset;
        Assert.Equal(new[] { "Skyrim.esm|000007" }, back.BaseIds);
        Assert.Equal(new[] { 1 }, back.Sex);
        Assert.Contains("SomethingNew = 3", back.ExtraPredicates);
    }

    [Fact]
    public void Ppa_toml_reader_refuses_deep_nesting_and_strings_round_trip()
    {
        var problems = new List<string>();
        var doc = PpaCatalog.ParseToml("x = " + new string('[', 5000) + new string(']', 5000) + "\ny = 1", problems);
        Assert.Contains(problems, x => x.Contains("nested"));
        Assert.Equal(1L, doc["y"]);
        var nasty = "a \"quote\", a \\ backslash,\na new line\tand a tab\u0001";
        var back = PpaCatalog.ParseToml("v = " + PpaCatalog.TomlValue(nasty), problems = new());
        Assert.Empty(problems);
        Assert.Equal(nasty, back["v"]);
    }

    [Fact]
    public void Ddf_and_ppa_never_copy_from_pcht_or_spvs()
    {
        Assert.True(GruntService.CanCopyBetween(GruntTargets.Pcht, GruntTargets.Spvs));
        Assert.True(GruntService.CanCopyBetween(GruntTargets.Ddf, GruntTargets.Ddf));
        Assert.False(GruntService.CanCopyBetween(GruntTargets.Pcht, GruntTargets.Ddf));
        Assert.False(GruntService.CanCopyBetween(GruntTargets.Spvs, GruntTargets.Ppa));
        Assert.False(GruntService.CanCopyBetween(GruntTargets.Ddf, GruntTargets.Ppa));
        var into = new GruntProject { Target = GruntTargets.Ddf };
        var from = new GruntProject { Target = GruntTargets.Pcht };
        Assert.Throws<InvalidOperationException>(() => GruntService.ImportProject(into, new GruntCatalog(), from, GruntCatalogs.BuiltIn(GruntTargets.Pcht), _dir, _dir));
        Assert.Throws<InvalidOperationException>(() => GruntService.ImportPackFolder(new GruntProject { Target = GruntTargets.Ppa }, new GruntCatalog(), _dir));
        Assert.Equal("DDF", GruntTargets.Short(GruntTargets.Ddf));
        Assert.Equal("Penetration Physics", GruntTargets.Name(GruntTargets.Ppa));
    }

    private static string? Ffmpeg()
    {
        foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var f = Path.Combine(d, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
            if (File.Exists(f)) return f;
        }
        return null;
    }

    [Fact]
    public async Task Files_planned_into_a_bsa_are_packed_and_only_the_bsa_stays()
    {
        if (Ffmpeg() is not { } ff) return;
        var tools = new Core.Tools.ExternalTools { FfmpegPath = ff, FaceFxWrapperPath = "" };
        var p = new GruntProject { Name = "B", Target = GruntTargets.Ddf, OutputFolder = Path.Combine(_dir, "out") };
        p.Audio.Format = "wav";
        var l1 = new GruntLine { Source = Wav("a.wav") };
        var l2 = new GruntLine { Source = Wav("b.wav") };
        GruntExportPlan Plan(params (string Rel, GruntLine L)[] audio)
        {
            var plan = new GruntExportPlan();
            foreach (var (rel, l) in audio) plan.Files.Add(new PlannedFile { Rel = rel, Kind = "audio", Line = l, Format = "wav", Bsa = "Pack.bsa" });
            plan.Files.Add(new PlannedFile { Rel = "Pack.esp", Kind = "plugin", Bytes = Core.Plugins.FixPluginWriter.LoaderBytes() });
            return plan;
        }
        var cat = new GruntCatalog { Target = GruntTargets.Ddf };
        await GruntService.ExportAsync(p, cat, Plan((@"Sound\X\VoiceTypes\FemaleSultry\0001_a.wav", l1), (@"Sound\X\VoiceTypes\FemaleSultry\0002_b.wav", l2)), _dir, tools, null, CancellationToken.None);
        var outDir = Path.Combine(_dir, "out");
        Assert.True(File.Exists(Path.Combine(outDir, "Pack.bsa")));
        Assert.False(Directory.Exists(Path.Combine(outDir, "Sound"))); // nothing loose
        Assert.Equal(new[] { "Pack.esp", "Pack.bsa" }, p.ExportedFiles);
        using (var bsa = Core.Archives.BsaArchive.Open(Path.Combine(outDir, "Pack.bsa")))
        {
            Assert.Equal(2, bsa.Entries.Count);
            Assert.NotNull(bsa.Read(@"sound\x\voicetypes\femalesultry\0002_b.wav"));
        }
        // A second export with one file: the BSA is rebuilt; no stray files appear.
        await GruntService.ExportAsync(p, cat, Plan((@"Sound\X\VoiceTypes\FemaleSultry\0001_a.wav", l1)), _dir, tools, null, CancellationToken.None);
        using (var bsa = Core.Archives.BsaArchive.Open(Path.Combine(outDir, "Pack.bsa"))) Assert.Single(bsa.Entries);
        Assert.Equal(2, Directory.EnumerateFiles(outDir, "*", SearchOption.AllDirectories).Count());
    }

    [Fact]
    public void Ddf_npc_template_paths_shared_by_several_lines_are_planned_once_with_a_warning()
    {
        var p = DdfProject("voicetype", out var cat, out var ctx);
        p.Ddf.VoiceTypes.Add("FemaleSultry");
        Assign(p, cat, "Topic_A", "t.a.1");
        Assign(p, cat, "Topic_A", "t.a.2");
        ctx.Templates["test.dlg.001"] = DdfPacks.Parse("""
        { "pack": { "id": "n", "type": "voice", "targetPack": "test.dlg.001" }, "voiceOverrides": {
          "t.a.1": { "voiceTypes": { "[VOICE_TYPE]": "TMSDynamicDialogue\\T\\VoiceTypes\\[VOICE_TYPE]\\0001_Same.fuz" } },
          "t.a.2": { "voiceTypes": { "[VOICE_TYPE]": "TMSDynamicDialogue\\T\\VoiceTypes\\[VOICE_TYPE]\\0001_Same.fuz" } } } }
        """, "n.json", "installed")!;
        var plan = GruntService.Plan(p, cat, _dir, null, Tools, null, ctx);
        Assert.Single(plan.Files, f => f.Kind == "audio");
        Assert.Contains(plan.Issues, i => i.Severity == "warning" && i.Text.Contains("share one file"));
        Assert.Equal(plan.Files.Count, plan.Files.Select(f => f.Rel).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public async Task Export_writes_a_path_listed_twice_once_and_lists_only_what_it_wrote()
    {
        var p = new GruntProject { Name = "D", Target = GruntTargets.Ddf, OutputFolder = Path.Combine(_dir, "out2") };
        var plan = new GruntExportPlan();
        plan.Files.Add(new PlannedFile { Rel = @"A\x.json", Kind = "config", Bytes = new byte[] { 1 } });
        plan.Files.Add(new PlannedFile { Rel = @"a\X.json", Kind = "config", Bytes = new byte[] { 2 } });
        await GruntService.ExportAsync(p, new GruntCatalog(), plan, _dir, new Core.Tools.ExternalTools { FfmpegPath = "", FaceFxWrapperPath = "" }, null, CancellationToken.None);
        Assert.Equal(new[] { @"A\x.json" }, p.ExportedFiles);
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(Path.Combine(_dir, "out2", "A", "x.json")));
    }

    [Fact]
    public void Ddf_scan_reports_a_bad_file_by_path_and_keeps_every_other_pack()
    {
        var mods = Path.Combine(_dir, "mods");
        var good = Path.Combine(mods, "Good", "TMSDynamicDialogue", "Packs", "G");
        var bad = Path.Combine(mods, "Bad", "TMSDynamicDialogue", "Packs", "B");
        Directory.CreateDirectory(good); Directory.CreateDirectory(bad);
        File.WriteAllText(Path.Combine(good, "g.json"), Dialogue);
        File.WriteAllText(Path.Combine(bad, "dup.json"), "{ \"pack\": { \"id\": \"x\" }, \"T\": {}, \"T\": {} }");
        File.WriteAllText(Path.Combine(bad, "broken.json"), "{ nope");
        var problems = new List<string>();
        var packs = DdfPacks.Scan(mods, null, problems);
        Assert.Single(packs);
        Assert.Equal(2, problems.Count);
        Assert.Contains(problems, x => x.Contains("dup.json"));
        Assert.Contains(problems, x => x.Contains("broken.json"));
        Assert.False(DdfPacks.TryParse("{ \"pack\": { \"id\": \"x\" }, \"a\": 1, \"a\": 2 }", "x", "installed", out _, out var why));
        Assert.NotEmpty(why);
    }

    [Fact]
    public void Ddf_pack_files_never_take_another_packs_file_name()
    {
        var dir = Path.Combine(_dir, "lib");
        Directory.CreateDirectory(dir);
        var f1 = DdfPacks.FileFor(dir, "a.b");
        File.WriteAllText(f1, "{ \"pack\": { \"id\": \"a.b\", \"type\": \"dialogue\" } }");
        var f2 = DdfPacks.FileFor(dir, "a_b"); // the same safe name, another pack
        Assert.NotEqual(f1, f2);
        Assert.Equal(f1, DdfPacks.FileFor(dir, "a.b")); // the same pack: its own file (an update)
    }

    [Fact]
    public void Ddf_takes_never_land_on_another_line()
    {
        var pack = Pack();
        var ev = DdfPacks.Events(pack).Single(e => e.Topic == "Topic_A");
        var st = new GruntEventState();
        Assert.Null(GruntService.SlotForTake(ev, st, "gone.line", GruntTargets.Ddf, out var why));
        Assert.Contains("isn't in the pack", why);
        Assert.Equal("t.a.1", GruntService.SlotForTake(ev, st, "", GruntTargets.Ddf, out _)!.Id);
        st.Lines.Add(new GruntLine { Slot = "t.a.1" }); st.Lines.Add(new GruntLine { Slot = "t.a.2" });
        Assert.Null(GruntService.SlotForTake(ev, st, "", GruntTargets.Ddf, out why)); // every line has audio
        var empty = new GruntEventDef { Kind = "slots" };
        Assert.Null(GruntService.SlotForTake(empty, new GruntEventState(), "", GruntTargets.Ddf, out why));
        Assert.Contains("no lines", why);
        // PCHT shouts keep their old way: the first part when every part is filled.
        Assert.Equal("t.a.1", GruntService.SlotForTake(ev, st, "", GruntTargets.Pcht, out _)!.Id);
    }

    [Fact]
    public void Project_ids_for_delete_must_be_real_ids()
    {
        Assert.True(GruntService.ValidProjectId("k8jbc4fr"));
        Assert.False(GruntService.ValidProjectId("ddf"));
        Assert.False(GruntService.ValidProjectId(""));
        Assert.False(GruntService.ValidProjectId(".."));
        Assert.False(GruntService.ValidProjectId("ab/cd"));
        Assert.False(GruntService.ValidProjectId("ABCD1234"));
    }

    [Fact]
    public void Ddf_copy_needs_the_original_off_and_keeps_the_originals_npc_voices_for_unchanged_lines()
    {
        var orig = Pack();
        var copy = DdfPacks.MakeCopy(orig, "test.dlg.001.mine", "Mine", Path.Combine(_dir, "mine.json"));
        copy = DdfPacks.SetText(copy, "t.a.2", "line", "Changed words.");
        var p = DdfProject("player", out var cat, out var ctx, copy);
        Assign(p, cat, "Topic_A", "t.a.1");
        ctx.Originals[copy.Id] = orig;
        ctx.Templates[orig.Id] = DdfPacks.Parse("""
        { "pack": { "id": "n", "type": "voice", "targetPack": "test.dlg.001" }, "voiceOverrides": {
          "t.a.1": { "voiceTypes": { "[VOICE_TYPE]": "TMSDynamicDialogue\\Off\\VoiceTypes\\[VOICE_TYPE]\\0001_a.fuz" } },
          "t.a.2": { "voiceTypes": { "[VOICE_TYPE]": "TMSDynamicDialogue\\Off\\VoiceTypes\\[VOICE_TYPE]\\0002_b.fuz" } } } }
        """, "n.json", "installed")!;
        var installedOrig = Pack(); installedOrig.Path = @"C:\mods\Orig\x.json";
        ctx.Installed.Add(installedOrig);
        var plan = GruntService.Plan(p, cat, _dir, null, Tools, null, ctx);
        Assert.Contains(plan.Issues, i => i.Severity == "error" && i.Text.Contains("must be off"));
        ctx.Installed.Clear();
        plan = GruntService.Plan(p, cat, _dir, null, Tools, null, ctx);
        Assert.False(plan.HasErrors, string.Join("\n", plan.Issues.Where(i => i.Severity == "error").Select(i => i.Text)));
        var vo = JsonNode.Parse(Encoding.UTF8.GetString(plan.Files.Single(f => f.Rel.EndsWith("_NPCVoices.json")).Bytes!))!["voiceOverrides"]!;
        Assert.Equal(@"TMSDynamicDialogue\Off\VoiceTypes\[VOICE_TYPE]\0001_a.fuz", (string)vo["t.a.1"]!["voiceTypes"]!["[VOICE_TYPE]"]!); // unchanged: the original's file
        Assert.StartsWith(@"TMSDynamicDialogue\test_dlg_001_mine\VoiceTypes\", (string)vo["t.a.2"]!["voiceTypes"]!["[VOICE_TYPE]"]!); // changed: its own
        Assert.Contains(plan.Notes, n => n.Contains("don't play your copy"));
    }

    [Fact]
    public void Ddf_partner_name_is_left_out_of_audio_text_and_file_names()
    {
        Assert.Equal("Stay close to me.", DdfPacks.WithoutPlaceholders("Stay close to me, {partnerName}."));
        Assert.Equal("Oh, you feel good.", DdfPacks.WithoutPlaceholders("Oh, {partnerName}, you feel good."));
        Assert.Equal("0141_Stay_close_to_me", DdfPacks.FileStem(141, "Stay close to me, {partnerName}."));
        Assert.Equal("0002_Mmm", DdfPacks.FileStem(2, "Mmm, {partnerName}."));
        Assert.Equal("0003_Cafe_deja_vu", DdfPacks.FileStem(3, "Café déjà vu…"));
        var p = DdfProject("player", out var cat, out var ctx);
        Assign(p, cat, "Topic_A", "t.a.2");
        var a = GruntService.Plan(p, cat, _dir, null, Tools, null, ctx).Files.Single(f => f.Kind == "audio");
        Assert.Equal("Mmm.", a.Line!.Text);
        Assert.EndsWith(@"0002_Mmm.fuz", a.Rel);
    }

    [Fact]
    public void Ddf_copy_file_numbers_stay_when_lines_are_added_or_removed()
    {
        var copy = DdfPacks.MakeCopy(Pack(), "test.dlg.001.mine", "Mine", Path.Combine(_dir, "mine.json"));
        int N(DdfPack c, string slot) => DdfPacks.Numbered(c).Single(x => x.Slot.Id == slot).N;
        Assert.Equal(4, N(copy, "t.qa.1~a"));
        var (added, newId) = DdfPacks.AddLine(copy, "Topic_A", "target", "free", "New.");
        var removed = DdfPacks.RemoveEntry(added, "t.a.1");
        Assert.Equal(4, N(removed, "t.qa.1~a"));  // later files keep their numbers
        Assert.Equal(2, N(removed, "t.a.2"));
        Assert.Equal(6, N(removed, newId));       // a new line gets the next free number
        var restored = DdfPacks.RestoreEntry(removed, Pack(), "t.a.1");
        Assert.Equal(1, N(restored, "t.a.1"));    // and a restored one its old number
        Assert.Equal(DdfPacks.Numbered(restored).Count, DdfPacks.Numbered(restored).Select(x => x.N).Distinct().Count());
    }

    [Fact]
    public void Form_ids_drop_a_typed_load_order_byte()
    {
        Assert.Equal("Skyrim.esm|01A69A", GruntService.NormalizeFormRef("Skyrim.esm|01A69A"));
        Assert.Equal("Skyrim.esm|01A69A", GruntService.NormalizeFormRef(" Skyrim.esm | 0x0001A69A "));
        Assert.Equal("Skyrim.esm|013746", GruntService.NormalizeFormRef("Skyrim.esm|FF013746"));
        Assert.Equal("My.esp|012345", GruntService.NormalizeFormRef("My.esp|05012345"));
        Assert.Equal("Light.esl|000ABC", GruntService.NormalizeFormRef("Light.esl|FE012ABC"));
        Assert.Equal("Mod.esp|000ABC", GruntService.NormalizeFormRef("Mod.esp|FE012ABC")); // an FE ID is a light plugin's
        Assert.Null(GruntService.NormalizeFormRef("Nord"));
        Assert.Null(GruntService.NormalizeFormRef("Skyrim.esm|XYZ"));
    }

    [Fact]
    public void Ddf_text_edits_match_the_entry_kind_and_use_plain_characters()
    {
        var copy = DdfPacks.MakeCopy(Pack(), "test.dlg.001.mine", "Mine", Path.Combine(_dir, "mine.json"));
        Assert.Throws<InvalidOperationException>(() => DdfPacks.SetText(copy, "t.a.1", "question", "x")); // a line has no question
        Assert.Throws<InvalidOperationException>(() => DdfPacks.SetText(copy, "t.qa.1", "line", "x"));    // a pair has no single text
        var c2 = DdfPacks.SetText(copy, "t.a.1", "line", "“Don’t” stop—please…");
        Assert.Equal("\"Don't\" stop-please...", c2.Topics[0].Entries[0].Text);
        Assert.DoesNotContain("question", c2.Root["Topic_A"]!["lines"]![0]!.AsObject().Select(kv => kv.Key));
        Assert.Equal("You feel so good inside me.", copy.Topics[0].Entries[0].Text); // the copy passed in isn't changed
    }

    [Fact]
    public void Ddf_scan_of_an_mo2_mods_folder_reads_only_the_profiles_switched_on_mods()
    {
        var mo2 = Path.Combine(_dir, "MO2");
        var mods = Path.Combine(mo2, "mods");
        foreach (var m in new[] { "On", "Off" })
        {
            var d = Path.Combine(mods, m, "TMSDynamicDialogue", "Packs", "X");
            Directory.CreateDirectory(d);
            File.WriteAllText(Path.Combine(d, "p.json"), Dialogue.Replace("test.dlg.001", "pack." + m));
        }
        File.WriteAllText(Path.Combine(mo2, "ModOrganizer.ini"), "[General]\r\nselected_profile=@ByteArray(Main Game)\r\n");
        Directory.CreateDirectory(Path.Combine(mo2, "profiles", "Main Game"));
        File.WriteAllText(Path.Combine(mo2, "profiles", "Main Game", "modlist.txt"), "# This file was automatically generated by Mod Organizer.\r\n+On\r\n-Off\r\n", new UTF8Encoding(false));
        var packs = DdfPacks.Scan(mods, null, new List<string>());
        Assert.Equal(new[] { "pack.On" }, packs.Select(p => p.Id));
        Assert.Equal("Main Game", Mo2Profile.For(mods)!.Name);
        Assert.False(packs[0].MaybeDisabled);
    }

    // ------------------------------------------------------------------ real data (the user's downloads, extracted)

    private static string? Refs(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } d && Directory.Exists(d) ? d : null;

    [Fact]
    public void Real_ddf_vol1_dialogues_and_vampira_voice_pack()
    {
        if (Refs("DBVO_DDF_REFS") is not { } refs) return; // research\ddf with nsfw1dlg and vampira extracted
        var problems = new List<string>();
        var packs = DdfPacks.Scan(Path.Combine(refs, "nsfw1dlg"), null, problems);
        var dialogue = packs.Where(x => x.Type == "dialogue").ToList();
        Assert.Equal(8, dialogue.Count);
        Assert.Equal(393, dialogue.Sum(x => x.Lines));
        Assert.Equal(96, dialogue.Sum(x => x.Pairs));
        Assert.Equal(8, packs.Count(x => x.IsTemplate));

        var p = new GruntProject { Name = "Vampira", Target = GruntTargets.Ddf, Gender = "female", OutputFolder = Path.Combine(_dir, "out") };
        p.Ddf.Root = "VampiraVoice"; p.Ddf.VoiceProfile = "Vampiravoice.player";
        var ctx = new DdfContext();
        foreach (var d in dialogue) { p.Ddf.Packs.Add(d.Id); ctx.Packs[d.Id] = d; }
        var cat = new GruntCatalog { Target = GruntTargets.Ddf, Events = dialogue.SelectMany(DdfPacks.Events).ToList() };
        var vampira = Directory.EnumerateDirectories(Path.Combine(refs, "vampira")).First();
        var (files, events, notes) = GruntService.ImportDdfVoicePack(p, cat, ctx, vampira, Path.Combine(_dir, "proj"));
        Assert.True(files >= 570, $"{files} files; {string.Join(" ", notes)}");
        // Export plan: one voice JSON per dialogue pack, same override IDs and fields as Vampira's own files.
        p.Audio.Format = "fuz";
        var plan = GruntService.Plan(p, cat, _dir, null, Tools, null, ctx);
        Assert.False(plan.HasErrors, string.Join("\n", plan.Issues.Where(i => i.Severity == "error").Select(i => i.Text)));
        var ours = plan.Files.Where(f => f.Kind == "config").Select(f => JsonNode.Parse(Encoding.UTF8.GetString(f.Bytes!))!.AsObject()).ToDictionary(o => (string)o["pack"]!["targetPack"]!);
        Assert.Equal(8, ours.Count);
        foreach (var f in Directory.EnumerateFiles(vampira, "*.json", SearchOption.AllDirectories))
        {
            var theirs = JsonNode.Parse(File.ReadAllText(f))!.AsObject();
            var mine = ours[(string)theirs["pack"]!["targetPack"]!];
            Assert.Equal(theirs["pack"]!.AsObject().Select(kv => kv.Key), mine["pack"]!.AsObject().Select(kv => kv.Key));
            Assert.Equal((string)theirs["pack"]!["voiceProfile"]!, (string)mine["pack"]!["voiceProfile"]!);
            var tv = theirs["voiceOverrides"]!.AsObject(); var mv = mine["voiceOverrides"]!.AsObject();
            Assert.Equal(tv.Select(kv => kv.Key).OrderBy(x => x), mv.Select(kv => kv.Key).OrderBy(x => x));
            foreach (var (id, o) in tv) Assert.Equal(o!.AsObject().Select(kv => kv.Key), mv[id]!.AsObject().Select(kv => kv.Key));
        }
    }

    [Fact]
    public void Real_ppa_example_packs_import_and_export_again()
    {
        if (Refs("DBVO_PPA_REFS") is not { } refs) return; // research\ppa with vaelira and malenpc extracted
        foreach (var (name, presets) in new[] { ("vaelira", 16), ("malenpc", 71) })
        {
            var p = new GruntProject { Name = name, Target = GruntTargets.Ppa, OutputFolder = Path.Combine(_dir, "out-" + name) };
            p.Audio.Format = "wav";
            if (name == "malenpc") { p.Ppa.Who = "npc"; p.Ppa.Sex = "any"; }
            var cat = GruntCatalogs.BuiltIn(GruntTargets.Ppa);
            var (files, groups, notes) = GruntService.ImportPpaPack(p, cat, Path.Combine(refs, name));
            Assert.Equal(presets, groups);
            Assert.True(files > 0, string.Join(" ", notes));
            var orig = PpaCatalog.ReadConfig(File.ReadAllText(Directory.EnumerateFiles(Path.Combine(refs, name), "*.toml", SearchOption.AllDirectories).First()));
            var used = cat.Events.Where(e => GruntService.State(p, e.Id).Lines.Count > 0).Select(e => (e, GruntService.State(p, e.Id).Lines.Count)).ToList();
            var again = PpaCatalog.ReadConfig(GruntService.BuildPpaToml(p, used));
            Assert.Empty(again.Problems);
            Assert.Equal(used.Count, again.Presets.Count); // every group that found its files is written again
            // Same predicates and triggers for each preset (by name).
            foreach (var (pr, _) in again.Presets)
            {
                var o = orig.Presets.First(x => x.Preset.Name == pr.Name || pr.Name.StartsWith(x.Preset.Name + "_")).Preset;
                Assert.Equal(o.Priority, pr.Priority);
                Assert.Equal(o.Sex, pr.Sex);
                Assert.Equal(o.Races, pr.Races);
                Assert.Equal(o.PenetratedSites, pr.PenetratedSites);
                Assert.Equal(o.Contexts, pr.Contexts);
                Assert.Equal(o.Triggers.Select(t => (t.Type, t.Interval, t.RandomChance, t.MinDelay, t.Delay)), pr.Triggers.Select(t => (t.Type, t.Interval, t.RandomChance, t.MinDelay, t.Delay)));
            }
        }
    }

    [Fact]
    public void A_female_voice_hides_the_lines_only_a_male_speaker_or_male_player_says()
    {
        var json = """
        { "pack": {"id":"t.sex.001","name":"Sex test","type":"dialogue"},
          "MaleActor": { "event":"scene", "actorSex":"male", "lines":[
              {"id":"a1","speaker":"actor","text":"Said by a male actor."},
              {"id":"a2","speaker":"target","text":"Said by the target, sex open."} ] },
          "PlayerMale": { "event":"scene", "playerSex":"m", "lines":[ {"id":"p1","speaker":"partner","text":"Needs a male player."} ] },
          "Named": { "event":"scene", "lines":[ {"id":"n1","speaker":"female","text":"A woman says this."}, {"id":"n2","speaker":"male","text":"A man says this."},
              {"id":"n3","speaker":"target","targetSex":"female","text":"Line-level condition."} ] },
          "QA": { "event":"scene", "pairs":[ {"id":"q1","questionSpeaker":"actor","question":"Q?","answerSpeaker":"target","answer":"A.","questionSex":"male"} ] } }
        """;
        Assert.True(DdfPacks.TryParse(json, "x.json", "added", out var pack, out var why), why);
        List<GruntEventDef> Ev() => DdfPacks.Events(pack!);

        var female = Ev();
        int hidden = DdfPacks.FilterForVoice(female, "female", playerVoice: true);
        var kept = female.SelectMany(e => e.Slots).Select(s => s.Id).ToHashSet();
        Assert.Equal(4, hidden); // a1 (male actor), p1 (male player), n2 (named male), q1 question (male)
        Assert.Contains("a2", kept); Assert.Contains("n1", kept); Assert.Contains("n3", kept);
        Assert.DoesNotContain("a1", kept); Assert.DoesNotContain("p1", kept); Assert.DoesNotContain("n2", kept);
        Assert.Contains(female.SelectMany(e => e.Slots), s => s.EntryId == "q1" && s.Part == "answer");
        Assert.DoesNotContain(female.SelectMany(e => e.Slots), s => s.EntryId == "q1" && s.Part == "question");

        var male = Ev();
        DdfPacks.FilterForVoice(male, "male", playerVoice: true);
        var keptM = male.SelectMany(e => e.Slots).Select(s => s.Id).ToHashSet();
        Assert.Contains("a1", keptM); Assert.Contains("p1", keptM); Assert.DoesNotContain("n1", keptM); Assert.DoesNotContain("n3", keptM);

        // An NPC voice (not the player) doesn't care about the player's sex.
        var npc = Ev();
        DdfPacks.FilterForVoice(npc, "female", playerVoice: false);
        Assert.Contains(npc.SelectMany(e => e.Slots), s => s.Id == "p1");

        var both = Ev();
        Assert.Equal(0, DdfPacks.FilterForVoice(both, "both", playerVoice: true));
    }
}
