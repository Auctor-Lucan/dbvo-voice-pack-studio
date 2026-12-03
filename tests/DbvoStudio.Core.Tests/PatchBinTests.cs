using System.IO.Compression;
using DbvoStudio.Core.Projects;
using Xunit;

namespace DbvoStudio.Core.Tests;

/// <summary>Deleted patches: Delete moves a patch with its audio into the bin; Restore brings it back as it was.</summary>
public class PatchBinTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dbvo-bin-" + Guid.NewGuid().ToString("N")[..8]);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static DbvoPatch MakePatch(Library lib, string name)
    {
        var p = new DbvoPatch { Name = name, VoicePackId = "vp1" };
        var l = new Phase2Line { LineId = "l1", FinalLine = "Hi." };
        var t = new Take { WavPath = @"takes\l1\01\Hi..wav" };
        l.Takes.Add(t); p.Lines.Add(l);
        lib.Save(p);
        var wav = Path.Combine(lib.PatchFolder(p.Id), t.WavPath);
        Directory.CreateDirectory(Path.GetDirectoryName(wav)!);
        File.WriteAllBytes(wav, new byte[] { 1, 2, 3, 4 });
        return p;
    }

    [Fact]
    public void Delete_keeps_the_audio_and_restore_brings_the_patch_back_as_it_was()
    {
        var lib = new Library(Path.Combine(_dir, "lib"));
        var p = MakePatch(lib, "Vampire Player Name Patch");
        var e = PatchBin.Put(lib, p.Id, "Vampire DBVO");
        Assert.False(Directory.Exists(lib.PatchFolder(p.Id)));
        Assert.DoesNotContain(lib.LoadPatches(), x => x.Id == p.Id);
        var listed = Assert.Single(PatchBin.List(lib));
        Assert.Equal(("Vampire Player Name Patch", "Vampire DBVO", 1), (listed.Name, listed.VoicePack, listed.Takes));
        Assert.True(listed.Bytes > 4); // the audio and patch.json

        Assert.Equal(p.Id, PatchBin.Restore(lib, e.Key));
        Assert.Empty(PatchBin.List(lib));
        var back = lib.LoadPatch(p.Id)!;
        Assert.Equal("Vampire Player Name Patch", back.Name);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(Path.Combine(lib.PatchFolder(p.Id), back.Lines[0].Takes[0].WavPath)));
        Assert.False(File.Exists(Path.Combine(lib.PatchFolder(p.Id), "deleted.json")));
    }

    [Fact]
    public void Deleting_the_same_patch_again_never_overwrites_the_copy_in_the_bin_and_restore_refuses_next_to_a_live_copy()
    {
        var lib = new Library(Path.Combine(_dir, "lib"));
        var p = MakePatch(lib, "P");
        var first = PatchBin.Put(lib, p.Id, "");
        // the patch made again (from a backup, say) and deleted again
        lib.Save(p);
        var second = PatchBin.Put(lib, p.Id, "");
        Assert.NotEqual(first.Key, second.Key);
        Assert.Equal(2, PatchBin.List(lib).Count);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(Path.Combine(PatchBin.Root(lib), first.Key, @"takes\l1\01\Hi..wav")));

        PatchBin.Restore(lib, first.Key);
        var ex = Assert.Throws<InvalidOperationException>(() => PatchBin.Restore(lib, second.Key));
        Assert.Contains("Nothing was changed", ex.Message);
        Assert.Single(PatchBin.List(lib));
    }

    [Fact]
    public void Erase_and_the_30_day_sweep_remove_only_what_they_say()
    {
        var lib = new Library(Path.Combine(_dir, "lib"));
        var old = PatchBin.Put(lib, MakePatch(lib, "Old").Id, "", DateTime.UtcNow.AddDays(-31));
        var recent = PatchBin.Put(lib, MakePatch(lib, "Recent").Id, "", DateTime.UtcNow.AddDays(-29));
        var other = PatchBin.Put(lib, MakePatch(lib, "Other").Id, "");
        Assert.Equal(1, PatchBin.EraseOld(lib));
        Assert.DoesNotContain(PatchBin.List(lib), e => e.Key == old.Key);
        Assert.Equal(1, PatchBin.Erase(lib, other.Key));
        Assert.Equal(recent.Key, Assert.Single(PatchBin.List(lib)).Key);
        Assert.Equal(1, PatchBin.Erase(lib, null));
        Assert.Empty(PatchBin.List(lib));
    }

    [Fact]
    public void Library_backups_leave_the_bin_out()
    {
        var lib = new Library(Path.Combine(_dir, "lib"));
        var p = MakePatch(lib, "P");
        var e = PatchBin.Put(lib, p.Id, "");
        var zip = lib.Backup("test")!;
        using var z = ZipFile.OpenRead(zip);
        Assert.DoesNotContain(z.Entries, x => x.FullName.StartsWith("deleted", StringComparison.OrdinalIgnoreCase));
    }
}
