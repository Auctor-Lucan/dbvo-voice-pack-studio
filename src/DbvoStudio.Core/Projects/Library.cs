using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DbvoStudio.Core.Projects;

/// <summary>
/// The on-disk library: settings, voice packs, mods (Phase 1) and DBVO Patches (Phase 2).
/// Layout:
///   settings.json
///   voicepacks\&lt;id&gt;.json
///   references\&lt;id&gt;.txt
///   mods\&lt;id&gt;\mod.json, mods\&lt;id&gt;\plugins\*.esp, mods\&lt;id&gt;\masters\*
///   patches\&lt;id&gt;\patch.json, patches\&lt;id&gt;\takes\&lt;lineId&gt;\NN\&lt;stem&gt;.wav|.lip
///   backups\&lt;timestamp&gt;-&lt;reason&gt;.zip
/// Every save is atomic (write to a temp file, then replace).
/// </summary>
public sealed class Library
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public Library(string root)
    {
        Root = Path.GetFullPath(root);
        Directory.CreateDirectory(Root);
        foreach (var d in new[] { "voicepacks", "references", "mods", "patches", "fomods", "revoice", "books", "grunts", "backups" })
            Directory.CreateDirectory(Path.Combine(Root, d));
    }

    public string Root { get; }
    public string SettingsPath => Path.Combine(Root, "settings.json");
    /// <summary>Built .fuz files by content (audio + LIP + encoder), so a rebuild only encodes what changed. Not backed up.</summary>
    public string FuzCacheFolder => Path.Combine(Root, "cache", "fuz");
    public string ModFolder(string modId) => Path.Combine(Root, "mods", modId);
    public string PatchFolder(string patchId) => Path.Combine(Root, "patches", patchId);
    public string ReferencePath(string id) => Path.Combine(Root, "references", id + ".txt");

    public static string DefaultRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "DBVO Studio");

    // ---------- settings ----------
    public AppSettings LoadSettings()
    {
        var s = Load<AppSettings>(SettingsPath) ?? new AppSettings();
        // A library that was moved or copied keeps the old folder in each reference's path; the copy sits in this
        // library's references folder. Point at it (in memory; the next settings save writes it).
        foreach (var r in s.References)
            r.StoredFile = InThisLibrary(r.StoredFile, ReferencePath(r.Id));
        return s;
    }

    /// <summary>The stored path when that file exists, else the same file inside this library when it is there.</summary>
    public static string InThisLibrary(string stored, string here) =>
        !string.IsNullOrEmpty(stored) && File.Exists(stored) ? stored : File.Exists(here) ? here : stored;

    /// <summary>Plugins and topic files of a mod moved with the library: point at this library's copy.</summary>
    private Mod FixPaths(Mod m)
    {
        foreach (var p in m.Plugins)
            if (!string.IsNullOrEmpty(p.FileName))
                p.StoredFile = InThisLibrary(p.StoredFile, Path.Combine(ModFolder(m.Id), p.IsTopicFile ? "topics" : "plugins", p.FileName));
        return m;
    }
    public void Save(AppSettings s) => SaveJson(SettingsPath, s);

    // ---------- voice packs ----------
    public List<VoicePack> LoadVoicePacks() =>
        Directory.EnumerateFiles(Path.Combine(Root, "voicepacks"), "*.json")
            .Select(Load<VoicePack>).Where(v => v != null).Select(v => v!).OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToList();
    public void Save(VoicePack v) => SaveJson(Path.Combine(Root, "voicepacks", v.Id + ".json"), v);
    public void DeleteVoicePack(string id) => File.Delete(Path.Combine(Root, "voicepacks", id + ".json"));

    // ---------- mods ----------
    public List<Mod> LoadMods() =>
        Directory.EnumerateDirectories(Path.Combine(Root, "mods"))
            .Select(d => Load<Mod>(Path.Combine(d, "mod.json"))).Where(m => m != null).Select(m => FixPaths(m!))
            .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
    public Mod? LoadMod(string id) => Load<Mod>(Path.Combine(ModFolder(id), "mod.json")) is { } m ? FixPaths(m) : null;
    public void Save(Mod m)
    {
        m.UpdatedUtc = DateTime.UtcNow;
        SaveJson(Path.Combine(ModFolder(m.Id), "mod.json"), m);
    }

    // ---------- patches ----------
    public List<DbvoPatch> LoadPatches() =>
        Directory.EnumerateDirectories(Path.Combine(Root, "patches"))
            .Select(d => Load<DbvoPatch>(Path.Combine(d, "patch.json"))).Where(p => p != null).Select(p => p!)
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    public DbvoPatch? LoadPatch(string id) => Load<DbvoPatch>(Path.Combine(PatchFolder(id), "patch.json"));
    public void Save(DbvoPatch p)
    {
        p.UpdatedUtc = DateTime.UtcNow;
        SaveJson(Path.Combine(PatchFolder(p.Id), "patch.json"), p);
    }

    // ---------- FOMOD projects (Phase 3) ----------
    public string FomodFolder(string id) => Path.Combine(Root, "fomods", id);
    public List<Fomod.FomodProject> LoadFomods() =>
        Directory.EnumerateDirectories(Path.Combine(Root, "fomods"))
            .Select(d => Load<Fomod.FomodProject>(Path.Combine(d, "fomod.json"))).Where(p => p != null).Select(p => p!)
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    public Fomod.FomodProject? LoadFomod(string id) => Load<Fomod.FomodProject>(Path.Combine(FomodFolder(id), "fomod.json"));
    public void Save(Fomod.FomodProject p)
    {
        p.UpdatedUtc = DateTime.UtcNow;
        SaveJson(Path.Combine(FomodFolder(p.Id), "fomod.json"), p);
    }

    // ---------- NPC Revoice projects (Other Tools) ----------
    public string RevoiceFolder(string id) => Path.Combine(Root, "revoice", id);
    public List<Revoice.RevoiceProject> LoadRevoiceProjects() =>
        Directory.EnumerateDirectories(Path.Combine(Root, "revoice"))
            .Select(d => Load<Revoice.RevoiceProject>(Path.Combine(d, "project.json"))).Where(p => p != null).Select(p => p!)
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    public Revoice.RevoiceProject? LoadRevoiceProject(string id) => Load<Revoice.RevoiceProject>(Path.Combine(RevoiceFolder(id), "project.json"));
    public void Save(Revoice.RevoiceProject p)
    {
        p.UpdatedUtc = DateTime.UtcNow;
        SaveJson(Path.Combine(RevoiceFolder(p.Id), "project.json"), p);
    }

    // ---------- Voiced Books projects (Other Tools) ----------
    public string BooksFolder(string id) => Path.Combine(Root, "books", id);
    public List<Books.BooksProject> LoadBooksProjects() =>
        Directory.EnumerateDirectories(Path.Combine(Root, "books"))
            .Select(d => Load<Books.BooksProject>(Path.Combine(d, "project.json"))).Where(p => p != null).Select(p => p!)
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    public Books.BooksProject? LoadBooksProject(string id) => Load<Books.BooksProject>(Path.Combine(BooksFolder(id), "project.json"));
    public void Save(Books.BooksProject p)
    {
        p.UpdatedUtc = DateTime.UtcNow;
        SaveJson(Path.Combine(BooksFolder(p.Id), "project.json"), p);
    }

    // ---------- Player Grunts projects (Other Tools) ----------
    public string GruntsFolder(string id) => Path.Combine(Root, "grunts", id);
    /// <summary>The user's custom Player Grunts event definitions (shared by all projects).</summary>
    public string GruntCustomEventsPath => Path.Combine(Root, "grunts", "custom-events.json");
    public List<Grunts.GruntProject> LoadGruntProjects() =>
        Directory.EnumerateDirectories(Path.Combine(Root, "grunts"))
            .Select(d => Load<Grunts.GruntProject>(Path.Combine(d, "project.json"))).Where(p => p != null).Select(p => p!)
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    public Grunts.GruntProject? LoadGruntProject(string id) => Load<Grunts.GruntProject>(Path.Combine(GruntsFolder(id), "project.json"));
    public void Save(Grunts.GruntProject p)
    {
        p.UpdatedUtc = DateTime.UtcNow;
        SaveJson(Path.Combine(GruntsFolder(p.Id), "project.json"), p);
    }
    public Grunts.GruntCustomEvents LoadGruntCustomEvents() => Load<Grunts.GruntCustomEvents>(GruntCustomEventsPath) ?? new Grunts.GruntCustomEvents();
    public void Save(Grunts.GruntCustomEvents c) => SaveJson(GruntCustomEventsPath, c);

    // ---------- Variants (Phase 2, per voice pack) ----------
    /// <summary>A voice pack's Variants setup and hand-added lines; their takes live in takes\ below it.</summary>
    public string VariantsFolder(string voicePackId) => Path.Combine(Root, "variants", voicePackId);
    public Variants.VariantsConfig LoadVariants(string voicePackId) =>
        Load<Variants.VariantsConfig>(Path.Combine(VariantsFolder(voicePackId), "variants.json")) ?? Variants.VariantsConfig.Default(voicePackId);
    public void Save(Variants.VariantsConfig c) => SaveJson(Path.Combine(VariantsFolder(c.VoicePackId), "variants.json"), c);

    // ---------- references ----------
    public ReferenceSet AddReference(AppSettings settings, string name, string topicFile)
    {
        var lines = Topics.TopicFile.Read(topicFile);
        var r = new ReferenceSet { Name = name.Trim(), LineCount = lines.Count };
        r.StoredFile = ReferencePath(r.Id);
        Topics.TopicFile.Write(r.StoredFile, lines);
        settings.References.Add(r);
        Save(settings);
        return r;
    }

    // ---------- backups ----------
    /// <summary>Zip every JSON file (not audio) into backups\. Keeps the newest <paramref name="keep"/>.</summary>
    /// <summary>
    /// Zip every project file into backups\. Routine backups (before a generate or build) are rotated on their own
    /// and made at most every <paramref name="routineMinutes"/> minutes, so they never push out the backups made
    /// before an import or a delete.
    /// </summary>
    public string? Backup(string reason, int keep = 30, bool routine = false, int routineMinutes = 10)
    {
        string safe = string.Concat(reason.Select(c => char.IsLetterOrDigit(c) ? c : '-')).Trim('-');
        if (safe.Length > 40) safe = safe[..40];
        var dir = Path.Combine(Root, "backups");
        Directory.CreateDirectory(dir);
        static bool IsRoutine(string f) => Path.GetFileName(f).Contains("-auto-", StringComparison.Ordinal);
        if (routine)
        {
            var last = Directory.EnumerateFiles(dir, "*.zip").Where(IsRoutine).Select(File.GetLastWriteTimeUtc).DefaultIfEmpty(DateTime.MinValue).Max();
            if (DateTime.UtcNow - last < TimeSpan.FromMinutes(routineMinutes)) return null;
        }
        var stamp = $"{DateTime.Now:yyyyMMdd-HHmmss}{(routine ? "-auto" : "")}-{safe}";
        var path = Path.Combine(dir, stamp + ".zip");
        for (int i = 2; File.Exists(path); i++) path = Path.Combine(dir, $"{stamp}-{i}.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            foreach (var f in Directory.EnumerateFiles(Root, "*.json", SearchOption.AllDirectories))
            {
                if (f.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) continue;
                if (f.StartsWith(Path.Combine(Root, "cache") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                // Deleted patches keep their own files in the bin (the backup made before a delete still holds them)
                if (f.StartsWith(Path.Combine(Root, "deleted") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                zip.CreateEntryFromFile(f, Path.GetRelativePath(Root, f), CompressionLevel.Fastest);
            }
        }
        // One-project backups (BackupFiles) are rotated on their own and never push these out.
        var old = Directory.EnumerateFiles(dir, "*.zip").Where(f => !IsPatchOnly(f) && IsRoutine(f) == routine).OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal).Skip(Math.Max(1, keep));
        foreach (var o in old) { try { File.Delete(o); } catch { } }
        return path;
    }

    // Backups of one project's own files: "-only-" (12.4.17 wrote "-patchonly-"); rotated on their own.
    private const string OnlyMark = "-only-";
    private static bool IsPatchOnly(string f) { var n = Path.GetFileName(f); return n.Contains(OnlyMark, StringComparison.Ordinal) || n.Contains("-patchonly-", StringComparison.Ordinal); }

    /// <summary>
    /// Zip one patch's own file (patch.json) into backups\, for jobs that change only that patch (generating takes):
    /// seconds, where a whole-library backup takes minutes on a big library.
    /// </summary>
    /// <summary>Every .json file of one project folder (a mod, patch, FOMOD, book, grunts or revoice project), for BackupFiles.</summary>
    public IEnumerable<string> JsonFilesIn(string folder) =>
        Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories) : Enumerable.Empty<string>();

    public string? BackupPatch(string patchId, string reason, int keep = 30) =>
        BackupFiles(new[] { Path.Combine(PatchFolder(patchId), "patch.json") }, reason, keep);

    /// <summary>
    /// Zip only the given library files (a project's own .json files) into backups\, for jobs that change nothing else
    /// (generating takes in Phase 2, NPC Revoice, Voiced Books or Variants). Files that don't exist are left out; nothing
    /// to back up gives null. Rotated on their own (the newest <paramref name="keep"/> stay), so they never push out the
    /// whole-library backups.
    /// </summary>
    public string? BackupFiles(IEnumerable<string> files, string reason, int keep = 30)
    {
        var list = files.Where(File.Exists).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count == 0) return null;
        string safe = string.Concat(reason.Select(c => char.IsLetterOrDigit(c) ? c : '-')).Trim('-');
        if (safe.Length > 40) safe = safe[..40];
        var dir = Path.Combine(Root, "backups");
        Directory.CreateDirectory(dir);
        var stamp = $"{DateTime.Now:yyyyMMdd-HHmmss}{OnlyMark}{safe}";
        var path = Path.Combine(dir, stamp + ".zip");
        for (int i = 2; File.Exists(path); i++) path = Path.Combine(dir, $"{stamp}-{i}.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            foreach (var f in list) zip.CreateEntryFromFile(f, Path.GetRelativePath(Root, f), CompressionLevel.Fastest);
        // Newest first by write time: several made within one second get "-2", "-3" names that sort before the first.
        var old = Directory.EnumerateFiles(dir, "*.zip").Where(IsPatchOnly).OrderByDescending(File.GetLastWriteTimeUtc).ThenByDescending(f => Path.GetFileName(f), StringComparer.Ordinal).Skip(Math.Max(1, keep));
        foreach (var o in old) { try { File.Delete(o); } catch { } }
        return path;
    }

    // ---------- json ----------
    /// <summary>A patch's own settings, read from the start of its file without its lines (patch files run to tens of MB).</summary>
    public sealed record PatchHead(string Id, string Name, string VoicePackId, string Kind, bool TagsAsContext);

    public List<PatchHead> LoadPatchHeads()
    {
        var list = new List<PatchHead>();
        var dir = Path.Combine(Root, "patches");
        if (!Directory.Exists(dir)) return list;
        foreach (var d in Directory.EnumerateDirectories(dir))
        {
            var file = Path.Combine(d, "patch.json");
            if (!File.Exists(file)) continue;
            try
            {
                // the quick read, else the whole file (settings written in another order)
                var h = ReadHead(file);
                if (h == null && Load<DbvoPatch>(file) is { } p) h = new PatchHead(p.Id, p.Name, p.VoicePackId, p.Kind, p.TagsAsContext);
                if (h != null) list.Add(h);
            }
            catch { /* a file that can't be read is left out here; Phase 2 says why */ }
        }
        return list;
    }

    private static PatchHead? ReadHead(string file)
    {
        using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buf = new byte[Math.Min(s.Length, 1 << 20)];
        int got = 0, n;
        while (got < buf.Length && (n = s.Read(buf, got, buf.Length - got)) > 0) got += n;
        var span = buf.AsSpan(0, got);
        if (span.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) span = span[3..];
        var r = new System.Text.Json.Utf8JsonReader(span, isFinalBlock: got == s.Length, state: default);
        string id = "", name = "", voice = "", kind = "tts";
        bool ctx = false, sawLines = false, sawCtx = false, sawKind = false;
        if (!r.Read() || r.TokenType != System.Text.Json.JsonTokenType.StartObject) return null;
        // top-level properties only, until the lines start (the takes inside have their own TagsAsContext)
        while (r.Read() && r.TokenType == System.Text.Json.JsonTokenType.PropertyName)
        {
            var prop = r.GetString();
            if (prop == "Lines") { sawLines = true; break; }
            if (!r.Read()) return null;
            switch (prop)
            {
                case "Id": id = r.GetString() ?? ""; break;
                case "Name": name = r.GetString() ?? ""; break;
                case "VoicePackId": voice = r.GetString() ?? ""; break;
                case "Kind": kind = r.GetString() ?? "tts"; sawKind = true; break;
                case "TagsAsContext": ctx = r.TokenType == System.Text.Json.JsonTokenType.True; sawCtx = true; break;
                default: if (r.TokenType is System.Text.Json.JsonTokenType.StartObject or System.Text.Json.JsonTokenType.StartArray && !r.TrySkip()) return null; break;
            }
            // everything needed is near the top: stop before the big parts (the export map, the lines)
            if (sawCtx && sawKind && id.Length > 0 && voice.Length > 0) return new PatchHead(id, name, voice, kind, ctx);
        }
        if (!sawLines && got < s.Length) return null; // settings after the lines: not read here
        return id.Length == 0 ? null : new PatchHead(id, name, voice, kind, ctx);
    }

    public static T? Load<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        // Shared for writing and replacing: a save of the same file (another thread) must never fail because of this read.
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return JsonSerializer.Deserialize<T>(s, Json);
    }

    /// <summary>Called before a JSON file is written (the app keeps the old content for Undo).</summary>
    public static Action<string>? BeforeSave;

    // One save of a file at a time, so an older snapshot still retrying can never land after a newer one.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> SaveLocks = new(StringComparer.OrdinalIgnoreCase);

    public static void SaveJson<T>(string path, T value)
    {
        lock (SaveLocks.GetOrAdd(Path.GetFullPath(path), _ => new object())) SaveJsonNow(path, value);
    }

    private static void SaveJsonNow<T>(string path, T value)
    {
        BeforeSave?.Invoke(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp"; // two saves at once never share a temp file
        using (var s = File.Create(tmp))
            JsonSerializer.Serialize(s, value, Json);
        // Windows: a reader elsewhere (a backup zip, an antivirus scan) can hold the file for a moment.
        for (int attempt = 0; ; attempt++)
        {
            try { File.Move(tmp, path, true); return; }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 8) { Thread.Sleep(60 * (attempt + 1)); }
            catch { try { File.Delete(tmp); } catch { } throw; }
        }
    }
}
