using DbvoStudio.Core.Plugins;
using DbvoStudio.Core.Projects;

namespace DbvoStudio.Core.Tests;

/// <summary>A DBVO Fix plugin released earlier under another name keeps that name.</summary>
public class FixNameTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dbvo-fn-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly Library _lib; private readonly Phase1Service _svc; private readonly Mod _mod = new() { Name = "M" }; private readonly ModPlugin _p; private readonly string _out;

    public FixNameTests()
    {
        Directory.CreateDirectory(_dir);
        _lib = new Library(Path.Combine(_dir, "lib"));
        _svc = new Phase1Service(_lib, _lib.LoadSettings());
        var b = new TestPluginBuilder();
        b.AddTopic(0x01000800, "T1", "Hello there. ", (0x01000801, null));
        b.AddTopic(0x01000802, "T2", "Follow me.", (0x01000803, null));
        b.AddTopic(0x01000804, "T3", "Stay.", (0x01000805, null));
        var src = Path.Combine(_dir, "Src.esp");
        File.WriteAllBytes(src, b.Build());
        _svc.Import(_mod, src);
        _p = _mod.Plugins.Single();
        _out = Path.Combine(_dir, "out");
        Directory.CreateDirectory(_out);
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string Fix(string name, string master, params (uint id, string text)[] topics)
    {
        var f = new TestPluginBuilder();
        f.Masters.Clear();
        f.Masters.Add(master);
        foreach (var (id, text) in topics) f.AddTopic(id, "T", text);
        var path = Path.Combine(_out, name);
        File.WriteAllBytes(path, f.Build());
        return path;
    }

    [Fact]
    public void Finds_an_earlier_fix_of_this_plugin_only()
    {
        Fix("DBVO Fix - My Name.esp", "Src.esp", (0x800, "Hello there."));
        Fix("DBVO Fix - Other.esp", "Other.esp", (0x800, "Hello there."));
        Fix("DBVO Fix - Src.esp", "Src.esp", (0x800, "Hello there."));
        File.WriteAllText(Path.Combine(_out, "broken.esp"), "no plugin");
        var c = Assert.Single(FixNames.Find(_mod, _p, new[] { _out, _out, "", Path.Combine(_dir, "none") }));
        Assert.Equal("DBVO Fix - My Name.esp", c.Name);
        Assert.Single(c.Paths);
        Assert.False(c.StudioMade);
    }

    [Fact]
    public void Writes_under_the_kept_name_and_backs_up_the_old_file()
    {
        var old = Fix("DBVO Fix - My Name.esp", "Src.esp", (0x800, "Hi."));
        var bytes = File.ReadAllBytes(old);
        Assert.Equal("DBVO Fix - Src.esp", _p.FixFileName);
        _p.FixName = "DBVO Fix - My Name.esp";
        _svc.WriteOutputs(_mod, _p, new[] { _out }, _out);
        Assert.False(File.Exists(Path.Combine(_out, "DBVO Fix - Src.esp")));
        Assert.True(FixNames.IsStudioMade(PluginFile.Read(old)));
        var kept = Directory.GetFiles(Path.Combine(_lib.Root, "backups", "fix plugins", "DBVO Fix - My Name"));
        Assert.Equal(bytes, File.ReadAllBytes(Assert.Single(kept)));
        _svc.WriteOutputs(_mod, _p, new[] { _out }, _out); // the same file again: nothing more to keep
        Assert.Single(Directory.GetFiles(Path.Combine(_lib.Root, "backups", "fix plugins", "DBVO Fix - My Name")));
    }

    [Fact]
    public void Names_the_lines_a_replacement_would_undo()
    {
        var old = Fix("DBVO Fix - My Name.esp", "Src.esp", (0x800, "Hi."), (0x802, "Come with me."), (0x804, "Stay."));
        var l = FixNames.Loss(_p, old);
        Assert.Equal(new[] { "Come with me." }, l!.Texts); // T1 is written by the new one, T3 is the mod's own text
        _p.FixName = Path.GetFileName(old);
        _svc.WriteOutputs(_mod, _p, new[] { _out }, _out);
        Assert.Null(FixNames.Loss(_p, old)); // the app's own file now
    }

    [Fact]
    public void Leaves_files_the_user_chose_to_leave_and_never_deletes_a_hand_made_one()
    {
        var old = Fix("DBVO Fix - My Name.esp", "Src.esp", (0x800, "Hi."));
        var bytes = File.ReadAllBytes(old);
        _p.FixName = Path.GetFileName(old);
        _svc.WriteOutputs(_mod, _p, new[] { _out }, _out, keepFiles: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(old) });
        Assert.Equal(bytes, File.ReadAllBytes(old));
        foreach (var x in _p.Lines) x.Excluded = true; // no edits left
        _svc.WriteOutputs(_mod, _p, new[] { _out }, _out, removeStaleFix: true);
        Assert.Equal(bytes, File.ReadAllBytes(old));
    }

    [Fact]
    public void Name_survives_saving_and_a_plugin_update_and_bad_names_are_refused()
    {
        _p.FixName = "DBVO Fix - My Name.esp";
        _lib.Save(_mod);
        var again = _lib.LoadMod(_mod.Id)!;
        _svc.Import(again, Path.Combine(_dir, "Src.esp"));
        Assert.Equal("DBVO Fix - My Name.esp", again.Plugins.Single().FixFileName);
        Assert.Null(FixNames.Problem(_mod, _p, "DBVO Fix - X.esp"));
        Assert.Null(FixNames.Problem(_mod, _p, "DBVO Fix - X .esp"));
        foreach (var bad in new[] { "", ".esp", "x.txt", "a\\b.esp", "a:b.esp", "Src.esp", " x.esp" }) Assert.NotNull(FixNames.Problem(_mod, _p, bad));
        _mod.Plugins.Add(new ModPlugin { FileName = "Two.esp" });
        Assert.NotNull(FixNames.Problem(_mod, _p, "dbvo fix - two.esp"));
    }
}
