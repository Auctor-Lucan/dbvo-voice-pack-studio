using System.Text.Json;
using DbvoStudio.Core.Projects;

namespace DbvoStudio.App;

// Deleted patches: a deleted DBVO Patch waits in <library>\deleted\patches with its audio for 30 days (see PatchBin).
public partial class Backend
{
    private int _binSweeping;

    /// <summary>Each time the patch list opens, in the background: erase what has been in Deleted patches longer than 30 days.</summary>
    private void SweepBin()
    {
        if (Interlocked.Exchange(ref _binSweeping, 1) == 1) return; // one sweep at a time
        _ = Task.Run(() =>
        {
            try { int n = PatchBin.EraseOld(_lib); if (n > 0) App.Log($"Deleted patches: {n} older than {PatchBin.KeepDays} days erased."); }
            catch (Exception ex) { App.Log("Deleted patches sweep failed: " + ex.Message); }
            finally { Interlocked.Exchange(ref _binSweeping, 0); }
        });
    }

    // Past their 30 days they aren't shown, even while the sweep is still erasing them.
    private object BinList() => PatchBin.List(_lib).Where(e => e.DeletedUtc.AddDays(PatchBin.KeepDays) > DateTime.UtcNow).Select(e => new
    {
        key = e.Key, id = e.Id, name = e.Name, voicePack = e.VoicePack, deletedUtc = e.DeletedUtc, takes = e.Takes, bytes = e.Bytes,
        eraseUtc = e.DeletedUtc.AddDays(PatchBin.KeepDays),
    }).ToList();

    private async Task<object?> DispatchBin(string m, JsonElement p)
    {
        switch (m)
        {
            case "patch.binList": SweepBin(); return BinList();
            case "patch.binRestore":
                return await Locked(() =>
                {
                    var id = PatchBin.Restore(_lib, S(p, "key"));
                    ForgetPatch(id); // read again from disk
                    return new { id, bin = BinList(), state = State() };
                });
            case "patch.binErase":
                return await Locked(() =>
                {
                    var key = S(p, "key");
                    int n = PatchBin.Erase(_lib, key.Length == 0 ? null : key);
                    return new { erased = n, bin = BinList() };
                });
        }
        return NotHandled;
    }
}
