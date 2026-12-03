using System.Text.Json;

namespace DbvoStudio.Core.Projects;

/// <summary>What the Deleted bin knows about a patch put there (deleted.json next to its patch.json).</summary>
public sealed class BinEntry
{
    /// <summary>The bin folder's name: the patch id, with the time added if that patch was already in the bin.</summary>
    public string Key { get; set; } = "";
    /// <summary>The patch's own id (the folder it goes back to).</summary>
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string VoicePackId { get; set; } = "";
    public string VoicePack { get; set; } = "";
    public DateTime DeletedUtc { get; set; }
    public int Takes { get; set; }
    public long Bytes { get; set; }
}

/// <summary>
/// Deleted DBVO Patches: the whole patch folder (patch.json and every take's audio) is moved to &lt;library&gt;\deleted\patches
/// instead of being erased. Restore moves it back; it is erased for good after <see cref="KeepDays"/> days or when emptied.
/// The folder is outside "patches", so nothing that lists patches sees it, and library backups leave it out.
/// </summary>
public static class PatchBin
{
    public const int KeepDays = 30;
    private const string InfoFile = "deleted.json";

    public static string Root(Library lib) => Path.Combine(lib.Root, "deleted", "patches");
    private static string Folder(Library lib, string key) => Path.Combine(Root(lib), key);

    /// <summary>Moves the patch folder into the bin (a move on the same drive: instant, nothing is copied).</summary>
    public static BinEntry Put(Library lib, string id, string voicePackName, DateTime? nowUtc = null)
    {
        var src = lib.PatchFolder(id);
        if (!Directory.Exists(src)) throw new InvalidOperationException("This patch's folder isn't there any more.");
        var patch = lib.LoadPatch(id);
        long bytes = 0;
        try { bytes = Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length); } catch { }
        var now = nowUtc ?? DateTime.UtcNow;
        // A copy of the same patch already in the bin (deleted, then made again from a backup) is never overwritten.
        var key = id;
        if (Directory.Exists(Folder(lib, key))) key = $"{id}~{now:yyyyMMdd-HHmmss}";
        for (int i = 2; Directory.Exists(Folder(lib, key)); i++) key = $"{id}~{now:yyyyMMdd-HHmmss}-{i}";
        var entry = new BinEntry
        {
            Key = key, Id = id, Name = patch?.Name ?? id, VoicePackId = patch?.VoicePackId ?? "", VoicePack = voicePackName,
            DeletedUtc = now, Takes = patch?.Lines.Sum(l => l.Takes.Count) ?? 0, Bytes = bytes,
        };
        Directory.CreateDirectory(Root(lib));
        var dst = Folder(lib, key);
        try { Directory.Move(src, dst); }
        catch (IOException ex) { throw new InvalidOperationException("A file of this patch is in use (a take playing, or open in another program). Stop it and try again. " + ex.Message); }
        File.WriteAllText(Path.Combine(dst, InfoFile), JsonSerializer.Serialize(entry));
        return entry;
    }

    /// <summary>Every patch in the bin, newest first.</summary>
    public static List<BinEntry> List(Library lib)
    {
        var res = new List<BinEntry>();
        if (!Directory.Exists(Root(lib))) return res;
        foreach (var d in Directory.EnumerateDirectories(Root(lib)))
        {
            try
            {
                var key = Path.GetFileName(d);
                var info = Path.Combine(d, InfoFile);
                var e = File.Exists(info) ? JsonSerializer.Deserialize<BinEntry>(File.ReadAllText(info)) : null;
                if (e == null)
                {
                    var p = Library.Load<DbvoPatch>(Path.Combine(d, "patch.json"));
                    e = new BinEntry { Id = p?.Id ?? key.Split('~')[0], Name = p?.Name ?? key, DeletedUtc = Directory.GetLastWriteTimeUtc(d) };
                }
                e.Key = key;
                if (e.Id.Length == 0) e.Id = key.Split('~')[0];
                res.Add(e);
            }
            catch { /* one unreadable entry doesn't hide the rest */ }
        }
        return res.OrderByDescending(e => e.DeletedUtc).ToList();
    }

    /// <summary>Moves a patch back to the patch list, as it was. Returns the patch id.</summary>
    public static string Restore(Library lib, string key)
    {
        var e = List(lib).FirstOrDefault(x => x.Key == key) ?? throw new InvalidOperationException("That patch isn't in Deleted patches any more.");
        var dst = lib.PatchFolder(e.Id);
        if (Directory.Exists(dst)) throw new InvalidOperationException($"\"{e.Name}\" is in the patch list already (made again from a backup, say), so this copy can't go back next to it. Nothing was changed. Delete the one in the list first, then restore this one.");
        try { Directory.Move(Folder(lib, key), dst); }
        catch (IOException ex) { throw new InvalidOperationException("A file of this patch is in use. Close what has it open and try again. " + ex.Message); }
        try { File.Delete(Path.Combine(dst, InfoFile)); } catch { }
        return e.Id;
    }

    /// <summary>Erases one patch from the bin for good (null: all of them). Returns how many were erased.</summary>
    public static int Erase(Library lib, string? key)
    {
        int n = 0;
        foreach (var e in List(lib).Where(e => key == null || e.Key == key))
        {
            Directory.Delete(Folder(lib, e.Key), true);
            n++;
        }
        return n;
    }

    /// <summary>Erases what has been in the bin longer than <see cref="KeepDays"/> days. Returns how many were erased.</summary>
    public static int EraseOld(Library lib, DateTime? nowUtc = null)
    {
        var cut = (nowUtc ?? DateTime.UtcNow).AddDays(-KeepDays);
        int n = 0;
        foreach (var e in List(lib).Where(e => e.DeletedUtc < cut))
        {
            try { Directory.Delete(Folder(lib, e.Key), true); n++; } catch { /* in use: next time */ }
        }
        return n;
    }
}
