using DbvoStudio.Core.Naming;
using DbvoStudio.Core.Projects;

namespace DbvoStudio.Core.Tests;

/// <summary>A library copied to a new folder (old folder then deleted) still finds its reference sets and mod files.</summary>
public class MovedLibraryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dbvo-moved-" + Guid.NewGuid().ToString("N")[..8]);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static void CopyDir(string from, string to)
    {
        foreach (var d in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, d)));
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories)) File.Copy(f, Path.Combine(to, Path.GetRelativePath(from, f)), true);
    }

    [Fact]
    public void ReferenceAndModFilesFollowTheLibrary()
    {
        var oldRoot = Path.Combine(_dir, "old");
        var oldLib = new Library(oldRoot);
        var src = Path.Combine(_dir, "base.txt");
        File.WriteAllLines(src, new[] { "Are you ok?", "Can I buy a horse?" });
        var settings = oldLib.LoadSettings();
        var r = oldLib.AddReference(settings, "Skyrim Base Game", src);

        var mod = new Mod { Name = "Remnant" };
        var topics = Path.Combine(oldLib.ModFolder(mod.Id), "topics");
        Directory.CreateDirectory(topics);
        File.WriteAllText(Path.Combine(topics, "remnant.txt"), "Hello there.");
        mod.Plugins.Add(new ModPlugin { FileName = "remnant.txt", IsTopicFile = true, StoredFile = Path.Combine(topics, "remnant.txt") });
        oldLib.Save(mod);

        var newRoot = Path.Combine(_dir, "new");
        CopyDir(oldRoot, newRoot);
        Directory.Delete(oldRoot, true);

        var lib = new Library(newRoot);
        var s = lib.LoadSettings();
        Assert.Equal(lib.ReferencePath(r.Id), s.References.Single().StoredFile);
        var keys = new Phase2Service(lib, s).ReferenceKeys(new[] { r.Id }, NamingMode.Legacy);
        Assert.Equal("Skyrim Base Game", keys[LineNaming.Key("Are you ok?", NamingMode.Legacy)]);
        Assert.Equal(2, keys.Count);

        var expected = Path.Combine(lib.ModFolder(mod.Id), "topics", "remnant.txt");
        Assert.Equal(expected, lib.LoadMod(mod.Id)!.Plugins.Single().StoredFile);
        Assert.Equal(expected, lib.LoadMods().Single().Plugins.Single().StoredFile);
    }

    [Fact]
    public void ExistingPathsAreLeftAlone()
    {
        var lib = new Library(Path.Combine(_dir, "lib"));
        var elsewhere = Path.Combine(_dir, "elsewhere.txt");
        File.WriteAllLines(elsewhere, new[] { "Hi." });
        Assert.Equal(elsewhere, Library.InThisLibrary(elsewhere, lib.ReferencePath("x")));
        var gone = Path.Combine(_dir, "gone.txt");
        Assert.Equal(gone, Library.InThisLibrary(gone, lib.ReferencePath("x"))); // nothing to point at: unchanged
    }
}
