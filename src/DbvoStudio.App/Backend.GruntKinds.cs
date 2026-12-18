using System.IO;
using System.IO.Compression;
using System.Text.Json;
using DbvoStudio.Core.Grunts;

namespace DbvoStudio.App;

/// <summary>
/// Player Grunts Tool, DDF and PPA projects: their event lists (per project), the DDF dialogue packs (found, added, your own
/// copies), the PPA groups and presets, and importing existing packs of each kind. PCHT and SPVS don't use any of this.
/// </summary>
public sealed partial class Backend
{
    // ------------------------------------------------------------------ catalogs per project

    /// <summary>The event list of a project: PCHT and SPVS by mod; DDF from the project's dialogue packs; PPA built in plus the project's own groups.</summary>
    private (GruntCatalog Cat, List<string> Notes) GrCatalogFor(GruntProject proj)
    {
        switch (proj.Target)
        {
            case GruntTargets.Pcht:
            case GruntTargets.Spvs:
                return GrCatalog(proj.Target);
            case GruntTargets.Ppa:
            {
                var (baseCat, baseNotes) = GrCatalog(GruntTargets.Ppa);
                var cat = new GruntCatalog { Target = GruntTargets.Ppa, Source = baseCat.Source, SourceInfo = baseCat.SourceInfo, Events = baseCat.Events.ToList() };
                var known = cat.Events.Select(e => e.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var g in proj.Ppa.Groups) if (known.Add(g.Id)) cat.Events.Add(g);
                return (cat, baseNotes.ToList());
            }
            case GruntTargets.Ostim:
                return (new GruntCatalog { Target = GruntTargets.Ostim, Source = "built-in", SourceInfo = "OStim voice groups", Events = OStimCatalog.Events(proj) }, new List<string>());
            case GruntTargets.Ddf:
            {
                var ix = DdfIndexNow();
                var cat = new GruntCatalog { Target = GruntTargets.Ddf, Source = "packs", SourceInfo = "DDF dialogue packs" };
                var notes = new List<string>();
                foreach (var id in proj.Ddf.Packs)
                {
                    if (ix.ById.TryGetValue(id, out var pk) && pk.Type is "dialogue" or "") cat.Events.AddRange(DdfPacks.Events(pk));
                    else notes.Add($"The dialogue pack {id} isn't found (not in the DDF packs folder, not added to DBVO Studio, not one of your copies). Its lines are kept and shown under unknown events.");
                }
                // The voice's sex hides the lines it never says (written for the other sex), so they aren't voiced or counted.
                // Player voice and NPCs by ID have one sex; NPCs by voice type can mix both, so nothing is hidden there.
                int hidden = proj.Ddf.Mode is "player" or "npc" ? DdfPacks.FilterForVoice(cat.Events, proj.Gender, proj.Ddf.Mode == "player") : 0;
                if (hidden > 0)
                    notes.Add($"{hidden} line(s) are hidden: they are for a {(proj.Gender == "female" ? "male" : "female")} speaker{(proj.Ddf.Mode == "player" ? " or a " + (proj.Gender == "female" ? "male" : "female") + " player" : "")}, so a {proj.Gender} voice never says them.{(proj.Ddf.Mode == "player" ? " Choose Both under Voice (Setup & export) to show them." : "")}");
                return (cat, notes);
            }
            default:
                return (new GruntCatalog { Target = proj.Target }, new List<string> { "Unknown mod: " + proj.Target });
        }
    }

    // ------------------------------------------------------------------ DDF packs: found, added and copied

    private string DdfLibFolder => Path.Combine(_lib.Root, "grunts", "ddf");
    private string DdfAddedFolder => Path.Combine(DdfLibFolder, "packs");
    private string DdfCopiesFolder => Path.Combine(DdfLibFolder, "copies");
    /// <summary>What the tool keeps about each copy (copied from, file numbers): a .json per copy, so library backups include it.</summary>
    private string DdfMetaFolder => Path.Combine(DdfLibFolder, "copies-meta");

    private sealed class DdfIndex
    {
        public Dictionary<string, DdfPack> ById { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<DdfPack> Installed { get; } = new();
        public List<DdfPack> Added { get; } = new();
        public List<DdfPack> Copies { get; } = new();
        /// <summary>Files that couldn't be read, by path, with the reason.</summary>
        public List<string> Problems { get; } = new();
        public string Stamp { get; init; } = "";
        /// <summary>The MO2 profile whose switched-on mods were read, or "" (not an MO2 mods folder, or its profile unreadable).</summary>
        public string Profile { get; set; } = "";
    }

    private DdfIndex? _ddfIndex;
    private (DateTime At, string Stamp)? _ddfStamp;
    private readonly object _ddfLock = new();

    private void DdfForget() { lock (_ddfLock) { _ddfIndex = null; _ddfStamp = null; } }

    /// <summary>
    /// A stamp of every DDF pack file the tool reads (names, sizes, write times; the MO2 profile's mod list): the packs are
    /// read again only when it changes, or on Refresh. Worked out at most every 3 seconds.
    /// </summary>
    private string DdfStampNow()
    {
        if (_ddfStamp is { } s && (DateTime.UtcNow - s.At).TotalSeconds < 3) return s.Stamp;
        var sb = new System.Text.StringBuilder(_settings.DdfFolder);
        void Add(string f) { try { var fi = new FileInfo(f); sb.Append('|').Append(f).Append(':').Append(fi.Length).Append(':').Append(fi.LastWriteTimeUtc.Ticks); } catch { } }
        foreach (var dir in new[] { DdfCopiesFolder, DdfAddedFolder, DdfMetaFolder })
            if (Directory.Exists(dir)) foreach (var f in Directory.EnumerateFiles(dir, "*.json")) Add(f);
        if (GrModFolder(GruntTargets.Ddf) is { } folder)
        {
            try
            {
                var packFiles = DdfPacks.PackFiles(folder, new List<string>(), out var profile);
                foreach (var f in packFiles) Add(f);
                if (profile != null) sb.Append("|profile:").Append(profile.Name).Append(':').Append(profile.Stamp);
            }
            catch (Exception e) { sb.Append("|err:").Append(e.Message); }
        }
        var stamp = sb.ToString();
        _ddfStamp = (DateTime.UtcNow, stamp);
        return stamp;
    }

    /// <summary>Every DDF pack the tool knows: your copies first, then packs added to DBVO Studio, then the DDF packs folder. A file that can't be read is listed, never fatal.</summary>
    private DdfIndex DdfIndexNow()
    {
        lock (_ddfLock)
        {
            var stamp = DdfStampNow();
            if (_ddfIndex is { } c && c.Stamp == stamp) return c;
            var ix = new DdfIndex { Stamp = stamp };
            try
            {
                if (Directory.Exists(DdfCopiesFolder))
                    foreach (var f in Directory.EnumerateFiles(DdfCopiesFolder, "*.json"))
                    {
                        if (!DdfPacks.TryLoad(f, "copy", out var pk, out var why)) { ix.Problems.Add($"{f}: {why}"); continue; }
                        var (meta, metaWhy) = DdfCopyMeta(f);
                        if (metaWhy != null) ix.Problems.Add($"{DdfMetaPath(f)}: {metaWhy}. The copy works, but which pack it was copied from (Restore, original text) and its file numbers are lost.");
                        pk!.CopiedFrom = meta.CopiedFrom;
                        pk.Numbers = DdfPacks.RenumberKeeping(pk, meta.Numbers ?? new());
                        ix.Copies.Add(pk);
                    }
                if (Directory.Exists(DdfAddedFolder))
                    foreach (var f in Directory.EnumerateFiles(DdfAddedFolder, "*.json"))
                    {
                        if (!DdfPacks.TryLoad(f, "library", out var pk, out var why)) { ix.Problems.Add($"{f}: {why}"); continue; }
                        ix.Added.Add(pk!);
                    }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ix.Problems.Add($"{DdfLibFolder} can't be read: {e.Message}"); }
            if (GrModFolder(GruntTargets.Ddf) is { } folder)
            {
                try
                {
                    ix.Installed.AddRange(DdfPacks.Scan(folder, null, ix.Problems));
                    if (Mo2Profile.For(folder) is { } prof) ix.Profile = prof.Name;
                }
                catch (Exception e) { ix.Problems.Add($"The DDF packs folder can't be read: {e.Message}"); }
            }
            foreach (var pk in ix.Copies.Concat(ix.Added).Concat(ix.Installed)) ix.ById.TryAdd(pk.Id, pk);
            _ddfIndex = ix;
            return ix;
        }
    }

    private sealed class DdfMeta
    {
        public string CopiedFrom { get; set; } = "";
        public DateTime CreatedUtc { get; set; }
        public Dictionary<string, int>? Numbers { get; set; }
    }

    private string DdfMetaPath(string copyFile) => Path.Combine(DdfMetaFolder, Path.GetFileName(copyFile));

    /// <summary>A copy's meta, or an empty one with the reason when it is missing or can't be read.</summary>
    private (DdfMeta Meta, string? Why) DdfCopyMeta(string copyFile)
    {
        var path = DdfMetaPath(copyFile);
        var old = Path.ChangeExtension(copyFile, ".meta"); // before 12.0.8 the meta sat next to the copy
        if (!File.Exists(path) && File.Exists(old)) path = old;
        if (!File.Exists(path)) return (new DdfMeta(), "missing");
        try { return (JsonSerializer.Deserialize<DdfMeta>(File.ReadAllText(path)) ?? throw new JsonException("empty"), null); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException) { return (new DdfMeta(), "can't be read: " + e.Message); }
    }

    private void DdfSaveMeta(DdfPack copy, DateTime? created = null)
    {
        var (old, _) = DdfCopyMeta(copy.Path);
        Core.Projects.Library.SaveJson(DdfMetaPath(copy.Path), new DdfMeta { CopiedFrom = copy.CopiedFrom, CreatedUtc = created ?? old.CreatedUtc, Numbers = copy.Numbers });
    }

    /// <summary>
    /// Writes a pack file (atomic: a temporary file, then replace) and checks it by reading it back. The file's old content
    /// goes into the current undo step, as every library save does. The temporary file never stays behind.
    /// </summary>
    private static void DdfWrite(string path, string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            File.WriteAllText(tmp, json, new System.Text.UTF8Encoding(false));
            if (!DdfPacks.TryLoad(tmp, "copy", out _, out var why)) throw new InvalidOperationException("The pack file couldn't be written correctly (" + why + "); nothing was changed.");
            Core.Projects.Library.BeforeSave?.Invoke(path);
            File.Move(tmp, path, true);
        }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
    }

    /// <summary>Deletes a library pack file; its content goes into the current undo step first.</summary>
    private static void DdfDeleteFile(string path)
    {
        if (!File.Exists(path)) return;
        Core.Projects.Library.BeforeSave?.Invoke(path);
        File.Delete(path);
    }

    private (bool Ok, string State) DdfFolderState()
    {
        if (string.IsNullOrWhiteSpace(_settings.DdfFolder)) return (false, "");
        if (!Directory.Exists(_settings.DdfFolder)) return (false, "That folder doesn't exist.");
        try
        {
            var ix = DdfIndexNow();
            var dialogue = ix.Installed.Count(p => p.Type is "dialogue" or "");
            var players = ix.Installed.Where(p => p.Type == "voice" && p.VoiceProfile.Length > 0).Select(p => p.VoiceProfile).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            var npcs = ix.Installed.Count(p => p.IsTemplate);
            var where = ix.Profile.Length > 0 ? $" · MO2 profile {ix.Profile} (switched-on mods only)" : "";
            var bad = ix.Problems.Count > 0 ? $" · {ix.Problems.Count} file(s) can't be read" : "";
            if (ix.Installed.Count == 0) return (false, @"No DDF packs found (TMSDynamicDialogue\Packs) in it or in the folders in it" + where + bad + ".");
            return (true, $"{dialogue} dialogue pack(s), {players} player voice(s), {npcs} NPC voice file(s){where}{bad}");
        }
        catch (Exception e) { return (false, "Can't be read: " + e.Message); }
    }

    private (string Folder, string Stamp, DateTime At, bool Ok, string State)? _ppaState;

    private (bool Ok, string State) PpaFolderState()
    {
        if (string.IsNullOrWhiteSpace(_settings.PpaFolder)) return (false, "");
        if (!Directory.Exists(_settings.PpaFolder)) return (false, "That folder doesn't exist.");
        // Read again when the folder, its MO2 mod list or its top folder changes (or on Refresh), not on a timer.
        var prof = Mo2Profile.For(_settings.PpaFolder);
        string stamp;
        try { stamp = (prof?.Stamp ?? "") + "|" + Directory.GetLastWriteTimeUtc(_settings.PpaFolder).Ticks; } catch { stamp = ""; }
        if (_ppaState is { } c && c.Folder == _settings.PpaFolder && c.Stamp == stamp) return (c.Ok, c.State);
        (bool, string) r;
        try
        {
            var dll = PpaCatalog.FindDll(_settings.PpaFolder);
            var configs = PpaCatalog.FindConfigs(_settings.PpaFolder, null).Count;
            var where = prof != null ? $" · MO2 profile {prof.Name}" : "";
            r = dll == null ? (false, @$"AccuratePenetration.dll (SKSE\Plugins) isn't in it or in the folders in it{(configs > 0 ? $"; {configs} voice config(s) found" : "")}{where}.") : (true, $"PPA found · {configs} voice config(s){where}");
        }
        catch (Exception e) { r = (false, "Can't be read: " + e.Message); }
        _ppaState = (_settings.PpaFolder, stamp, DateTime.UtcNow, r.Item1, r.Item2);
        return r;
    }

    private (string Folder, string Stamp, bool Ok, string State)? _ostimState;

    /// <summary>The OStim folder: OStim.esp found (and its version), and how many voice sets other mods install.</summary>
    private (bool Ok, string State) OStimFolderState()
    {
        var folder = _settings.OStimFolder;
        if (string.IsNullOrWhiteSpace(folder)) return (false, "");
        if (!Directory.Exists(folder)) return (false, "That folder doesn't exist.");
        var prof = Mo2Profile.For(folder);
        string stamp;
        try { stamp = (prof?.Stamp ?? "") + "|" + Directory.GetLastWriteTimeUtc(folder).Ticks; } catch { stamp = ""; }
        if (_ostimState is { } c && c.Folder == folder && c.Stamp == stamp) return (c.Ok, c.State);
        (bool, string) r;
        try
        {
            var esp = OStimCatalog.FindPlugin(folder);
            var sets = OStimCatalog.FindVoiceSets(folder, null).Count;
            var where = prof != null ? $" · MO2 profile {prof.Name}" : "";
            if (esp == null) r = (false, $"OStim.esp isn't in it or in the folders in it{(sets > 0 ? $"; {sets} voice set(s) found" : "")}{where}.");
            else
            {
                var v = OStimCatalog.Version(esp);
                r = (true, $"OStim Standalone{(v.Length > 0 ? " " + v : "")} · {sets} voice set(s){(prof == null && sets <= 3 ? " (pick the MO2 mods folder to check other mods' voice sets too)" : "")}{where}");
            }
        }
        catch (Exception e) { r = (false, "Can't be read: " + e.Message); }
        _ostimState = (folder, stamp, r.Item1, r.Item2);
        return r;
    }

    /// <summary>What an OStim export checks against: the installed OStim.esp and the voice sets of other mods (not the project's own output).</summary>
    private OStimContext OStimContextFor(GruntProject proj)
    {
        var ctx = new OStimContext { FolderSet = !string.IsNullOrWhiteSpace(_settings.OStimFolder) };
        ctx.IsLight = name => GrIsLight(name, GrModFolder(GruntTargets.Ostim));
        ctx.RecordType = (name, id) => GrRecordType(name, id, GrModFolder(GruntTargets.Ostim));
        if (GrModFolder(GruntTargets.Ostim) is not { } folder) return ctx;
        ctx.Plugin = OStimCatalog.FindPlugin(folder);
        if (ctx.Plugin != null) ctx.Version = OStimCatalog.Version(ctx.Plugin);
        foreach (var f in OStimCatalog.FindVoiceSets(folder, string.IsNullOrWhiteSpace(proj.OutputFolder) ? null : proj.OutputFolder))
        {
            try
            {
                var v = OStimPlugin.Parse(File.ReadAllText(f), Path.GetFileName(f));
                if (v.Target == null) continue;
                ctx.VoiceSets.Add((f, new[] { v.Target }.Concat(v.Aliases).Select(t => (t.Mod, t.Id)).ToList()));
            }
            catch (Exception) { /* a file that can't be read claims nothing */ }
        }
        return ctx;
    }

    /// <summary>What a DDF export of this project checks against: its packs, the installed packs (not the project's own output) and the NPC voice files.</summary>
    private DdfContext DdfContextFor(GruntProject proj)
    {
        var ix = DdfIndexNow();
        var ctx = new DdfContext { IsLight = name => GrIsLight(name, GrModFolder(GruntTargets.Ddf)) };
        foreach (var id in proj.Ddf.Packs) if (ix.ById.TryGetValue(id, out var pk)) ctx.Packs[id] = pk;
        var outDir = string.IsNullOrWhiteSpace(proj.OutputFolder) ? null : Path.GetFullPath(proj.OutputFolder).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        ctx.Installed.AddRange(ix.Installed.Where(x => outDir == null || !Path.GetFullPath(x.Path).StartsWith(outDir, StringComparison.OrdinalIgnoreCase)));
        foreach (var t in ix.Added.Concat(ix.Installed).Where(x => x.IsTemplate)) ctx.Templates.TryAdd(t.TargetPack, t);
        foreach (var c in ix.Copies)
            if (c.CopiedFrom.Length > 0 && ix.Added.Concat(ix.Installed).FirstOrDefault(x => x.Id.Equals(c.CopiedFrom, StringComparison.OrdinalIgnoreCase)) is { } o) ctx.Originals[c.Id] = o;
        return ctx;
    }

    private PpaContext PpaContextFor(GruntProject proj)
    {
        var ctx = new PpaContext { IsLight = name => GrIsLight(name, GrModFolder(GruntTargets.Ppa)) };
        if (GrModFolder(GruntTargets.Ppa) is not { } folder) return ctx;
        foreach (var t in PpaCatalog.FindConfigs(folder, string.IsNullOrWhiteSpace(proj.OutputFolder) ? null : proj.OutputFolder))
        {
            try { ctx.Others.Add((t, PpaCatalog.ReadConfig(File.ReadAllText(t)).Presets.SelectMany(x => x.Sounds).ToList())); }
            catch (Exception) { /* a file that can't be read can't share a folder either */ }
        }
        return ctx;
    }

    // ------------------------------------------------------------------ dto parts

    private sealed class KindDto
    {
        public Func<GruntEventDef, GruntSlotDef, string?> OrigText { get; init; } = (_, _) => null;
        public Func<GruntEventDef, object?> Removed { get; init; } = _ => null;
        /// <summary>DDF copies: the original is known, so removed lines can be restored and original texts shown.</summary>
        public Func<GruntEventDef, bool> HasOriginal { get; init; } = _ => false;
        public object? Dto { get; init; }
    }

    private (DateTime At, List<GruntProject> Projects)? _ddfUsers;

    private KindDto GrKindDto(GruntProject proj, GruntCatalog cat)
    {
        switch (proj.Target)
        {
            case GruntTargets.Ddf:
            {
                var ix = DdfIndexNow();
                var ctx = DdfContextFor(proj);
                // Which other projects voice each pack (read from disk at most every 20 seconds; the open ones from memory).
                if (_ddfUsers is not { } du || (DateTime.UtcNow - du.At).TotalSeconds > 20)
                    _ddfUsers = du = (DateTime.UtcNow, _lib.LoadGruntProjects().Where(x => x.Target == GruntTargets.Ddf).ToList());
                var users = du.Projects.Select(x => { lock (_gr) return _gr.TryGetValue(x.Id, out var live) ? live : x; }).ToList();
                object PackDto(DdfPack p) => new
                {
                    p.Id, p.Name, p.Origin, p.Path, p.Lines, p.Pairs, p.CopiedFrom,
                    picked = proj.Ddf.Packs.Contains(p.Id, StringComparer.OrdinalIgnoreCase),
                    shadowed = !ReferenceEquals(ix.ById.GetValueOrDefault(p.Id), p),
                    template = p.Origin == "copy" || ctx.Templates.ContainsKey(p.Id) || ix.Added.Concat(ix.Installed).Any(t => t.IsTemplate && t.TargetPack.Equals(p.Id, StringComparison.OrdinalIgnoreCase)),
                    usedBy = users.Where(u => u.Id != proj.Id && u.Ddf.Packs.Contains(p.Id, StringComparer.OrdinalIgnoreCase)).Select(u => u.Name).ToList(),
                };
                // Copies: their original's text (to put it back) and the lines removed from the copy (to restore them).
                Dictionary<string, (string Line, string Q, string A)> origTexts = new(StringComparer.Ordinal);
                var removed = new Dictionary<string, List<object>>(StringComparer.Ordinal);
                foreach (var id in proj.Ddf.Packs)
                {
                    if (!ctx.Packs.TryGetValue(id, out var pk) || pk.Origin != "copy" || !ctx.Originals.TryGetValue(pk.Id, out var orig)) continue;
                    foreach (var e in orig.Topics.SelectMany(t => t.Entries)) origTexts[pk.Id + "|" + e.Id] = (e.Text, e.Question, e.Answer);
                    foreach (var (topic, e) in DdfPacks.Missing(pk, orig))
                    {
                        var key = DdfPacks.EventId(pk.Id, topic);
                        if (!removed.TryGetValue(key, out var list)) removed[key] = list = new List<object>();
                        list.Add(new { entryId = e.Id, text = e.IsPair ? e.Question + " / " + e.Answer : e.Text, pair = e.IsPair });
                    }
                }
                return new KindDto
                {
                    OrigText = (ev, s) => ev.Origin == "copy" && origTexts.TryGetValue(ev.PackId + "|" + s.EntryId, out var o) ? s.Part switch { "question" => o.Q, "answer" => o.A, _ => o.Line } : null,
                    Removed = ev => removed.TryGetValue(ev.Id, out var l) ? l : null,
                    HasOriginal = ev => ev.Origin == "copy" && ctx.Originals.ContainsKey(ev.PackId),
                    Dto = new
                    {
                        packs = ix.Copies.Concat(ix.Added).Concat(ix.Installed).Where(p => p.Type is "dialogue" or "").Select(PackDto).ToList(),
                        missing = proj.Ddf.Packs.Where(id => !ix.ById.ContainsKey(id)).ToList(),
                        problems = ix.Problems.Take(30).ToList(), problemCount = ix.Problems.Count, profile = ix.Profile,
                        speakers = DdfPacks.Speakers, mouths = DdfPacks.MouthValues,
                        voiceTypes = VanillaVoiceTypes(),
                    },
                };
            }
            case GruntTargets.Ppa:
                return new KindDto
                {
                    Dto = new
                    {
                        sites = PpaCatalog.Sites, contexts = PpaCatalog.ContextValues, triggers = PpaCatalog.TriggerTypes, roles = PpaCatalog.Roles,
                        voiceTypes = VanillaVoiceTypes(),
                        groups = proj.Ppa.Groups.Select(g => new { g.Id, g.Label, g.Folder, g.Category }).ToList(),
                        removedGroups = proj.Ppa.RemovedGroups.Select(g => new { g.Id, g.Label, lines = proj.Events.TryGetValue(g.Id, out var st) ? st.Lines.Count : 0 }).ToList(),
                    },
                };
            case GruntTargets.Ostim:
                return new KindDto
                {
                    Dto = new
                    {
                        conditions = OStimCatalog.Conditions.Select(c => new { c.Id, label = c.Id.Length == 0 ? OStimCatalog.OwnFallbackLabel : c.Label, description = c.Id.Length == 0 ? OStimCatalog.OwnFallbackDescription : c.Description, c.SoundOnly, builtInLabel = c.Label, group = c.Group, fullLabel = c.Id.Length == 0 ? OStimCatalog.OwnFallbackLabel : c.FullLabel }),
                        groups = proj.Ostim.Groups.Select(g => new { g.Id, g.Label, g.Folder, g.Category, kind = g.Kind, condition = g.Key }).ToList(),
                        removedGroups = proj.Ostim.RemovedGroups.Select(g => new { g.Id, g.Label, kind = g.Kind, lines = proj.Events.TryGetValue(g.Id, out var st) ? st.Lines.Count : 0, written = proj.Ostim.Lines.TryGetValue(g.Id, out var wl) ? wl.Count : 0 }).ToList(),
                        idsKept = proj.Ostim.Ids.Count,
                        voiceTypes = VanillaVoiceTypes(),
                    },
                };
            default:
                return new KindDto();
        }
    }

    private static List<string>? _vanillaVts;

    /// <summary>The vanilla voice type editor IDs (from the shipped voice type list), for suggestions when typing one.</summary>
    private static List<string> VanillaVoiceTypes()
    {
        if (_vanillaVts != null) return _vanillaVts;
        var list = new List<string>();
        try
        {
            using var s = typeof(GruntService).Assembly.GetManifestResourceStream("DbvoStudio.Core.Reference.voicetype-templates.txt");
            if (s != null)
            {
                using var r = new StreamReader(s);
                string? line;
                while ((line = r.ReadLine()) != null)
                {
                    var t = line.Trim();
                    if (t.StartsWith("[[") && t.EndsWith("]]")) list.Add(t.Trim('[', ']', ' '));
                }
            }
        }
        catch { /* suggestions only */ }
        return _vanillaVts = list.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>grunts.save for DDF and PPA settings (PCHT and SPVS settings are saved in GrSave).</summary>
    private void GrSaveKind(GruntProject proj, JsonElement p)
    {
        switch (proj.Target)
        {
            case GruntTargets.Ddf:
            {
                var before = proj.Ddf.Packs.ToList();
                if (p.TryGetProperty("ddf", out var dd) && dd.ValueKind == JsonValueKind.Object)
                {
                    var keepSpoken = proj.Ddf.Spoken; var keepBase = proj.Ddf.SpokenBase; // edited with their own calls only
                    proj.Ddf = MergeJson(proj.Ddf, dd);
                    proj.Ddf.Spoken = keepSpoken; proj.Ddf.SpokenBase = keepBase;
                }
                var d = proj.Ddf;
                if (d.Mode is not ("player" or "voicetype" or "npc")) d.Mode = "player";
                d.Packs = d.Packs.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (!d.Packs.SequenceEqual(before)) _ddfUsers = null; // "voiced by" lists change at once
                d.Root = d.Root.Trim(); d.VoiceProfile = d.VoiceProfile.Trim(); d.DisplayName = d.DisplayName.Trim(); d.PluginName = d.PluginName.Trim();
                d.VoiceTypes = d.VoiceTypes.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                // NPC IDs: a typed load-order byte is dropped (FF01A69A → 01A69A; ESL: the 3-digit ID).
                foreach (var n in d.Npcs) { n.Ref = GruntService.NormalizeFormRef(n.Ref) ?? n.Ref.Trim(); n.Name = n.Name.Trim(); n.VoiceType = n.VoiceType.Trim(); }
                d.Npcs = d.Npcs.Where(n => n.Ref.Length > 0 || n.VoiceType.Length > 0 || n.Name.Length > 0).ToList();
                // NPC voices name .fuz files (the dialogue pack's NPC voice file does); the player voice can be FUZ or WAV.
                if (d.Mode != "player" || proj.Audio.Format is not ("fuz" or "wav")) proj.Audio.Format = "fuz";
                // New voice types are female or male: "both" (a player choice) becomes female, which the page shows.
                if (d.Mode == "npc" && proj.Gender is not ("female" or "male")) proj.Gender = "female";
                break;
            }
            case GruntTargets.Ostim:
            {
                if (p.TryGetProperty("ostim", out var os) && os.ValueKind == JsonValueKind.Object)
                {
                    var o0 = proj.Ostim; // groups, prompts and lines are edited with their own calls only
                    proj.Ostim = MergeJson(proj.Ostim, os);
                    proj.Ostim.Groups = o0.Groups; proj.Ostim.Prompts = o0.Prompts; proj.Ostim.Lines = o0.Lines; proj.Ostim.NextLine = o0.NextLine;
                }
                var w = proj.Ostim;
                if (w.Who is not ("mcm" or "player" or "npcs")) w.Who = "mcm";
                // The name in OStim's menu: curly quotes, long dashes and the ... character become plain ones (the menu's font shows boxes for them).
                w.VoiceName = DdfPacks.PlainText(w.VoiceName).Trim(); w.PluginName = w.PluginName.Trim(); w.VoiceType = w.VoiceType.Trim(); w.Root = w.Root.Trim();
                static List<string> Refs(IEnumerable<string> l) => l.Select(x => GruntService.NormalizeFormRef(x) ?? x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                w.VoiceTypes = Refs(w.VoiceTypes); w.NpcIds = Refs(w.NpcIds); w.Races = Refs(w.Races);
                if (proj.Gender is not ("female" or "male")) proj.Gender = "female"; // a voice type is female or male
                proj.Audio.Format = "wav";
                proj.Audio.SampleRate = 44100;
                break;
            }
            case GruntTargets.Ppa:
            {
                if (p.TryGetProperty("ppa", out var pp) && pp.ValueKind == JsonValueKind.Object)
                {
                    var keepPresets = proj.Ppa.Presets; var keepGroups = proj.Ppa.Groups; var keepPrompts = proj.Ppa.Prompts; // edited with their own calls only
                    proj.Ppa = MergeJson(proj.Ppa, pp);
                    proj.Ppa.Presets = keepPresets; proj.Ppa.Groups = keepGroups; proj.Ppa.Prompts = keepPrompts;
                }
                var w = proj.Ppa;
                if (w.Who is not ("player" or "npc")) w.Who = "player";
                if (w.Sex is not ("female" or "male" or "any")) w.Sex = "any";
                w.PackName = w.PackName.Trim();
                static List<string> Clean(IEnumerable<string> l) => l.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                w.VoiceTypes = Clean(w.VoiceTypes);
                w.NpcIds = Clean(w.NpcIds.Select(x => GruntService.NormalizeFormRef(x) ?? x));
                w.Races = Clean(w.Races.Select(x => GruntService.NormalizeFormRef(x) ?? x));
                if (double.IsNaN(w.MasterVolume)) w.MasterVolume = 1.0;
                // PPA plays PCM WAV, mono 16-bit 44.1 kHz.
                proj.Audio.Format = "wav";
                proj.Audio.SampleRate = 44100;
                break;
            }
        }
    }

    // ------------------------------------------------------------------ calls

    private async Task<object?> DispatchGruntKinds(string m, JsonElement p)
    {
        switch (m)
        {
            case "grunts.ddfAdd": return await Locked(() => DdfAdd(p));
            case "grunts.ddfRemove": return await Locked(() => DdfRemove(p));
            case "grunts.ddfCopy": return await Locked(() => DdfCopy(p));
            case "grunts.ddfDeleteCopy": return await Locked(() => DdfDeleteCopy(p));
            case "grunts.ddfEdit": return await Locked(() => DdfEdit(p));
            case "grunts.ddfRefresh": return await Locked(() => { DdfForget(); _ppaState = null; _grPathsCache = null; _ddfUsers = null; return GrDto(LoadGr(S(p, "id"))); });
            case "grunts.importDdf":
            {
                var proj = LoadGr(S(p, "id"));
                var folder = S(p, "path");
                if (!Directory.Exists(folder)) throw new InvalidOperationException("That folder doesn't exist.");
                // Several voices in one folder (for example one per vanilla voice type): the user picks one.
                var voice = S(p, "voice");
                if (voice.Length == 0)
                {
                    var sets = GruntService.VoiceSets(folder);
                    if (sets.Count > 1) return new { choose = sets.Select(x => new { key = x.Key, name = x.Name, files = x.Files }).ToList() };
                }
                (int Files, int Events, List<string> Notes) r = default;
                var before = proj.Events.Values.SelectMany(s => s.Lines).Select(l => l.Id).ToHashSet();
                await Locked(() => { r = GruntService.ImportDdfVoicePack(proj, GrCatalogFor(proj).Cat, DdfContextFor(proj), folder, GrFolder(proj), voice.Length > 0 ? voice : null); _lib.Save(proj); return null; });
                await GrProbe(proj, proj.Events.Values.SelectMany(s => s.Lines).Where(l => !before.Contains(l.Id)).ToList());
                return await Locked(() => new { files = r.Files, events = r.Events, notes = r.Notes, project = GrDto(proj) });
            }
            case "grunts.importPpa":
            {
                var proj = LoadGr(S(p, "id"));
                var path = S(p, "path");
                if (!File.Exists(path) && !Directory.Exists(path)) throw new InvalidOperationException("That file or folder doesn't exist.");
                (int Files, int Groups, List<string> Notes) r = default;
                var before = proj.Events.Values.SelectMany(s => s.Lines).Select(l => l.Id).ToHashSet();
                await Locked(() => { r = GruntService.ImportPpaPack(proj, GrCatalogFor(proj).Cat, path); _lib.Save(proj); return null; });
                await GrProbe(proj, proj.Events.Values.SelectMany(s => s.Lines).Where(l => !before.Contains(l.Id)).ToList());
                return await Locked(() => new { files = r.Files, groups = r.Groups, notes = r.Notes, project = GrDto(proj) });
            }
            case "grunts.ppaPreset": return await Locked(() => PpaPresetSave(p));
            case "grunts.ppaGroup": return await Locked(() => PpaGroup(p));
            case "grunts.ostimLine": return await Locked(() => OStimLineEdit(p));
            case "grunts.ostimGroup": return await Locked(() => OStimGroup(p));
            case "grunts.ostimRenumber":
                return await Locked(() =>
                {
                    var proj = LoadGr(S(p, "id"));
                    GrNotWhileBulk(proj.Id, "renumbering");
                    proj.Ostim.Ids.Clear(); // the next Check or export numbers everything again from 0x800
                    _lib.Save(proj);
                    return GrDto(proj);
                });
            case "grunts.ostimVoiceSets":
                return OStimVoiceSetsIn(S(p, "folder"));
            case "grunts.importOstim":
            {
                var folder = S(p, "folder");
                if (!Directory.Exists(folder)) throw new InvalidOperationException("Pick the voice set's mod folder.");
                var files = GruntService.OStimVoiceSetFiles(folder);
                var file = S(p, "file") is { Length: > 0 } f ? files.FirstOrDefault(x => Path.GetFileName(x).Equals(f, StringComparison.OrdinalIgnoreCase)) : files.Count == 1 ? files[0] : null;
                if (file == null) throw new InvalidOperationException(files.Count == 0 ? $"No voice set JSON was found in that folder ({OStimCatalog.VoiceSetsFolder})." : "That folder holds several voice sets; pick one.");
                (int Files, int Lines, List<string> Notes) r = default;
                GruntProject? ip = null;
                HashSet<string> before = new();
                await Locked(() =>
                {
                    ip = LoadGr(S(p, "id"));
                    before = ip.Events.Values.SelectMany(s => s.Lines).Select(l => l.Id).ToHashSet();
                    r = GruntService.ImportOStimVoiceSet(ip, file, folder, f => GrRecordEditorId(f, folder, "VTYP"));
                    _lib.Save(ip);
                    return null;
                });
                await GrProbe(ip!, ip!.Events.Values.SelectMany(s => s.Lines).Where(l => !before.Contains(l.Id)).ToList());
                return new { files = r.Files, lines = r.Lines, notes = r.Notes, project = await Locked(() => GrDto(LoadGr(S(p, "id")))) };
            }
            default: return await DispatchGruntBulk(m, p);
        }
    }

    /// <summary>Adds dialogue packs (and their NPC voice files) to DBVO Studio from a pack JSON, a folder or a .zip.</summary>
    private object DdfAdd(JsonElement p)
    {
        var path = S(p, "path");
        var found = new List<(string Name, string Text)>();
        var problems = new List<string>();
        void Read(string name, Func<string> text)
        {
            try { found.Add((name, text())); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { problems.Add($"{name}: can't be read ({e.Message}); skipped."); }
        }
        if (File.Exists(path) && path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var z = ZipFile.OpenRead(path);
            foreach (var e in z.Entries.Where(e => e.FullName.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && e.FullName.Replace('\\', '/').Contains("TMSDynamicDialogue/Packs/", StringComparison.OrdinalIgnoreCase)))
                Read(e.FullName, () => { using var r = new StreamReader(e.Open()); return r.ReadToEnd(); });
        }
        else if (File.Exists(path)) Read(path, () => File.ReadAllText(path));
        else if (Directory.Exists(path))
        {
            var roots = DdfPacks.PackRoots(path);
            foreach (var f in (roots.Count > 0 ? roots : new List<string> { path }).SelectMany(r => Directory.EnumerateFiles(r, "*.json", SearchOption.AllDirectories)))
                Read(f, () => File.ReadAllText(f));
        }
        else throw new InvalidOperationException("That file or folder doesn't exist.");
        int dialogues = 0, npcFiles = 0, replaced = 0;
        var names = new List<string>();
        var copies = DdfIndexNow().Copies;
        foreach (var (name, text) in found)
        {
            if (!DdfPacks.TryParse(text, name, "library", out var pk, out var why)) { problems.Add($"{Path.GetFileName(name)}: {why}; skipped."); continue; }
            bool dialogue = pk!.Type is "dialogue" or "";
            if (!dialogue && !pk.IsTemplate) { problems.Add($"{Path.GetFileName(name)}: a voice pack, not a dialogue pack (import voice packs into a project with Import ▾); skipped."); continue; }
            if (dialogue && copies.Any(c => c.Id.Equals(pk.Id, StringComparison.OrdinalIgnoreCase))) { problems.Add($"{pk.Id}: one of your copies has this ID; skipped."); continue; }
            // Never another pack's file: two IDs can share a safe file name (a.b and a_b).
            var dest = DdfPacks.FileFor(DdfAddedFolder, pk.Id, dialogue ? "" : "__npcvoices");
            try
            {
                if (File.Exists(dest)) replaced++;
                DdfWrite(dest, text);
                if (dialogue) { dialogues++; names.Add(pk.Name); } else npcFiles++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { problems.Add($"{Path.GetFileName(name)}: {e.Message}"); }
        }
        DdfForget();
        return new { dialogues, npcFiles, replaced, problems, names, project = S(p, "id") is { Length: > 0 } id ? GrDto(LoadGr(id)) : null };
    }

    private List<string> DdfUsers(string packId) =>
        _lib.LoadGruntProjects().Where(x => x.Target == GruntTargets.Ddf && x.Ddf.Packs.Contains(packId, StringComparer.OrdinalIgnoreCase)).Select(x => LoadGr(x.Id).Name).ToList();

    /// <summary>Takes a pack added to DBVO Studio out of the library again (the installed packs and your copies aren't touched). Undo puts it back.</summary>
    private object DdfRemove(JsonElement p)
    {
        var packId = S(p, "packId");
        GrNotWhileBulkVoices(packId, "removing a dialogue pack it voices");
        var ix = DdfIndexNow();
        var pk = ix.Added.FirstOrDefault(x => x.Id.Equals(packId, StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidOperationException("That pack isn't one added to DBVO Studio.");
        var users = DdfUsers(pk.Id);
        bool stillThere = ix.Installed.Any(x => x.Id.Equals(pk.Id, StringComparison.OrdinalIgnoreCase));
        if (users.Count > 0 && !stillThere) throw new InvalidOperationException($"These projects voice it: {string.Join(", ", users)}. Take it out of them first ({GruntService.SetupDdfPacks}).");
        DdfDeleteFile(pk.Path);
        foreach (var t in ix.Added.Where(t => t.IsTemplate && t.TargetPack.Equals(pk.Id, StringComparison.OrdinalIgnoreCase))) try { DdfDeleteFile(t.Path); } catch { }
        DdfForget();
        return S(p, "id") is { Length: > 0 } id ? GrDto(LoadGr(id)) : true;
    }

    /// <summary>
    /// Makes your own editable copy of a dialogue pack (own pack.id and name), puts it in the project instead of the
    /// original and moves the project's lines for the original's topics over to the copy's (the line IDs stay the same).
    /// Undo takes the copy away again and puts the project back.
    /// </summary>
    private object DdfCopy(JsonElement p)
    {
        var proj = LoadGr(S(p, "id"));
        GrNotWhileBulk(proj.Id, "making a copy of a pack");
        var ix = DdfIndexNow();
        var orig = ix.ById.GetValueOrDefault(S(p, "packId")) ?? throw new InvalidOperationException("That pack isn't found.");
        if (orig.Type is not ("dialogue" or "")) throw new InvalidOperationException("Only dialogue packs can be copied.");
        var suffix = new string(S(p, "name", proj.Name).Where(char.IsAsciiLetterOrDigit).ToArray());
        if (suffix.Length == 0) suffix = "mine";
        var newId = orig.Id + "." + suffix;
        // A new ID and a file no other copy has (two IDs can share a safe file name).
        string File_(string id) => Path.Combine(DdfCopiesFolder, DdfPacks.SafeName(id) + ".json");
        for (int i = 2; ix.ById.ContainsKey(newId) || File.Exists(File_(newId)); i++) newId = orig.Id + "." + suffix + i;
        var name = DdfPacks.PlainText(S(p, "title").Trim() is { Length: > 0 } t ? t : $"{orig.Name} ({S(p, "name", proj.Name).Trim()})");
        var file = File_(newId);
        var copy = DdfPacks.MakeCopy(orig, newId, name, file);
        DdfWrite(file, DdfPacks.Serialize(copy));
        DdfSaveMeta(copy, DateTime.UtcNow);
        DdfForget();
        _ddfUsers = null;
        // The project voices the copy from now on; its lines for the original move along.
        int at = proj.Ddf.Packs.FindIndex(x => x.Equals(orig.Id, StringComparison.OrdinalIgnoreCase));
        if (at >= 0) proj.Ddf.Packs[at] = newId; else proj.Ddf.Packs.Add(newId);
        int moved = 0;
        foreach (var topic in orig.Topics)
        {
            var from = DdfPacks.EventId(orig.Id, topic.Name);
            if (!proj.Events.Remove(from, out var st)) continue;
            proj.Events[DdfPacks.EventId(newId, topic.Name)] = st;
            moved += st.Lines.Count;
        }
        foreach (var key in proj.Drafts.Keys.Where(k => k.StartsWith(DdfPacks.EventId(orig.Id, ""), StringComparison.Ordinal)).ToList())
        {
            var dr = proj.Drafts[key];
            proj.Drafts.Remove(key);
            dr.EventId = DdfPacks.EventId(newId, dr.EventId[DdfPacks.EventId(orig.Id, "").Length..]);
            proj.Drafts[$"{dr.EventId}|{dr.Slot}|{dr.ReplaceLineId}"] = dr;
        }
        GruntBulk.MoveSpoken(proj, DdfPacks.EventId(orig.Id, ""), DdfPacks.EventId(newId, "")); // the lines' spoken texts move along too
        _lib.Save(proj);
        return new { copyId = newId, moved, project = GrDto(proj) };
    }

    /// <summary>Deletes one of your copies (a backup of the library is made first). Refused while a project voices it.</summary>
    private object DdfDeleteCopy(JsonElement p)
    {
        var packId = S(p, "packId");
        var pk = DdfIndexNow().Copies.FirstOrDefault(x => x.Id.Equals(packId, StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidOperationException("That isn't one of your copies.");
        var users = DdfUsers(pk.Id);
        if (users.Count > 0) throw new InvalidOperationException($"These projects voice the copy: {string.Join(", ", users)}. Take it out of them first ({GruntService.SetupDdfPacks}).");
        _lib.BackupFiles(new[] { pk.Path, DdfMetaPath(pk.Path) }, "before-delete-ddf-copy", _settings.BackupsToKeep);
        File.Delete(pk.Path);
        try { File.Delete(DdfMetaPath(pk.Path)); } catch { }
        DdfForget();
        return S(p, "id") is { Length: > 0 } id ? GrDto(LoadGr(id)) : true;
    }

    /// <summary>
    /// Changes your copy of a dialogue pack: a line's text, a new line or pair, removing or restoring an entry. The change is
    /// made on a clone and only then saved (with its file numbers), so a failed save leaves the copy as it was; Undo takes it back.
    /// </summary>
    private object DdfEdit(JsonElement p)
    {
        var proj = LoadGr(S(p, "id"));
        var ix = DdfIndexNow();
        var copy = ix.Copies.FirstOrDefault(x => x.Id.Equals(S(p, "packId"), StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidOperationException("Original packs aren't changed. Make your own copy of the pack first.");
        DdfPack changed;
        string? newId = null;
        switch (S(p, "action"))
        {
            case "text":
                changed = DdfPacks.SetText(copy, S(p, "entryId"), S(p, "part", "line"), S(p, "text"));
                break;
            case "add":
                (changed, newId) = DdfPacks.AddLine(copy, S(p, "topic"), S(p, "speaker", "target"), S(p, "mouth", "free"), S(p, "text"));
                break;
            case "addPair":
                (changed, newId) = DdfPacks.AddPair(copy, S(p, "topic"), S(p, "questionSpeaker", "actor"), S(p, "question"), S(p, "answerSpeaker", "target"), S(p, "answer"), S(p, "mouth", "free"));
                break;
            case "remove":
                GrNotWhileBulkVoices(copy.Id, "removing a line from the copy");
                changed = DdfPacks.RemoveEntry(copy, S(p, "entryId"));
                break;
            case "restore":
            {
                var orig = ix.Added.Concat(ix.Installed).FirstOrDefault(x => x.Id.Equals(copy.CopiedFrom, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException("The original pack isn't found any more, so the line can't be put back from it.");
                changed = DdfPacks.RestoreEntry(copy, orig, S(p, "entryId"));
                break;
            }
            default: throw new InvalidOperationException("Unknown change.");
        }
        DdfWrite(copy.Path, DdfPacks.Serialize(changed));
        DdfSaveMeta(changed);
        DdfForget();
        // The project's own line for an entry keeps its text in step with the pack (it is used for lip sync).
        if (S(p, "action") == "text")
        {
            var slot = DdfPacks.SlotId(S(p, "entryId"), S(p, "part", "line"));
            var text = DdfPacks.AllSlots(changed).FirstOrDefault(x => x.Slot.Id == slot).Slot?.Text ?? "";
            // The line's own spoken text follows the new words where it still holds the old ones; otherwise it is flagged.
            var was = DdfPacks.AllSlots(copy).FirstOrDefault(x => x.Slot.Id == slot);
            var now = DdfPacks.AllSlots(changed).FirstOrDefault(x => x.Slot.Id == slot);
            if (was.Slot != null && now.Slot != null)
                GruntBulk.FollowSubtitle(proj, DdfPacks.EventId(copy.Id, now.Topic.Name), slot, was.Slot.Text, now.Slot.Text);
            foreach (var l in proj.Events.Where(kv => kv.Key.StartsWith(DdfPacks.EventId(copy.Id, ""), StringComparison.Ordinal)).SelectMany(kv => kv.Value.Lines).Where(l => l.Slot == slot))
                l.Text = text;
            _lib.Save(proj);
        }
        return new { newId, project = GrDto(proj) };
    }

    // ------------------------------------------------------------------ PPA presets and groups

    private object PpaPresetSave(JsonElement p)
    {
        var proj = LoadGr(S(p, "id"));
        if (proj.Target != GruntTargets.Ppa) throw new InvalidOperationException("Only PPA projects have presets.");
        var evId = S(p, "eventId");
        var ev = GrCatalogFor(proj).Cat.Events.FirstOrDefault(e => e.Id == evId) ?? throw new InvalidOperationException("Group not found.");
        if (B(p, "reset")) proj.Ppa.Presets.Remove(ev.Id);
        else
        {
            var preset = p.GetProperty("preset").Deserialize<PpaPreset>(JsonOptions) ?? throw new InvalidOperationException("No settings.");
            foreach (var t in preset.Triggers) { t.Type = t.Type.Trim(); t.Site = t.Site.Trim(); t.Role = t.Role.Trim(); }
            preset.Name = preset.Name.Trim();
            preset.BaseIds = preset.BaseIds.Select(x => GruntService.NormalizeFormRef(x) ?? x.Trim()).ToList();
            preset.Races = preset.Races.Select(x => GruntService.NormalizeFormRef(x) ?? x.Trim()).ToList();
            proj.Ppa.Presets[ev.Id] = preset;
        }
        _lib.Save(proj);
        return GrDto(proj);
    }

    /// <summary>Adds a group of this project, renames one, or removes one (its lines stay in the project as an unknown event until forgotten).</summary>
    private object PpaGroup(JsonElement p)
    {
        var proj = LoadGr(S(p, "id"));
        if (proj.Target != GruntTargets.Ppa) throw new InvalidOperationException("Only PPA projects have groups.");
        var cat = GrCatalogFor(proj).Cat;
        switch (S(p, "action"))
        {
            case "add":
            {
                var label = S(p, "label").Trim();
                if (label.Length == 0) throw new InvalidOperationException("Give the group a name.");
                var folder = System.Text.RegularExpressions.Regex.Replace(S(p, "folder").Trim().Length > 0 ? S(p, "folder").Trim() : label, "[^A-Za-z0-9_-]+", "_").Trim('_');
                if (folder.Length == 0) folder = "group";
                if (cat.Events.Any(e => e.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException($"Another group uses the folder {folder}.");
                if (proj.Ppa.RemovedGroups.Any(e => e.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException($"A removed group uses the folder {folder}: restore it (Setup & export → Penetration Physics → Removed groups) or pick another folder.");
                var basePreset = cat.Events.FirstOrDefault(e => e.Id == S(p, "likeId")) is { } like ? PpaCatalog.PresetFor(proj, like) : PpaCatalog.DefaultPreset();
                basePreset = PpaCatalog.Clone(basePreset);
                basePreset.Name = folder;
                proj.Ppa.Groups.Add(new GruntEventDef
                {
                    Id = "ppa:project:" + folder, Target = GruntTargets.Ppa, Category = S(p, "category").Trim() is { Length: > 0 } c ? c : "My groups", Label = label,
                    Description = S(p, "description").Trim(), Kind = "pool", Folder = folder, Origin = "project", Spoken = B(p, "spoken"), Ppa = basePreset,
                });
                break;
            }
            case "rename":
            {
                var g = proj.Ppa.Groups.FirstOrDefault(x => x.Id == S(p, "eventId")) ?? throw new InvalidOperationException("Only this project's own groups can be renamed.");
                if (S(p, "label").Trim().Length > 0) g.Label = S(p, "label").Trim();
                if (p.TryGetProperty("category", out _)) g.Category = S(p, "category").Trim() is { Length: > 0 } c ? c : g.Category;
                if (p.TryGetProperty("description", out _)) g.Description = S(p, "description").Trim();
                break;
            }
            case "remove":
            {
                GrNotWhileBulk(proj.Id, "removing a group");
                var g = proj.Ppa.Groups.FirstOrDefault(x => x.Id == S(p, "eventId")) ?? throw new InvalidOperationException("Only this project's own groups can be removed.");
                proj.Ppa.Groups.Remove(g);
                // Kept for Restore (with its settings); its lines stay in the project.
                proj.Ppa.RemovedGroups.RemoveAll(x => x.Id == g.Id);
                proj.Ppa.RemovedGroups.Add(g);
                if (proj.Ppa.Presets.Remove(g.Id, out var pr)) proj.Ppa.RemovedPresets[g.Id] = pr;
                break;
            }
            case "restore":
            {
                var g = proj.Ppa.RemovedGroups.FirstOrDefault(x => x.Id == S(p, "eventId")) ?? throw new InvalidOperationException("That group isn't in the removed list any more.");
                if (GrCatalogFor(proj).Cat.Events.Any(e => e.Id == g.Id || e.Folder.Equals(g.Folder, StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException("A group with that folder is in the project again; rename or remove it first.");
                proj.Ppa.RemovedGroups.Remove(g);
                proj.Ppa.Groups.Add(g);
                if (proj.Ppa.RemovedPresets.Remove(g.Id, out var pr)) proj.Ppa.Presets[g.Id] = pr;
                break;
            }
            default: throw new InvalidOperationException("Unknown group action.");
        }
        _lib.Save(proj);
        return GrDto(proj);
    }

    /// <summary>PPA → PPA copy: the other project's own groups come along (with their settings), so its lines have somewhere to go.</summary>
    private int PpaCopyGroups(GruntProject into, GruntProject from)
    {
        if (into.Target != GruntTargets.Ppa || from.Target != GruntTargets.Ppa) return 0;
        int n = 0;
        var have = GrCatalogFor(into).Cat.Events;
        foreach (var g in from.Ppa.Groups.Where(g => from.Events.TryGetValue(g.Id, out var st) && st.Lines.Count > 0))
        {
            if (have.Any(e => e.Id == g.Id)) continue;
            if (have.Any(e => e.Folder.Equals(g.Folder, StringComparison.OrdinalIgnoreCase))) continue; // another group has that folder here; its lines go there by event ID only if it is the same group
            var copy = GruntCatalogs.Clone(g);
            into.Ppa.Groups.Add(copy);
            if (from.Ppa.Presets.TryGetValue(g.Id, out var pr)) into.Ppa.Presets[g.Id] = PpaCatalog.Clone(pr);
            n++;
        }
        return n;
    }

    // ------------------------------------------------------------------ OStim voice: written lines and the project's groups

    private static object OStimVoiceSetsIn(string folder)
    {
        if (!Directory.Exists(folder)) throw new InvalidOperationException("Pick the voice set's mod folder.");
        return GruntService.OStimVoiceSetFiles(folder).Select(f =>
        {
            var v = OStimPlugin.Parse(File.ReadAllText(f), Path.GetFileName(f));
            return new { file = Path.GetFileName(f), name = v.Name, target = v.Target?.ToString() ?? "", problems = v.Problems.Count };
        }).ToList();
    }

    /// <summary>A dialogue group's written lines: add one, change its text (the subtitle), or remove it (its audio stays until removed).</summary>
    private object OStimLineEdit(JsonElement p)
    {
        var proj = LoadGr(S(p, "id"));
        if (proj.Target != GruntTargets.Ostim) throw new InvalidOperationException("Written lines are for OStim voice projects.");
        var ev = GrCatalogFor(proj).Cat.Events.FirstOrDefault(e => e.Id == S(p, "eventId")) ?? throw new InvalidOperationException("Group not found.");
        if (ev.Kind != "slots") throw new InvalidOperationException("Sound groups have takes, not written lines.");
        if (!proj.Ostim.Lines.TryGetValue(ev.Id, out var list)) proj.Ostim.Lines[ev.Id] = list = new List<OStimLine>();
        string Clean(string t)
        {
            // The game's fonts show boxes for curly quotes, long dashes and the ... character; they become plain ones.
            var c = DdfPacks.PlainText(t).Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (c.Length == 0) throw new InvalidOperationException("Write the line first.");
            try { Core.Plugins.FixPluginWriter.ZString(c); } catch { throw new InvalidOperationException("The line has characters the game can't show; use plain letters, quotes and dashes."); }
            return c;
        }
        string? newId = null;
        switch (S(p, "action"))
        {
            case "add":
                var line = new OStimLine { Id = GruntService.NewLineId(), Text = Clean(S(p, "text")) };
                list.Add(line);
                newId = line.Id;
                break;
            case "restore":
            {
                if (!proj.Ostim.RemovedLines.TryGetValue(ev.Id, out var gone) || gone.FirstOrDefault(x => x.Id == S(p, "lineId")) is not { } back)
                    throw new InvalidOperationException("That line isn't in the removed list any more.");
                gone.Remove(back);
                list.Add(back); // with its audio (kept on its ID)
                break;
            }
            case "text":
            {
                var l = list.FirstOrDefault(x => x.Id == S(p, "lineId")) ?? throw new InvalidOperationException("That line isn't there any more.");
                var old = l.Text;
                l.Text = Clean(S(p, "text"));
                // The line's own spoken text follows the new words where it still holds the old ones; otherwise it is flagged.
                GruntBulk.FollowSubtitle(proj, ev.Id, l.Id, old, l.Text);
                // The audio keeps the text it was made with: with new words it shows as "audio says older words" until redone.
                foreach (var a in GruntService.State(proj, ev.Id).Lines.Where(x => x.Slot == l.Id && x.Text.Trim().Length == 0)) a.Text = old;
                break;
            }
            case "remove":
            {
                GrNotWhileBulk(proj.Id, "removing a line");
                var l = list.FirstOrDefault(x => x.Id == S(p, "lineId")) ?? throw new InvalidOperationException("That line isn't there any more.");
                list.Remove(l);
                // Kept for Restore, with its audio (which stays in the project on the line's ID).
                if (!proj.Ostim.RemovedLines.TryGetValue(ev.Id, out var removed)) proj.Ostim.RemovedLines[ev.Id] = removed = new List<OStimLine>();
                removed.Add(l);
                break;
            }
            default: throw new InvalidOperationException("Unknown change.");
        }
        _lib.Save(proj);
        return new { newId, project = GrDto(proj) };
    }

    /// <summary>The project's own groups: add (sound or dialogue, with a condition), rename, or remove (its audio stays as an unknown event).</summary>
    private object OStimGroup(JsonElement p)
    {
        var proj = LoadGr(S(p, "id"));
        if (proj.Target != GruntTargets.Ostim) throw new InvalidOperationException("Only OStim voice projects have these groups.");
        switch (S(p, "action"))
        {
            case "add":
            {
                var label = S(p, "label").Trim();
                if (label.Length == 0) throw new InvalidOperationException("Give the group a name.");
                var cond = OStimCatalog.ConditionById(S(p, "condition")) ?? throw new InvalidOperationException("Unknown condition.");
                bool dialogue = S(p, "kind") == "dialogue";
                proj.Ostim.Groups.Add(OStimCatalog.NewGroup(proj, label, cond, dialogue));
                break;
            }
            case "rename":
            {
                var g = proj.Ostim.Groups.FirstOrDefault(x => x.Id == S(p, "eventId")) ?? throw new InvalidOperationException("Only this project's own groups can be changed.");
                if (S(p, "label").Trim().Length > 0) g.Label = S(p, "label").Trim();
                if (p.TryGetProperty("condition", out _))
                {
                    var cond = OStimCatalog.ConditionById(S(p, "condition")) ?? throw new InvalidOperationException("Unknown condition.");
                    if (g.Kind == "slots" && cond.SoundOnly) throw new InvalidOperationException($"\"{cond.Label}\" is for sound groups only: OStim doesn't talk while the mouth is busy.");
                    g.Key = cond.Id;
                }
                break;
            }
            case "remove":
            {
                GrNotWhileBulk(proj.Id, "removing a group");
                var g = proj.Ostim.Groups.FirstOrDefault(x => x.Id == S(p, "eventId")) ?? throw new InvalidOperationException("Only this project's own groups can be removed.");
                proj.Ostim.Groups.Remove(g);
                // Kept for Restore; its written lines and audio stay in the project on its ID.
                proj.Ostim.RemovedGroups.RemoveAll(x => x.Id == g.Id);
                proj.Ostim.RemovedGroups.Add(g);
                break;
            }
            case "restore":
            {
                var g = proj.Ostim.RemovedGroups.FirstOrDefault(x => x.Id == S(p, "eventId")) ?? throw new InvalidOperationException("That group isn't in the removed list any more.");
                proj.Ostim.RemovedGroups.Remove(g);
                proj.Ostim.Groups.Add(g);
                break;
            }
            case "move":
            {
                int dir = S(p, "dir") == "up" ? -1 : 1;
                if (!OStimCatalog.MoveGroup(proj, S(p, "eventId"), dir))
                    throw new InvalidOperationException(dir < 0 ? "This group is already the first of your groups in its list." : "This group is already the last of your groups in its list.");
                break;
            }
            default: throw new InvalidOperationException("Unknown group action.");
        }
        _lib.Save(proj);
        return GrDto(proj);
    }

    // ------------------------------------------------------------------ reading other plugins (read only): ESL flag, record kinds

    private readonly Dictionary<string, (string Stamp, Core.Plugins.PluginFile? File)> _grPlugins = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A plugin by file name: in the folder (and the mods MO2's profile switches on), then in the game's Data folder (Global
    /// Settings' game folder, or MO2's game path). Null when it isn't found.
    /// </summary>
    private string? GrFindPlugin(string name, string? folder)
    {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        var dirs = new List<string>();
        if (folder != null && Directory.Exists(folder)) { dirs.Add(folder); dirs.AddRange(Mo2Profile.ModFolders(folder, Mo2Profile.For(folder))); }
        foreach (var game in GrGameFolders(folder)) dirs.Add(Path.Combine(game, "Data"));
        foreach (var d in dirs)
        {
            var f = Path.Combine(d, name);
            if (File.Exists(f)) return f;
        }
        return null;
    }

    private IEnumerable<string> GrGameFolders(string? folder)
    {
        if (!string.IsNullOrWhiteSpace(_settings.BaseGameFolder)) yield return _settings.BaseGameFolder;
        // MO2: ModOrganizer.ini next to the mods folder names the game (gamePath=@ByteArray(D:\\...)).
        // The folder is the mods folder or one mod in it, so the ini is one or two levels up.
        if (folder == null) yield break;
        var up = Path.GetDirectoryName(Path.GetFullPath(folder).TrimEnd('\\', '/'));
        var ini = new[] { up, up == null ? null : Path.GetDirectoryName(up) }.Where(d => d != null).Select(d => Path.Combine(d!, "ModOrganizer.ini")).FirstOrDefault(File.Exists);
        string? game = null;
        try
        {
            if (ini != null)
                foreach (var line in File.ReadLines(ini))
                    if (line.StartsWith("gamePath=", StringComparison.OrdinalIgnoreCase))
                    {
                        var v = line[9..].Trim();
                        if (v.StartsWith("@ByteArray(") && v.EndsWith(")")) v = v[11..^1];
                        game = v.Replace("\\\\", "\\");
                        break;
                    }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (game != null && Directory.Exists(game)) yield return game;
    }

    private Core.Plugins.PluginFile? GrReadPlugin(string name, string? folder)
    {
        var path = GrFindPlugin(name, folder);
        if (path == null) return null;
        var stamp = path + "|" + File.GetLastWriteTimeUtc(path).Ticks;
        lock (_grPlugins) if (_grPlugins.TryGetValue(name, out var c) && c.Stamp == stamp) return c.File;
        Core.Plugins.PluginFile? pf = null;
        try { pf = Core.Plugins.PluginFile.Read(path, new HashSet<string> { "NPC_", "VTYP", "RACE" }); } catch (Exception) { }
        lock (_grPlugins) _grPlugins[name] = (stamp, pf);
        return pf;
    }

    private bool? GrIsLight(string name, string? folder) => GrReadPlugin(name, folder)?.IsLight;

    /// <summary>The kind of record (NPC_, VTYP, RACE) the plugin has at a local ID, or null (not one of those, or not found).</summary>
    private string? GrRecordType(string name, uint id, string? folder)
    {
        var pf = GrReadPlugin(name, folder);
        if (pf == null) return null;
        uint own = (uint)pf.Masters.Count;
        return pf.Records.FirstOrDefault(r => r.FormId >> 24 == own && (r.FormId & 0xFFFFFF) == id)?.Signature;
    }

    /// <summary>A record's editor ID in a plugin of the folder or the game (e.g. Skyrim.esm's voice types).</summary>
    private string? GrRecordEditorId(OStimFormRef r, string folder, string sig)
    {
        var pf = GrReadPlugin(r.Mod, folder);
        if (pf == null) return null;
        uint own = (uint)pf.Masters.Count;
        return pf.Records.FirstOrDefault(x => x.Signature == sig && x.FormId >> 24 == own && ((x.FormId & 0xFFFFFF) == r.Id || (pf.IsLight && (x.FormId & 0xFFF) == r.Id)))?.EditorId;
    }
}
