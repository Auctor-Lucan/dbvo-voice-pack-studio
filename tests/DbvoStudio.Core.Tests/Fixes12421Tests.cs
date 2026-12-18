using DbvoStudio.Core.Projects;

namespace DbvoStudio.Core.Tests;

/// <summary>12.4.21: deletes and other actions back up only their own files; tagged spoken text follows a Phase 1 edit.</summary>
public class Fixes12421Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dbvo-12421-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly Library _lib;
    private readonly AppSettings _settings;

    public Fixes12421Tests()
    {
        Directory.CreateDirectory(_dir);
        _lib = new Library(Path.Combine(_dir, "library"));
        _settings = _lib.LoadSettings();
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    // "Backs up only its own files": the zip holds that project's .json files and nothing of any other project.
    [Fact]
    public void Item_backup_holds_only_that_projects_files()
    {
        var a = new Mod { Name = "A" }; var b = new Mod { Name = "B" };
        _lib.Save(a); _lib.Save(b);
        File.WriteAllText(Path.Combine(_lib.ModFolder(a.Id), "extra.json"), "{}");
        var zip = _lib.BackupFiles(_lib.JsonFilesIn(_lib.ModFolder(a.Id)), "before-delete-mod", 30);
        Assert.NotNull(zip);
        using var z = System.IO.Compression.ZipFile.OpenRead(zip!);
        var names = z.Entries.Select(e => e.FullName.Replace('\\', '/')).OrderBy(x => x).ToList();
        Assert.Equal(new[] { $"mods/{a.Id}/extra.json", $"mods/{a.Id}/mod.json" }, names);
        Assert.Contains("-only-", Path.GetFileName(zip));
    }

    [Fact]
    public void Item_backup_of_a_missing_folder_makes_nothing()
    {
        Assert.Empty(_lib.JsonFilesIn(Path.Combine(_lib.Root, "mods", "gone")));
        Assert.Null(_lib.BackupFiles(_lib.JsonFilesIn(Path.Combine(_lib.Root, "mods", "gone")), "x", 30));
    }

    // "Tagged spoken text follows a Phase 1 edit": a line spoken by the tag rule gets the same tags on the new words.
    [Fact]
    public void Tag_rule_reads_tags_and_puts_them_on_new_words()
    {
        var tags = Phase2Service.FormulaTags("[British Deep] [Curious] Any reasons why you haven't replace your blade yet.", "Any reasons why you haven't replace your blade yet?");
        Assert.Equal(new[] { "[British Deep]" }, tags);
        Assert.Equal("[British Deep] [Curious] Is there a reason you haven't replaced your blade yet.",
            Phase2Service.WithTagFormula(tags!, "Is there a reason you haven't replaced your blade yet?"));
        Assert.Equal("[British Deep] I have done everything.", Phase2Service.WithTagFormula(tags!, "I have done everything."));
        Assert.Equal("[British Deep] [Forceful] Stop.", Phase2Service.WithTagFormula(tags!, "Stop!"));
        // a [Curious] you added yourself (the old line had no ?) stays
        Assert.Equal(new[] { "[P]", "[Curious]" }, Phase2Service.FormulaTags("[P] [Curious] I wonder.", "I wonder."));
        // words you changed yourself are not the tag rule
        Assert.Null(Phase2Service.FormulaTags("[P] [Curious] Why would you keep that blade.", "Any reasons why you haven't replace your blade yet?"));
        Assert.Null(Phase2Service.FormulaTags("Any reasons why.", "Any reasons why?"));
    }

    private (Mod Mod, DbvoPatch Patch, VoicePack Voice, Phase2Service Svc) OneLinePatch(string text)
    {
        var mod = new Mod { Name = "Sigvar" };
        mod.Plugins.Add(new ModPlugin
        {
            FileName = "Sigvar.esp",
            Lines = { new Phase1Line { FormId = 1, Original = text, Final = text, Kind = Rules.LineKind.Valid } },
        });
        _lib.Save(mod);
        var voice = new VoicePack { Name = "Vampira", PackId = "vampira" };
        var patch = new DbvoPatch { Name = "Sigvar", VoicePackId = voice.Id, ModIds = { mod.Id } };
        return (mod, patch, voice, new Phase2Service(_lib, _settings));
    }

    [Fact]
    public void Phase1_edit_moves_tag_rule_spoken_text_to_the_new_words()
    {
        var (mod, patch, voice, svc) = OneLinePatch("Any reasons why you haven't replace your blade yet?");
        svc.Sync(patch, voice, new[] { mod });
        var line = patch.Lines.Single();
        line.Spoken = "[British Deep] [Curious] Any reasons why you haven't replace your blade yet."; line.SpokenEdited = true;
        var take = new Take { SpokenText = line.Spoken };
        line.Takes.Add(take); line.SelectedTakeId = take.Id; line.Status = Phase2Status.Generated;

        mod.Plugins[0].Lines[0].Final = "Is there a reason you haven't replaced your blade yet?"; // a Phase 1 edit
        svc.Sync(patch, voice, new[] { mod });
        var l2 = patch.Lines.Single();
        Assert.Equal("[British Deep] [Curious] Is there a reason you haven't replaced your blade yet.", l2.Spoken);
        Assert.False(l2.TextChanged); // nothing left to check by hand
        Assert.Equal(Phase2Status.Stale, l2.Status); // the take says the old words: Edited since take
        Assert.Single(l2.Takes); // the take itself stays until you throw it out
    }

    [Fact]
    public void Phase1_edit_keeps_your_own_words_and_marks_the_line()
    {
        var (mod, patch, voice, svc) = OneLinePatch("Any reasons why?");
        svc.Sync(patch, voice, new[] { mod });
        var line = patch.Lines.Single();
        line.Spoken = "[British Deep] Why keep that old thing."; line.SpokenEdited = true;
        mod.Plugins[0].Lines[0].Final = "Is there a reason?";
        svc.Sync(patch, voice, new[] { mod });
        var l2 = patch.Lines.Single();
        Assert.Equal("[British Deep] Why keep that old thing.", l2.Spoken);
        Assert.True(l2.TextChanged);
    }
}
