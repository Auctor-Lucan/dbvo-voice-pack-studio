using System.IO.Compression;
using DbvoStudio.Core.Projects;
using DbvoStudio.Core.Revoice;
using Xunit;

namespace DbvoStudio.Core.Tests;

/// <summary>12.4.17: one-patch backup before generating; NPC Revoice clean-up of unused takes and WAV + LIP export.</summary>
public class Fixes12417Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dbvo-12417-" + Guid.NewGuid().ToString("N")[..8]);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Patch_backup_holds_only_that_patch_and_never_pushes_out_library_backups()
    {
        var lib = new Library(Path.Combine(_dir, "lib"));
        var a = new DbvoPatch { Name = "A", VoicePackId = "vp" };
        var b = new DbvoPatch { Name = "B", VoicePackId = "vp" };
        lib.Save(a); lib.Save(b);
        var full = lib.Backup("manual", keep: 2)!;
        string? last = null;
        for (int i = 0; i < 4; i++) last = lib.BackupPatch(a.Id, "before-generate-A", keep: 2);
        using (var z = ZipFile.OpenRead(last!))
            Assert.Equal(new[] { Path.Combine("patches", a.Id, "patch.json").Replace('\\', '/') }, z.Entries.Select(e => e.FullName.Replace('\\', '/')).ToArray());
        var zips = Directory.GetFiles(Path.Combine(lib.Root, "backups"), "*.zip");
        Assert.Contains(full, zips);                                            // the library backup stays
        Assert.Equal(2, zips.Count(f => f.Contains("-only-")));           // patch backups rotate on their own
        lib.Backup("manual2", keep: 2); lib.Backup("manual3", keep: 2);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(lib.Root, "backups"), "*-only-*.zip").Length); // and library rotation leaves them alone
    }

    [Fact]
    public void Project_backup_holds_only_the_named_files_that_exist()
    {
        var lib = new Library(Path.Combine(_dir, "lib"));
        var p = new RevoiceProject { Name = "Karliah" };
        lib.Save(p);
        var other = new DbvoPatch { Name = "Other", VoicePackId = "vp" };
        lib.Save(other);
        var zip = lib.BackupFiles(new[] { Path.Combine(lib.RevoiceFolder(p.Id), "project.json"), Path.Combine(lib.Root, "variants", "none", "variants.json") }, "before-revoice-Karliah")!;
        using (var z = ZipFile.OpenRead(zip))
            Assert.Equal(new[] { $"revoice/{p.Id}/project.json" }, z.Entries.Select(e => e.FullName.Replace('\\', '/')).ToArray());
        Assert.Null(lib.BackupFiles(new[] { Path.Combine(lib.Root, "nothing.json") }, "x"));
    }

    private static (RevoiceProject P, RevoiceLine L, Library Lib) MakeProject(string root)
    {
        var lib = new Library(root);
        var p = new RevoiceProject { Name = "Karliah" };
        var l = new RevoiceLine { LineId = "aa1", PluginFolder = "FDE Karliah.esp", VoiceType = "FemaleUniqueKarliah", FileStem = "aaKarliahC_aaKarliahCombat_0000FBCC_1", FinalLine = "Whatever ails you, it ends here!" };
        for (int s = 1; s <= 3; s++)
        {
            var t = new Take { Slot = s, WavPath = $@"takes\aa1\0{s}\{l.FileStem}.wav", LipPath = $@"takes\aa1\0{s}\{l.FileStem}.lip" };
            l.Takes.Add(t);
            var wav = Path.Combine(lib.RevoiceFolder(p.Id), t.WavPath);
            Directory.CreateDirectory(Path.GetDirectoryName(wav)!);
            File.WriteAllBytes(wav, new byte[] { (byte)s, 1 });
            File.WriteAllBytes(Path.ChangeExtension(wav, ".lip"), new byte[] { (byte)s, 2 });
        }
        l.SelectedTakeId = l.Takes[1].Id;
        p.Lines.Add(l);
        lib.Save(p);
        return (p, l, lib);
    }

    [Fact]
    public void Revoice_keep_only_the_used_take_deletes_the_others_with_their_files()
    {
        var (p, l, lib) = MakeProject(Path.Combine(_dir, "lib"));
        l.Takes[2].Kept = true;
        var svc = new RevoiceService(lib, new AppSettings());
        Assert.Equal(1, svc.PurgeUnusedTakes(p, null));
        Assert.Equal(new[] { 2, 3 }, l.Takes.Select(t => t.Slot).ToArray());   // used take + kept take stay
        var root = lib.RevoiceFolder(p.Id);
        Assert.False(Directory.Exists(Path.Combine(root, "takes", "aa1", "01")));
        Assert.True(File.Exists(Path.Combine(root, l.Takes[0].WavPath)));
        Assert.Equal(0, svc.PurgeUnusedTakes(p, new[] { "other" }));          // other lines only: nothing here goes
    }

    [Fact]
    public async Task Revoice_wav_lip_export_writes_the_chosen_take_at_the_games_paths()
    {
        var (p, l, lib) = MakeProject(Path.Combine(_dir, "lib"));
        p.WavLipFolder = Path.Combine(_dir, "out");
        var skipped = new RevoiceLine { LineId = "aa2", PluginFolder = "FDE Karliah.esp", VoiceType = "FemaleUniqueKarliah", FileStem = "excluded_1", Excluded = true };
        skipped.Takes.Add(new Take { WavPath = @"takes\aa2\01\x.wav", LipPath = @"takes\aa2\01\x.lip" });
        skipped.SelectedTakeId = skipped.Takes[0].Id;
        p.Lines.Add(skipped);
        var rep = await new RevoiceService(lib, new AppSettings()).ExportWavLipAsync(p, null, CancellationToken.None);
        Assert.Equal(1, rep.Written);
        Assert.Equal(0, rep.Failed);
        var target = Path.Combine(p.WavLipFolder, "Sound", "Voice", "FDE Karliah.esp", "FemaleUniqueKarliah", l.FileStem);
        Assert.Equal(new byte[] { 2, 1 }, File.ReadAllBytes(target + ".wav"));  // take #2 is the one in use
        Assert.Equal(new byte[] { 2, 2 }, File.ReadAllBytes(target + ".lip"));
        Assert.False(File.Exists(Path.Combine(p.WavLipFolder, "Sound", "Voice", "FDE Karliah.esp", "FemaleUniqueKarliah", "excluded_1.wav")));
    }

    [Fact]
    public async Task Revoice_wav_lip_export_needs_a_folder()
    {
        var (p, _, lib) = MakeProject(Path.Combine(_dir, "lib"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new RevoiceService(lib, new AppSettings()).ExportWavLipAsync(p, null, CancellationToken.None));
    }
}
