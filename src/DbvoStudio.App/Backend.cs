using DbvoStudio.Core.Text;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using DbvoStudio.Core.ElevenLabs;
using DbvoStudio.Core.Naming;
using DbvoStudio.Core.Plugins;
using DbvoStudio.Core.Projects;
using DbvoStudio.Core.Rules;
using DbvoStudio.Core.Tools;
using Microsoft.Win32;

namespace DbvoStudio.App;

/// <summary>
/// The bridge between the web UI and the core library. Messages are {id, method, params};
/// replies are {id, result} or {id, error}; pushed events are {event, data}.
/// All state changes are saved immediately, so nothing reverts between runs.
/// </summary>
public sealed partial class Backend
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly Window _owner;
    private readonly Action<object> _post;
    private readonly Library _lib;
    private readonly AppSettings _settings;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CancellationTokenSource? _jobCts;

    /// <summary>
    /// Claims the one job slot: a queued job (started from the timer) and a job the user starts can check _jobCts at the
    /// same moment, and two jobs at once would let the first one's end re-enable Undo and Edit take while the other writes.
    /// </summary>
    private CancellationTokenSource NewJob(string? generating = null)
    {
        var c = new CancellationTokenSource();
        if (Interlocked.CompareExchange(ref _jobCts, c, null) != null)
        {
            c.Dispose();
            throw new InvalidOperationException("Another task is still running (see the bar at the top). Wait for it to finish, or press Cancel there.");
        }
        _generating = generating;
        return c;
    }
    /// <summary>The DBVO Patch or Voiced Books project the running job generates takes for (null: none).</summary>
    private volatile string? _generating;

    // While takes are being made for a project, its quick line edits (flag, approve, exclude, spoken text...) apply at once
    // instead of waiting behind every take still to be saved: the generation saves the same project after each line, so
    // the edit is written by the next save (about a second), and once more when the generation ends.
    private readonly object _liveLock = new();
    private string? _liveId;
    private bool _liveDirty;
    private Action? _liveSave;
    private void LiveStart(string id, Action save) { lock (_liveLock) { _liveId = id; _liveDirty = false; _liveSave = save; } }
    private async Task LiveEnd()
    {
        Action? save;
        lock (_liveLock) { save = _liveDirty ? _liveSave : null; _liveId = null; _liveDirty = false; _liveSave = null; }
        if (save == null) return;
        await _gate.WaitAsync();
        try { save(); } catch (Exception ex) { App.Log("Saving edits made during a generation failed: " + ex); } finally { _gate.Release(); }
    }
    /// <summary>Applies an edit at once when takes are being made for this project right now; null otherwise (the caller takes the usual way).</summary>
    private object? LiveEdit(string id, Func<object> apply)
    {
        lock (_liveLock)
        {
            if (_liveId == null || _liveId != id) return null;
            var r = apply();
            _liveDirty = true;
            return r;
        }
    }
    private static bool QuickLineAction(string a) => a is "mark" or "markOn" or "markOff" or "approve" or "exclude" or "include" or "okAsIs"
        or "spoken" or "resetSpoken" or "undoReset" or "acceptTags" or "rejectTags";
    /// <summary>Changes that rebuild a project's lines wait while takes are being made for it: a line swapped for a new one mid-request loses its paid-for take.</summary>
    private void NotWhileGenerating(string id)
    {
        // Variants (Phase 2 → Variants) make takes in any patch of their voice pack.
        bool variantsHere = false;
        if (_jobCts != null && _generating is { } g && g.StartsWith("variants:", StringComparison.Ordinal))
        {
            lock (_patches) variantsHere = _patches.TryGetValue(id, out var vp) && "variants:" + vp.VoicePackId == g;
        }
        if (_jobCts != null && (_generating == id || variantsHere))
            throw new InvalidOperationException("Takes are being made for this project right now. Wait for that to finish (or press Cancel in the bar at the top), then make this change: it rebuilds the lines being generated.");
    }
    private List<ElevenVoice>? _voices;
    private List<ElevenModel>? _models;

    public Backend(Window owner, Action<object> post)
    {
        _owner = owner;
        _post = post;
        var pointer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DBVOStudio", "library.txt");
        string root = File.Exists(pointer) ? File.ReadAllText(pointer).Trim() : Library.DefaultRoot;
        if (string.IsNullOrWhiteSpace(root)) root = Library.DefaultRoot;
        _lib = new Library(root);
        _settings = _lib.LoadSettings();
        Phase1Line.PlayerNamesVoicedByDefault = _settings.PlayerNameLinesVoiced;
        AutoDetectTools();
        RepairIterationSpaces();
    }

    /// <summary>
    /// At start, in the background: iterations saved before 12.4.12 with a squeezed double space get the topic text's
    /// spacing back (backup first). Phase 2 then carries each line's takes over to the corrected text.
    /// </summary>
    private void RepairIterationSpaces() => _ = Task.Run(async () =>
    {
        // Once a run finds nothing left to repair, later starts skip it: it read every mod file at each start.
        if (_settings.IterationSpacesChecked) return;
        await _gate.WaitAsync();
        try
        {
            bool backedUp = false, failed = false;
            foreach (var mod in _lib.LoadMods())
            {
                var copy = JsonSerializer.Deserialize<Mod>(JsonSerializer.Serialize(mod, Library.Json), Library.Json)!;
                int n;
                try { n = IterationSpaces.Repair(copy); } catch (Exception ex) { failed = true; App.Log($"Iteration space repair of \"{copy.Name}\" failed: {ex.Message}"); continue; }
                if (n == 0) continue;
                // Only the mod being repaired is backed up (a whole-library backup took minutes).
                _lib.BackupFiles(new[] { Path.Combine(_lib.ModFolder(copy.Id), "mod.json") }, "before-iteration-space-repair-" + copy.Name, _settings.BackupsToKeep);
                backedUp = true;
                _lib.Save(copy);
                App.Log($"Iterations: {n} iteration(s) of \"{copy.Name}\" got the topic text's double spaces back.");
            }
            // Only a clean pass that repaired nothing marks it done; after a repair the next start checks once more.
            if (!failed && !backedUp) { _settings.IterationSpacesChecked = true; _lib.Save(_settings); }
        }
        catch (Exception ex) { App.Log("Iteration space repair failed: " + ex.Message); }
        finally { _gate.Release(); }
    });

    public string LibraryRoot => _lib.Root;

    // ------------------------------------------------------------------ dispatch

    public async Task HandleAsync(string json, List<string> droppedFiles)
    {
        JsonElement msg;
        try { msg = JsonDocument.Parse(json).RootElement; }
        catch { return; }
        if (msg.ValueKind == JsonValueKind.String) msg = JsonDocument.Parse(msg.GetString()!).RootElement;
        var id = msg.TryGetProperty("id", out var idEl) ? idEl.GetInt32() : 0;
        var method = msg.GetProperty("method").GetString() ?? "";
        var p = msg.TryGetProperty("params", out var pe) ? pe : default;
        UndoEntry? undo = null;
        try
        {
            // A job start while another job runs waits in the queue.
            object? result = TryQueue(method, p, droppedFiles);
            if (result == null)
            {
                undo = BeginUndo(method);
                result = await Dispatch(method, p, droppedFiles);
            }
            EndUndo(undo); undo = null;
            _post(new { id, result });
        }
        catch (Exception ex)
        {
            EndUndo(undo); // what changed before the error can be taken back too
            App.Log($"{method} failed: {ex}");
            _post(new { id, error = FriendlyError.From(ex) });
        }
    }

    private void Emit(string name, object data) => _post(new { @event = name, data });

    private async Task<object?> Dispatch(string m, JsonElement p, List<string> dropped)
    {
        switch (m)
        {
            // ---- app / settings
            case "state": return State();
            case "patches.contextOff": return await Locked(ContextOffPatches);
            case "patches.contextOn": return await Locked(() => { NoUndoHere(); return ContextOn(Strings(p, "ids")); });
            case "patches.contextKeep": return await Locked(() => { NoUndoHere(); return ContextKeep(Strings(p, "ids")); });
            case "settings.save": return await Locked(() => SaveSettings(p));
            case "settings.setApiKey":
                return await Locked(() =>
                {
                    _settings.ElevenLabsApiKey = Secrets.Protect(S(p, "key"));
                    _voices = null; _models = null;
                    _lib.Save(_settings);
                    return State();
                });
            case "settings.setEngineKey":
                return await Locked(() =>
                {
                    var eng = S(p, "engine");
                    if (!Core.Engines.TtsEngines.IsCloud(eng)) throw new InvalidOperationException("Unknown voice engine.");
                    var key = S(p, "key").Trim();
                    if (key.Length == 0) _settings.EngineKeys.Remove(eng); else _settings.EngineKeys[eng] = Secrets.Protect(key);
                    _lib.Save(_settings);
                    return State();
                });
            case "settings.setAiKey":
                return await Locked(() => { _settings.AiProvider.ApiKey = Secrets.Protect(S(p, "key")); _lib.Save(_settings); return State(); });
            case "eleven.subscription":
                using (var c = Client()) return await c.GetSubscriptionAsync();
            case "eleven.voices":
                if (_voices == null || B(p, "refresh")) { using var c2 = Client(); _voices = await c2.GetVoicesAsync(); }
                return _voices.OrderBy(v => v.Name).Select(v => new { voiceId = v.VoiceId, name = v.Name, category = v.Category }).ToList();
            case "eleven.models":
                if (_models == null || B(p, "refresh")) { using var c3 = Client(); _models = await c3.GetModelsAsync(); }
                return _models.Select(x => new { modelId = x.ModelId, name = x.Name, canUseStyle = x.CanUseStyle, canUseSpeakerBoost = x.CanUseSpeakerBoost, maxChars = x.MaxCharsSubscribed }).ToList();
            case "eleven.subscriptionInfo":
                using (var c4 = Client())
                {
                    var sub = await c4.GetSubscriptionAsync();
                    return new { tier = sub.Tier, characterCount = sub.CharacterCount, characterLimit = sub.CharacterLimit, nextReset = sub.NextReset };
                }
            case "pick.file": return PickFile(S(p, "title"), S(p, "filter"), false);
            case "pick.files": return PickFile(S(p, "title"), S(p, "filter"), true);
            case "pick.folder": return PickFolder(S(p, "title"));
            case "dropped": return dropped;
            case "open.path": OpenPath(S(p, "path")); return true;
            case "open.url":
            {
                // web pages only: a shell-executed path or program name would run it
                var url = S(p, "url");
                if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp))
                    throw new InvalidOperationException("Only web addresses can be opened this way.");
                Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true });
                return true;
            }
            case "references.add":
                return await Locked(() => { _lib.AddReference(_settings, S(p, "name"), S(p, "path")); return State(); });
            case "references.remove":
                return await Locked(() =>
                {
                    var rid = S(p, "id");
                    var r = _settings.References.FirstOrDefault(x => x.Id == rid);
                    if (r != null) { _settings.References.Remove(r); try { File.Delete(r.StoredFile); } catch { } }
                    _lib.Save(_settings);
                    return State();
                });
            case "backup.now": return _lib.Backup(S(p, "reason", "manual"), _settings.BackupsToKeep);
            case "library.open": OpenPath(_lib.Root); return true;
            case "library.change": return await Locked(() => ChangeLibrary(S(p, "path")));
            case "rules.check": return CheckText(S(p, "text"));
            case "categories.save":
                return await Locked(() =>
                {
                    var cats = Strings(p, "categories").Select(c => c.Trim()).Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    if (cats.Count == 0) cats = AppSettings.DefaultCategories.ToList();
                    // A renamed category takes its mods along (otherwise the next mod edit would add the old name back).
                    var from = S(p, "renameFrom").Trim(); var to = S(p, "renameTo").Trim();
                    if (from.Length > 0 && to.Length > 0 && !from.Equals(to, StringComparison.Ordinal))
                        foreach (var m in _lib.LoadMods().Where(m => string.Equals(m.Category, from, StringComparison.OrdinalIgnoreCase)))
                        { m.Category = to; _lib.Save(m); }
                    _settings.Categories = cats;
                    _lib.Save(_settings);
                    return State();
                });
            case "mod.setCategory":
                return await Locked(() =>
                {
                    var mod = LoadMod(S(p, "id"));
                    mod.Category = S(p, "category", "Misc");
                    EnsureCategory(mod.Category);
                    _lib.Save(mod);
                    return State();
                });

            // ---- voice packs
            case "voice.save":
                return await Locked(() =>
                {
                    var v = p.GetProperty("voice").Deserialize<VoicePack>(JsonOptions)!;
                    if (string.IsNullOrWhiteSpace(v.Name)) throw new InvalidOperationException("Give the voice pack a name.");
                    v.PackId = v.PackId.Trim();
                    if (!string.IsNullOrWhiteSpace(v.Destinations.FuzTemplate))
                        v.Destinations.FuzTemplate = Phase2Service.NormalizeFuzTemplate(v.Destinations.FuzTemplate, v.Destinations.FinalRoot);
                    _lib.Save(v);
                    _settings.LastVoicePackId = v.Id;
                    _lib.Save(_settings);
                    return v;
                });
            case "voice.delete":
                return await Locked(() =>
                {
                    var vid = S(p, "id");
                    // Patches and FOMODs that use the voice pack would be left without one (their takes can't move to another).
                    var users = _lib.LoadPatches().Where(x => x.VoicePackId == vid).Select(x => x.Name)
                        .Concat(_lib.LoadFomods().Where(f => f.VoicePackId == vid).Select(f => f.Name + " (FOMOD)"))
                        .Concat(_lib.LoadRevoiceProjects().Where(r => r.Speakers.Values.Any(a => a.VoiceId == null && a.VoicePackId == vid)).Select(r => r.Name + " (NPC Revoice)"))
                        .Concat(_lib.LoadGruntProjects().Where(g => g.VoicePackId == vid).Select(g => g.Name + " (Player Grunts)")).ToList();
                    // Lines added by hand on its Variants page have paid takes no other page can reach.
                    int added = LoadVariantsCfg(vid).AddedLines.Count;
                    if (added > 0) users.Add($"{added} line(s) added on its Variants page (remove them there)");
                    if (users.Count > 0)
                        throw new InvalidOperationException($"This voice pack is used by {string.Join(", ", users.Take(6))}{(users.Count > 6 ? $" and {users.Count - 6} more" : "")}. Delete those first, or keep the voice pack.");
                    _lib.BackupFiles(new[] { Path.Combine(_lib.Root, "voicepacks", vid + ".json") }, "before-delete-voice-pack", _settings.BackupsToKeep);
                    _lib.DeleteVoicePack(vid);
                    return State();
                });

            // ---- mods (Phase 1)
            case "mod.create":
                return await Locked(() =>
                {
                    var mod = new Mod { Name = S(p, "name").Trim(), Version = S(p, "version").Trim(), NexusUrl = S(p, "nexusUrl").Trim(), Category = S(p, "category", "Misc").Trim() };
                    if (mod.Name.Length == 0) throw new InvalidOperationException("Give the mod a name.");
                    EnsureCategory(mod.Category);
                    _lib.Save(mod);
                    return ModDto(mod);
                });
            case "mod.get":
                return await Locked(() =>
                {
                    var m = LoadMod(S(p, "id"));
                    var p1 = new Phase1Service(_lib, Runtime());
                    bool save = p1.RecheckHidden(m);
                    if (p1.RecheckStrings(m) >= 0) save = true;
                    if (save) _lib.Save(m);
                    return ModDto(m);
                });
            // Iterations: lines this row adds to the topic file (an alias written out every way it shows in game). The line itself is not changed.
            case "line1.setIterations":
                return await Locked(() =>
                {
                    var mod = LoadMod(S(p, "modId"));
                    var plugin = mod.Plugins.First(x => x.FileName == S(p, "plugin"));
                    bool add = S(p, "mode", "add") == "add";
                    if (p.TryGetProperty("items", out var arr))
                        foreach (var it in arr.EnumerateArray())
                        {
                            var line = plugin.Lines.FirstOrDefault(l => l.Key == it.GetProperty("k").GetString());
                            if (line == null) continue;
                            var vals = it.GetProperty("v").EnumerateArray().Select(x => (x.GetString() ?? "").Trim()).Where(x => x.Length > 0);
                            var list = add ? line.Variants.Concat(vals) : vals;
                            line.Variants = list.Distinct(StringComparer.Ordinal).ToList();
                            line.Reviewed = !line.IsFlagged;
                        }
                    if (p.TryGetProperty("aliasValues", out var av) && av.ValueKind == JsonValueKind.Object)
                        foreach (var kv in av.EnumerateObject())
                            mod.AliasValues[kv.Name] = kv.Value.EnumerateArray().Select(x => (x.GetString() ?? "").Trim()).Where(x => x.Length > 0).Distinct().ToList();
                    _lib.Save(mod);
                    return ModDto(mod);
                });
            case "mod.saveMeta":
                return await Locked(() =>
                {
                    var mod = LoadMod(S(p, "id"));
                    mod.Name = S(p, "name", mod.Name);
                    mod.Version = S(p, "version", mod.Version);
                    mod.NexusUrl = S(p, "nexusUrl", mod.NexusUrl);
                    mod.Category = S(p, "category", mod.Category);
                    EnsureCategory(mod.Category);
                    _lib.Save(mod);
                    return ModDto(mod);
                });
            case "mod.delete":
                return await Locked(() =>
                {
                    if (_jobCts != null) throw new InvalidOperationException("A task is running (see the bar at the top). Wait for it to finish, or press Cancel there, before deleting a mod.");
                    _lib.BackupFiles(_lib.JsonFilesIn(_lib.ModFolder(S(p, "id"))), "before-delete-mod", _settings.BackupsToKeep);
                    Directory.Delete(_lib.ModFolder(S(p, "id")), true);
                    return State();
                });
            case "mod.import": return await Locked(() => { NoUndoHere(); return ImportPlugins(p); });
            case "mod.deletePlugin":
                return await Locked(() =>
                {
                    var mod = LoadMod(S(p, "id"));
                    var pl = mod.Plugins.FirstOrDefault(x => x.FileName == S(p, "plugin")) ?? throw new InvalidOperationException("Plugin not found.");
                    _lib.BackupFiles(new[] { Path.Combine(_lib.ModFolder(mod.Id), "mod.json") }, "before-delete-plugin-" + pl.FileName, _settings.BackupsToKeep);
                    mod.Plugins.Remove(pl);
                    try { if (File.Exists(pl.StoredFile) && pl.StoredFile.StartsWith(_lib.Root, StringComparison.OrdinalIgnoreCase)) File.Delete(pl.StoredFile); } catch { }
                    _lib.Save(mod);
                    return ModDto(mod);
                });
            case "plugin.inspect":
                // Is this file an earlier DBVO Fix plugin (only dialogue overrides of another plugin)?
                return Paths(p, "paths").Select(f =>
                {
                    bool fix = Path.GetFileName(f).StartsWith("DBVO Fix", StringComparison.OrdinalIgnoreCase);
                    try
                    {
                        if (f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) return new { path = f, looksLikeFix = false, masters = new List<string>() };
                        var pf = PluginFile.Read(f, new HashSet<string>());
                        bool onlyDialogue = pf.Records.Count > 0 && pf.Records.All(r => r.Signature is "DIAL" or "INFO");
                        bool overrides = pf.Records.Count > 0 && pf.Records.All(r => (r.FormId >> 24) < pf.Masters.Count);
                        return new { path = f, looksLikeFix = fix || (onlyDialogue && overrides && (pf.HeaderFlags & PluginFile.HeaderFlagLight) != 0), masters = pf.Masters.ToList() };
                    }
                    catch { return new { path = f, looksLikeFix = fix, masters = new List<string>() }; }
                }).ToList();
            case "mod.importFix":
                return await Locked(() =>
                {
                    var mod = LoadMod(S(p, "id"));
                    var pl = mod.Plugins.First(x => x.FileName == S(p, "plugin"));
                    var (applied, markers, unmatched) = new Phase1Service(_lib, Runtime()).ImportFixPlugin(mod, pl, S(p, "path"));
                    return new { mod = ModDto(LoadMod(mod.Id)), applied, markers, unmatched };
                });
            case "mod.dismissNotice":
                return await Locked(() =>
                {
                    var mod = LoadMod(S(p, "id"));
                    var pl = mod.Plugins.First(x => x.FileName == S(p, "plugin"));
                    pl.Notices.Remove(S(p, "text"));
                    _lib.Save(mod);
                    return ModDto(mod);
                });
            case "mod.removeFix":
                return await Locked(() =>
                {
                    var mod = LoadMod(S(p, "id"));
                    var pl = mod.Plugins.First(x => x.FileName == S(p, "plugin"));
                    var (restored, kept) = new Phase1Service(_lib, Runtime()).RemoveFixPlugin(mod, pl, S(p, "path"));
                    return new { mod = ModDto(LoadMod(mod.Id)), restored, kept };
                });
            case "mod.exportPlayerNames":
                return await Locked(() =>
                {
                    var mod = LoadMod(S(p, "id"));
                    var pl = mod.Plugins.First(x => x.FileName == S(p, "plugin"));
                    var keys = Strings(p, "keys").ToHashSet();
                    var lines = pl.Lines.Where(l => l.IsPlayerName && l.Status != Phase1Status.Removed && (keys.Count == 0 || keys.Contains(l.Key))).ToList(); // excluded or not voiced here: still exported
                    if (lines.Count == 0) throw new InvalidOperationException("No player-name lines to export.");
                    var downloads = DownloadsFolder();
                    Directory.CreateDirectory(downloads);
                    var file = Path.Combine(downloads, $"Player name lines - {SafeFile(mod.Name)}.txt");
                    Core.Topics.TopicFile.Write(file, lines.Select(l => (l.Final ?? l.Original).Trim()).Distinct());
                    foreach (var l in lines) { l.PlayerNameExported = true; l.Reviewed = true; }
                    _lib.Save(mod);
                    return new { file, count = lines.Count, mod = ModDto(mod) };
                });
            case "mod.addMasters":
                return await Locked(() =>
                {
                    var mod = LoadMod(S(p, "id"));
                    var svc = new Phase1Service(_lib, Runtime());
                    foreach (var f in Paths(p, "paths")) svc.AddMaster(mod, f);
                    return ModDto(mod);
                });
            case "mod.deleteMasters":
                return await Locked(() =>
                {
                    var mod = LoadMod(S(p, "id"));
                    new Phase1Service(_lib, Runtime()).DeleteUploadedMasters(mod);
                    return ModDto(mod);
                });
            case "mod.addStrings":
                return await Locked(() =>
                {
                    var mod = LoadMod(S(p, "id"));
                    var dir = Path.Combine(_lib.ModFolder(mod.Id), "strings");
                    Directory.CreateDirectory(dir);
                    foreach (var f in Paths(p, "paths")) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)), true);
                    return ModDto(mod);
                });
            case "line1.update": return await Locked(() => UpdatePhase1Line(p));
            case "line1.bulk": return await Locked(() => BulkPhase1(p));
            case "line1.proofread": return await ProofreadBatch(p);
            case "mod.writeOutputs": return await Locked(() => WriteModOutputs(p));

            // ---- DBVO Patches (Phase 2)
            case "patch.create":
                return await Locked(() =>
                {
                    var voice = LoadVoice(S(p, "voicePackId"));
                    var refs = p.TryGetProperty("referenceIds", out _) ? Strings(p, "referenceIds") : null;
                    return PatchDto(CreatePatch(voice, Strings(p, "modIds"), S(p, "name"), refs, S(p, "kind", "tts"), Strings(p, "sourceFolders")));
                });
            case "patch.openFor":
                // Continue to Phase 2: the mod's patch for the given (or last used) voice pack, created if missing.
                return await Locked(() =>
                {
                    var voices = _lib.LoadVoicePacks();
                    if (voices.Count == 0) return new { needVoicePack = true, id = (string?)null };
                    var vid = S(p, "voicePackId", _settings.LastVoicePackId ?? "");
                    var voice = voices.FirstOrDefault(v => v.Id == vid) ?? voices[0];
                    var modId = S(p, "modId");
                    var existing = _lib.LoadPatches().FirstOrDefault(x => x.VoicePackId == voice.Id && x.ModIds.Count == 1 && x.ModIds[0] == modId)
                                   ?? _lib.LoadPatches().FirstOrDefault(x => x.VoicePackId == voice.Id && x.ModIds.Contains(modId));
                    var patch = existing != null ? LoadPatch(existing.Id) : CreatePatch(voice, new List<string> { modId }, "", null);
                    return new { needVoicePack = false, id = (string?)patch.Id };
                });
            case "patch.switchVoice":
                // Same mods, another voice pack: open that voice's patch, creating it if needed.
                return await Locked(() =>
                {
                    var cur = LoadPatch(S(p, "id"));
                    var voice = LoadVoice(S(p, "voicePackId"));
                    var set = cur.ModIds.OrderBy(x => x).ToList();
                    var existing = _lib.LoadPatches().FirstOrDefault(x => x.VoicePackId == voice.Id && x.ModIds.OrderBy(y => y).SequenceEqual(set));
                    var patch = existing != null ? LoadPatch(existing.Id) : CreatePatch(voice, cur.ModIds.ToList(), "", cur.ReferenceIds.ToList(), cur.Kind, cur.SourceFolders.ToList());
                    _settings.LastVoicePackId = voice.Id;
                    _lib.Save(_settings);
                    return new { id = patch.Id };
                });
            case "patch.get": return await Locked(() => PatchDto(LoadPatch(S(p, "id"))));
            case "patch.saveMeta":
                return await Locked(() =>
                {
                    NotWhileGenerating(S(p, "id"));
                    var patch = LoadPatch(S(p, "id"));
                    patch.Name = S(p, "name", patch.Name);
                    if (p.TryGetProperty("modIds", out _)) patch.ModIds = Strings(p, "modIds");
                    if (p.TryGetProperty("referenceIds", out _)) patch.ReferenceIds = Strings(p, "referenceIds");
                    var oldWavLip = patch.WavLipFolder;
                    patch.WavLipFolder = S(p, "wavLipFolder", patch.WavLipFolder);
                    bool wavLipChanged = !string.Equals((oldWavLip ?? "").TrimEnd('\\', '/'), (patch.WavLipFolder ?? "").TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
                    patch.FinalRoot = S(p, "finalRoot", patch.FinalRoot);
                    patch.FuzTemplate = S(p, "fuzTemplate", patch.FuzTemplate);
                    patch.FuzTemplate = Phase2Service.NormalizeFuzTemplate(patch.FuzTemplate, patch.FinalRoot, LoadVoice(patch.VoicePackId).Destinations.FinalRoot);
                    patch.FixFolder = S(p, "fixFolder", patch.FixFolder);
                    if (p.TryGetProperty("sourceFolders", out _)) patch.SourceFolders = Strings(p, "sourceFolders");
                    if (p.TryGetProperty("kind", out _)) patch.Kind = S(p, "kind") == "vc" ? "vc" : "tts";
                    if (p.TryGetProperty("ttsForMissing", out var tm) && tm.ValueKind is JsonValueKind.True or JsonValueKind.False) patch.TtsForMissing = tm.GetBoolean();
                    bool owChanged = false;
                    if (p.TryGetProperty("overwriteWavLip", out var ow) && ow.ValueKind is JsonValueKind.True or JsonValueKind.False) { if (patch.OverwriteWavLip != ow.GetBoolean()) { _settings.NewPatchOverwriteWavLip = ow.GetBoolean(); owChanged = true; } patch.OverwriteWavLip = ow.GetBoolean(); }
                    if (p.TryGetProperty("tagsAsContext", out var tc) && tc.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        patch.TagsAsContext = tc.GetBoolean();
                        // switched off by hand: your choice, so the start-up message doesn't ask about this patch
                        if (!patch.TagsAsContext && !_settings.ContextKeptOff.Contains(patch.Id, StringComparer.OrdinalIgnoreCase)) { _settings.ContextKeptOff.Add(patch.Id); _lib.Save(_settings); }
                    }
                    if (p.TryGetProperty("overwriteFuz", out var of) && of.ValueKind is JsonValueKind.True or JsonValueKind.False) { if (patch.OverwriteFuz != of.GetBoolean()) { _settings.NewPatchOverwriteFuz = of.GetBoolean(); owChanged = true; } patch.OverwriteFuz = of.GetBoolean(); }
                    if (p.TryGetProperty("overwriteFix", out var ox) && ox.ValueKind is JsonValueKind.True or JsonValueKind.False) { if (patch.OverwriteFix != ox.GetBoolean()) { _settings.NewPatchOverwriteFix = ox.GetBoolean(); owChanged = true; } patch.OverwriteFix = ox.GetBoolean(); }
                    // An Overwrite switch you change here is what the next new patch starts with (saving a patch's
                    // options without changing them leaves that alone).
                    if (owChanged) _lib.Save(_settings);
                    if (p.TryGetProperty("exportApprovedOnly", out var ea) && ea.ValueKind is JsonValueKind.True or JsonValueKind.False) patch.ExportApprovedOnly = ea.GetBoolean();
                    _lib.Save(patch);
                    var svc2 = new Phase2Service(_lib, Runtime());
                    svc2.Sync(patch, LoadVoice(patch.VoicePackId), _lib.LoadMods());
                    // Another WAV + LIP folder: its files are read in (new takes where they differ from what a line has).
                    if (wavLipChanged) { NoUndoHere(); svc2.ReloadWavLipFolder(patch, LoadVoice(patch.VoicePackId)); _lib.Save(patch); }
                    return PatchDto(patch);
                });
            case "patch.sharedFiles": return await Task.Run(() => { try { return (object)SharedFiles(LoadPatch(S(p, "id"))); } catch { return new List<object>(); } }); // read only: doesn't hold up other work
            case "patch.delete":
                return await Locked(() =>
                {
                    if (_jobCts != null) throw new InvalidOperationException("Another task is still running (see the bar at the top). Press Cancel there first.");
                    _lib.BackupFiles(_lib.JsonFilesIn(_lib.PatchFolder(S(p, "id"))), "before-delete-patch", _settings.BackupsToKeep);
                    // Into Deleted patches with its audio (Restore brings it back; erased after 30 days or when emptied).
                    var gone = _lib.LoadPatch(S(p, "id"));
                    var vpName = gone == null ? "" : _lib.LoadVoicePacks().FirstOrDefault(v => v.Id == gone.VoicePackId)?.Name ?? "";
                    ForgetPatch(S(p, "id"));
                    PatchBin.Put(_lib, S(p, "id"), vpName);
                    return State();
                });
            case "patch.sync":
                return await Locked(() =>
                {
                    var patch = LoadPatch(S(p, "id"));
                    // Not while a task runs: a line being generated could be swapped for a new one by a Phase 1 change,
                    // and its paid-for take would land on the old one. The page syncs again when the task ends.
                    if (_jobCts != null) return new { patch = PatchDto(patch), report = (object?)null };
                    UndoQuiet.Value = true; // opening a page isn't an edit, and must not wipe the patch's undo steps
                    try
                    {
                        var rep = new Phase2Service(_lib, Runtime()).Sync(patch, LoadVoice(patch.VoicePackId), _lib.LoadMods());
                        return new { patch = PatchDto(patch), report = (object?)rep };
                    }
                    finally { UndoQuiet.Value = false; }
                });
            case "line2.update":
                if (QuickLineAction(S(p, "action")) && LiveEdit(S(p, "id"), () => UpdatePhase2Line(p, save: false)) is { } live) return live;
                return await Locked(() => UpdatePhase2Line(p));
            case "line2.bulkTags": return await Locked(() => BulkTags(p));
            case "patch.estimate": return await EstimateAsync(p);
            case "credits.needs": return await CreditNeeds(p);
            case "patch.generate": return StartGenerate(p);
            case "job.cancel": _jobCts?.Cancel(); return true;
            case "patch.exportWavLip":
                return await Locked(() =>
                {
                    var patch = LoadPatch(S(p, "id"));
                    var voice = LoadVoice(patch.VoicePackId);
                    var svc = new Phase2Service(_lib, Runtime());
                    svc.KeepFiles = SharedFolderFiles(patch, voice, PatchModNames(patch));
                    int removed = B(p, "removeStale") ? svc.RemoveStaleExports(patch, voice, _lib.LoadMods()) : 0;
                    var rep = svc.ExportWavLip(patch, voice);
                    // "WAV + LIP only": the DBVO Fix plugins and topic file in those folders are left as they are.
                    var files = B(p, "audioOnly") ? new List<string>() : WriteFixAndTopics(patch, B(p, "keepFix"), KeepFiles(p));
                    return new { rep.Written, rep.Skipped, rep.Failed, rep.Errors, files, removed };
                });
            case "patch.buildFuz": return StartFuz(p);
            case "patch.staleExports":
                return await Locked(() =>
                {
                    var patch = LoadPatch(S(p, "id"));
                    var sv = new Phase2Service(_lib, Runtime());
                    sv.KeepFiles = SharedFolderFiles(patch, LoadVoice(patch.VoicePackId), PatchModNames(patch));
                    return sv.StaleExportReasons(patch, LoadVoice(patch.VoicePackId), _lib.LoadMods()).Select(x => new { path = x.Path, why = x.Why }).ToList();
                });
            case "patch.writeFixPlugins": return await Locked(() => WritePatchFixPlugins(p));
            case "fix.check": return await Locked(() => FixCheck(p));
            case "fix.setName": return await Locked(() => SetFixName(p));
            case "patch.fixConflicts": return await Locked(() => FixConflicts(LoadPatch(S(p, "id"))));
            case "mod.fixConflicts": return await Locked(() => Phase1Service.ExistingFixPlugins(LoadMod(S(p, "id")), S(p, "folder")));
            case "patch.checks": return Checks(S(p, "id"));
            case "patch.autotag": return await AutoTag(p);
            default:
                var extra = await DispatchExtra(m, p);
                if (extra != NotHandled) return extra;
                var v70 = await DispatchV70(m, p);
                if (v70 != NotHandled) return v70;
                var rv = await DispatchRevoice(m, p, dropped);
                if (rv != NotHandled) return rv;
                var bk = await DispatchBooks(m, p, dropped);
                if (bk != NotHandled) return bk;
                var v82 = await DispatchV82(m, p, dropped);
                if (v82 != NotHandled) return v82;
                var bin = await DispatchBin(m, p);
                if (bin != NotHandled) return bin;
                var gr = await DispatchGrunts(m, p, dropped);
                if (gr != NotHandled) return gr;
                var te = await DispatchTakeEdit(m, p);
                if (te != NotHandled) return te;
                var va = await DispatchVariants(m, p);
                if (va != NotHandled) return va;
                throw new InvalidOperationException("Unknown action: " + m);
        }
    }

    private async Task<object?> Locked(Func<object?> f)
    {
        await _gate.WaitAsync();
        try { return await Task.Run(f); }
        finally { _gate.Release(); }
    }

    // ------------------------------------------------------------------ state

    private object State()
    {
        var voices = _lib.LoadVoicePacks();
        var (mods, patches) = ListRowsFor(voices);
        return new
        {
            libraryRoot = _lib.Root,
            jobRunning = _jobCts != null,
            settings = new
            {
                tools = new
                {
                    fonix = File.Exists(_settings.FonixDataPath), xwma = File.Exists(_settings.XwmaEncodePath),
                    ffmpeg = File.Exists(_settings.FfmpegPath), faceFx = File.Exists(_settings.FaceFxWrapperPath),
                    baseGame = Directory.Exists(_settings.BaseGameFolder), strings = Directory.Exists(_settings.StringsFolder),
                    sevenZip = File.Exists(_settings.SevenZipPath),
                    python = File.Exists(_settings.WavToLip.PythonPath),
                },
                _settings.SevenZipPath,
                _settings.PlayerNameLinesVoiced,
                _settings.LeadingTagsAsContext,
                wavToLip = _settings.WavToLip,
                categories = _settings.Categories,
                pronunciations = _settings.Pronunciations,
                defaultReferenceIds = _settings.DefaultReferenceIds,
                hasApiKey = !string.IsNullOrEmpty(Secrets.Unprotect(_settings.ElevenLabsApiKey)),
                _settings.FonixDataPath,
                _settings.XwmaEncodePath,
                _settings.FfmpegPath,
                _settings.FaceFxWrapperPath,
                _settings.BaseGameFolder,
                _settings.StringsFolder,
                _settings.StringsLanguage,
                _settings.BackupsToKeep,
                _settings.LastVoicePackId,
                aiProvider = new { _settings.AiProvider.Endpoint, _settings.AiProvider.Model, hasKey = !string.IsNullOrEmpty(_settings.AiProvider.ApiKey) },
                localEngines = _settings.LocalEngines,
                engineKeys = Core.Engines.TtsEngines.CloudIds.ToDictionary(e => e, e => _settings.EngineKeys.TryGetValue(e, out var k) && !string.IsNullOrEmpty(Secrets.Unprotect(k))),
                ui = _settings.Ui,
            },
            references = _settings.References,
            voicePacks = voices,
            // Credits per character each ElevenLabs voice pack's model was charged lately (null: not known yet); the patch cards use it.
            creditRates = voices.Where(v => v.Engine == "elevenlabs").ToDictionary(v => v.Id, v => LibraryRate(v.Eleven.ModelId)),
            mods,
            patches,
            fomods = _lib.LoadFomods().Select(f => new
            {
                f.Id, f.Name, f.VoicePackId, f.UpdatedUtc, f.LastBuildUtc, f.LastArchive,
                voicePack = voices.FirstOrDefault(v => v.Id == f.VoicePackId)?.Name ?? "",
                options = f.AllOptions().Count(), steps = f.Steps.Count,
            }).ToList(),
        };
    }

    private object SaveSettings(JsonElement p)
    {
        var s = p.GetProperty("settings");
        void Set(string name, Action<string> apply) { if (s.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String) apply(v.GetString()!); }
        Set("fonixDataPath", v => _settings.FonixDataPath = v);
        Set("xwmaEncodePath", v => _settings.XwmaEncodePath = v);
        Set("ffmpegPath", v => _settings.FfmpegPath = v);
        Set("faceFxWrapperPath", v => _settings.FaceFxWrapperPath = v);
        Set("baseGameFolder", v => _settings.BaseGameFolder = v);
        Set("stringsFolder", v => _settings.StringsFolder = v);
        Set("stringsLanguage", v => _settings.StringsLanguage = v);
        Set("aiEndpoint", v => _settings.AiProvider.Endpoint = v);
        Set("aiModel", v => _settings.AiProvider.Model = v);
        Set("voxCpmAddress", v => _settings.LocalEngines.VoxCpmAddress = v);
        Set("omniVoiceAddress", v => _settings.LocalEngines.OmniVoiceAddress = v);
        Set("sevenZipPath", v => _settings.SevenZipPath = v);
        if (s.TryGetProperty("wavToLip", out var wl) && wl.ValueKind == JsonValueKind.Object)
            _settings.WavToLip = wl.Deserialize<WavToLipSettings>(JsonOptions) ?? _settings.WavToLip;
        if (s.TryGetProperty("playerNameLinesVoiced", out var pv) && pv.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            _settings.PlayerNameLinesVoiced = pv.GetBoolean();
            Phase1Line.PlayerNamesVoicedByDefault = _settings.PlayerNameLinesVoiced;
        }
        if (s.TryGetProperty("leadingTagsAsContext", out var lt) && lt.ValueKind is JsonValueKind.True or JsonValueKind.False) _settings.LeadingTagsAsContext = lt.GetBoolean();
        if (s.TryGetProperty("backupsToKeep", out var bk) && bk.ValueKind == JsonValueKind.Number) _settings.BackupsToKeep = bk.GetInt32();
        if (s.TryGetProperty("pronunciations", out var pr) && pr.ValueKind == JsonValueKind.Array)
            _settings.Pronunciations = pr.Deserialize<List<Pronunciation>>(JsonOptions) ?? new();
        if (s.TryGetProperty("defaultReferenceIds", out var dr) && dr.ValueKind == JsonValueKind.Array)
            _settings.DefaultReferenceIds = dr.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList();
        if (s.TryGetProperty("ui", out var ui) && ui.ValueKind == JsonValueKind.Object)
            foreach (var kv in ui.EnumerateObject()) _settings.Ui[kv.Name] = kv.Value.ToString();
        _lib.Save(_settings);
        AutoDetectTools(); // e.g. a new base game folder finds the Creation Kit's FonixData.cdf / xWMAEncode.exe; a cleared path falls back to the included copy
        return State();
    }

    /// <summary>A key is saved for this engine and can still be read (a key copied from another PC can't).</summary>
    private bool HasEngineKey(string engine) => _settings.EngineKeys.TryGetValue(engine, out var k) && !string.IsNullOrEmpty(Secrets.Unprotect(k));

    /// <summary>The engine settings object of a voice pack's current engine (for summaries).</summary>
    private static object EngineSettingsOf(VoicePack v) => v.Engine switch
    {
        "voxcpm" => v.VoxCpm, "omnivoice" => v.OmniVoice, "fish" => v.Fish, "inworld" => v.Inworld,
        "cartesia" => v.Cartesia, "minimax" => v.MiniMax, "openai" => v.OpenAi, _ => v.Eleven,
    };

    /// <summary>A copy of the settings with secrets decrypted, for the core services.</summary>
    private AppSettings Runtime()
    {
        var copy = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(_settings, Library.Json), Library.Json)!;
        copy.ElevenLabsApiKey = Secrets.Unprotect(_settings.ElevenLabsApiKey);
        copy.AiProvider.ApiKey = Secrets.Unprotect(_settings.AiProvider.ApiKey);
        copy.EngineKeys = _settings.EngineKeys.ToDictionary(kv => kv.Key, kv => Secrets.Unprotect(kv.Value));
        return copy;
    }

    private ElevenLabsClient Client()
    {
        var key = Secrets.Unprotect(_settings.ElevenLabsApiKey);
        if (string.IsNullOrEmpty(key)) throw new InvalidOperationException("ElevenLabs needs your API key, and none is saved. Add it in Global Settings → General & tools → ElevenLabs.");
        return new ElevenLabsClient(key);
    }

    private ExternalTools Tools()
    {
        if (!File.Exists(_settings.FfmpegPath)) throw new InvalidOperationException("ffmpeg.exe wasn't found. Pick it in Global Settings → General & tools → Tools.");
        if (!File.Exists(_settings.FaceFxWrapperPath)) throw new InvalidOperationException("Making .lip files needs FaceFXWrapper.exe, and it wasn't found. Pick it in Global Settings → General & tools → Tools.");
        // Checked before anything is generated: a missing FonixData.cdf would otherwise fail each line after its audio was paid for.
        if (!File.Exists(_settings.FonixDataPath)) throw new InvalidOperationException("Making .lip files needs FonixData.cdf, and it wasn't found. Pick it in Global Settings → General & tools → Tools.");
        return new ExternalTools
        {
            FfmpegPath = _settings.FfmpegPath,
            FaceFxWrapperPath = _settings.FaceFxWrapperPath,
            XwmaEncodePath = _settings.XwmaEncodePath,
            FonixDataPath = _settings.FonixDataPath,
        };
    }

    /// <summary>The copy of a tool that ships with DBVO Studio (Tools\ffmpeg, Tools\7-Zip), if present.</summary>
    private static string? Bundled(string folder, string exe)
    {
        var f = Path.Combine(AppContext.BaseDirectory, "Tools", folder, exe);
        return File.Exists(f) ? f : null;
    }

    /// <summary>
    /// Fill in tool paths that are empty or no longer exist: the copies that ship with the app (ffmpeg, 7-Zip),
    /// then an installed DBVO Voice Pack Maker, then the Skyrim Special Edition folder (Creation Kit files:
    /// Tools\Audio\xWMAEncode.exe, Data\Sound\Voice\Processing\FonixData.cdf), then the default Steam folder.
    /// </summary>
    private void AutoDetectTools()
    {
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var skyrimRoots = new List<string>();
        if (!string.IsNullOrWhiteSpace(_settings.BaseGameFolder))
        {
            var b = _settings.BaseGameFolder.TrimEnd('\\', '/');
            skyrimRoots.Add(Path.GetFileName(b).Equals("Data", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(b) ?? b : b);
        }
        skyrimRoots.Add(Path.Combine(pf86, "Steam", "steamapps", "common", "Skyrim Special Edition"));
        skyrimRoots.Add(Path.Combine(pf, "Steam", "steamapps", "common", "Skyrim Special Edition"));
        var dirs = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "Tools", "ffmpeg"),
            Path.Combine(AppContext.BaseDirectory, "Tools", "7-Zip"),
            Path.Combine(AppContext.BaseDirectory, "bin"),
            AppContext.BaseDirectory,
            Path.Combine(pf, "DBVO Voice Pack Maker"),
            Path.Combine(la, "DBVO Voice Pack Maker"),
            Path.Combine(la, "Programs", "DBVO Voice Pack Maker"),
            Path.Combine(pf, "7-Zip"),
        };
        foreach (var r in skyrimRoots) { dirs.Add(Path.Combine(r, "Tools", "Audio")); dirs.Add(Path.Combine(r, "Tools", "LipGen")); dirs.Add(Path.Combine(r, "Data", "Sound", "Voice", "Processing")); }
        bool changed = false;
        string? Find(params string[] names) => dirs.SelectMany(d => names.Select(n => Path.Combine(d, n))).FirstOrDefault(File.Exists);
        void Fill(Func<string> get, Action<string> set, params string[] names)
        {
            var cur = get();
            if (File.Exists(cur)) return;
            // A path on a drive that isn't there right now (an unplugged USB drive) is left alone.
            if (!string.IsNullOrWhiteSpace(cur) && Path.IsPathRooted(cur) && Path.GetPathRoot(cur) is { Length: > 0 } root && !Directory.Exists(root)) return;
            var f = Find(names);
            if (f != null) { set(f); changed = true; }
        }
        Fill(() => _settings.FfmpegPath, v => _settings.FfmpegPath = v, "ffmpeg.exe", "ffmpeg-x86_64-pc-windows-msvc.exe");
        Fill(() => _settings.SevenZipPath, v => _settings.SevenZipPath = v, "7z.exe");
        Fill(() => _settings.FaceFxWrapperPath, v => _settings.FaceFxWrapperPath = v, "FaceFXWrapper.exe", "FaceFXWrapper-x86_64-pc-windows-msvc.exe");
        Fill(() => _settings.XwmaEncodePath, v => _settings.XwmaEncodePath = v, "xWMAEncode.exe", "xwmaencode.exe", "xwmaencode-x86_64-pc-windows-msvc.exe");
        Fill(() => _settings.FonixDataPath, v => _settings.FonixDataPath = v, "FonixData.cdf");
        if (changed) _lib.Save(_settings);
    }

    // ------------------------------------------------------------------ dialogs

    private object? PickFile(string title, string filter, bool multi)
    {
        return _owner.Dispatcher.Invoke(() =>
        {
            var d = new OpenFileDialog { Title = string.IsNullOrEmpty(title) ? "Choose file" : title, Multiselect = multi, Filter = string.IsNullOrEmpty(filter) ? "All files|*.*" : filter };
            if (d.ShowDialog(_owner) != true) return null;
            return multi ? d.FileNames : (object)d.FileName;
        });
    }

    private string? PickFolder(string title)
    {
        return _owner.Dispatcher.Invoke(() =>
        {
            var d = new OpenFolderDialog { Title = string.IsNullOrEmpty(title) ? "Choose folder" : title };
            return d.ShowDialog(_owner) == true ? d.FolderName : null;
        });
    }

    private static void OpenPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
        else if (Directory.Exists(path)) Process.Start("explorer.exe", $"\"{path}\"");
    }

    // ------------------------------------------------------------------ Phase 1

    private Mod LoadMod(string id) => _lib.LoadMod(id) ?? throw new InvalidOperationException("Mod not found.");
    private VoicePack LoadVoice(string id) => _lib.LoadVoicePacks().FirstOrDefault(v => v.Id == id) ?? throw new InvalidOperationException("Voice pack not found.");
    // One shared instance per patch, so a running job and edits in the grid work on the same object.
    private readonly Dictionary<string, DbvoPatch> _patches = new();

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
    /// <summary>The user's Downloads folder, also when it was moved (OneDrive, another drive).</summary>
    private static string DownloadsFolder()
    {
        try
        {
            if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out var ptr) == 0)
            {
                try { var p = System.Runtime.InteropServices.Marshal.PtrToStringUni(ptr); if (!string.IsNullOrEmpty(p)) return p; }
                finally { System.Runtime.InteropServices.Marshal.FreeCoTaskMem(ptr); }
            }
        }
        catch { /* not Windows, or the shell call failed: the usual place */ }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    /// <summary>A file in the library as a media.dbvo URL; every folder and file name is escaped (# and % in Legacy names).</summary>
    private string MediaUrl(string path) => "https://media.dbvo/" + string.Join("/", Path.GetRelativePath(_lib.Root, path).Split('\\', '/').Select(Uri.EscapeDataString));

    private DbvoPatch LoadPatch(string id)
    {
        lock (_patches)
        {
            if (_patches.TryGetValue(id, out var cached)) return cached;
            var p = _lib.LoadPatch(id) ?? throw new InvalidOperationException("DBVO Patch not found.");
            // Lines left "Generating" when the app closed during a batch: nothing is generating them now.
            foreach (var l in p.Lines.Where(l => l.Status == Phase2Status.Generating)) l.Status = l.Takes.Count > 0 ? Phase2Status.Generated : Phase2Status.Pending;
            // Patches from the first test build had no folders of their own: fill them from the voice pack's templates.
            if (string.IsNullOrWhiteSpace(p.WavLipFolder) && string.IsNullOrWhiteSpace(p.FinalRoot))
            {
                var v = _lib.LoadVoicePacks().FirstOrDefault(x => x.Id == p.VoicePackId);
                var modName = _lib.LoadMods().FirstOrDefault(m => p.ModIds.Contains(m.Id))?.Name ?? p.Name;
                if (v != null && (v.Destinations.WavLipFolder.Length > 0 || v.Destinations.FinalRoot.Length > 0))
                {
                    if (v.Destinations.WavLipFolder.Length > 0) p.WavLipFolder = Phase2Service.ExpandTemplate(v.Destinations.WavLipFolder, modName, v, p);
                    if (v.Destinations.FinalRoot.Length > 0) p.FinalRoot = Phase2Service.ExpandTemplate(v.Destinations.FinalRoot, modName, v, p);
                    _lib.Save(p);
                }
            }
            _patches[id] = p;
            return p;
        }
    }

    private void ForgetPatch(string id)
    {
        lock (_patches) _patches.Remove(id);
    }

    private static object ModSummary(Mod m) => new
    {
        m.Id, m.Name, m.Version, m.UpdatedUtc, m.Category,
        plugins = m.Plugins.Select(p => new
        {
            p.FileName, p.IsTopicFile,
            lines = p.Lines.Count(l => l.Status != Phase1Status.Removed),
            topicLines = Phase1Service.TopicLines(p).Count,
            fixes = Phase1Service.FixEdits(p).Count,
            flagged = p.Lines.Count(l => l.IsFlagged && l.Status != Phase1Status.Removed && !l.Excluded),
            unreviewed = Phase1Service.UnreviewedFlags(p).Count,
            playerNames = p.Lines.Count(l => l.IsPlayerName && l.Status != Phase1Status.Removed),
            needsFix = p.NeedsFixPlugin,
        }).ToList(),
    };

    private object ModDto(Mod m)
    {
        var svc = new Phase1Service(_lib, Runtime());
        var mastersDir = Path.Combine(_lib.ModFolder(m.Id), "masters");
        return new
        {
            m.Id, m.Name, m.Version, m.NexusUrl, m.UpdatedUtc, m.Category, aliasValues = m.AliasValues,
            uploadedMasters = Directory.Exists(mastersDir) ? Directory.GetFiles(mastersDir).Select(Path.GetFileName).ToList() : new List<string?>(),
            plugins = m.Plugins.Select(p => PluginDto(svc, m, p, true)).ToList(),
        };
    }

    private static object PluginDto(Phase1Service svc, Mod m, ModPlugin p, bool withLines) => new
    {
        p.FileName, p.FixFileName, p.FixName, p.StudioFixFileName, p.Masters, p.Localized, p.Notices, p.ImportedUtc, p.FixPrefix, p.IsTopicFile, p.ImportedFixPlugin,
        fixUndo = p.Lines.Any(l => l.FixImport != null),
        missingMasters = withLines && !p.IsTopicFile ? SafeMissing(svc, m, p) : new List<MissingMaster>(),
        needsFix = p.NeedsFixPlugin,
        fixes = p.IsTopicFile ? 0 : Phase1Service.FixEdits(p).Count,
        topicLines = Phase1Service.TopicLines(p).Count,
        topicFileName = Phase1Service.TopicFileName(p),
        unreviewed = Phase1Service.UnreviewedFlags(p).Count,
        playerNames = p.Lines.Count(l => l.IsPlayerName && l.Status != Phase1Status.Removed),
        playerNamesExported = p.Lines.Count(l => l.IsPlayerName && l.PlayerNameExported && l.Status != Phase1Status.Removed && !l.Excluded),
        lines = withLines ? p.Lines.OrderBy(l => l.Status == Phase1Status.Removed).ThenBy(l => l.Order).Select(l => Line1Dto(l, p.IsTopicFile)).ToList() : null,
    };

    private static List<MissingMaster> SafeMissing(Phase1Service svc, Mod m, ModPlugin p)
    {
        try { return File.Exists(p.StoredFile) ? svc.FindMissingMasters(m, PluginFile.Read(p.StoredFile, new HashSet<string>())) : new(); }
        catch { return new(); }
    }

    private static object Line1Dto(Phase1Line l, bool topicFile) => new
    {
        key = l.Key,
        formId = topicFile ? "" : l.FormId.ToString("X8"),
        record = topicFile ? "topic line" : l.Field == LineField.TopicText ? "DIAL FULL" : "INFO RNAM",
        l.EditorId, l.Original, l.Suggested, l.Final, kind = l.Kind.ToString(), l.UserEdited, l.Reviewed,
        l.HiddenByPrompts, l.IncludeAnyway, l.Excluded, status = l.Status.ToString(), l.PreviousFinal, l.PreviousOriginal,
        l.Variants, needsOverride = !topicFile && l.NeedsOverride, flagged = l.IsFlagged, resolved = l.IsResolved, wasFlagged = l.WasFlagged,
        voiced = l.Voiced, l.VoiceApproved, l.FixApproved, defaultVoice = l.DefaultVoice, defaultFix = l.DefaultFix,
        inFix = !topicFile && l.NeedsOverride, stage = l.IsStageDirection, needsDecision = l.NeedsVoiceDecision,
        changed = l.Final != null && l.Final != l.Original,
        isPlayerName = l.IsPlayerName, l.PlayerNameExported, l.Proofread,
        hasOtherAlias = ScriptRules.HasOtherAlias(l.Original),
        hasPlaceholder = l.Final != null && ScriptRules.HasPlaceholder(LineNaming.SpokenPart(l.Final)),
    };

    /// <summary>The script's verdict on a text the user is typing (live validation in Phase 1).</summary>
    private static object CheckText(string text)
    {
        var r = ScriptRules.Classify(text, null);
        string? problem = r.Kind switch
        {
            LineKind.Broken when ScriptRules.HasPlayerAlias(text) && !ScriptRules.HasOtherAlias(text) => null,
            LineKind.Broken when ScriptRules.HasOtherAlias(text) => "Still contains an alias placeholder, so it can't be voiced as is.",
            LineKind.Broken => "The script would still mark this BROKEN (for example because of * or a misplaced < or parenthesis).",
            LineKind.TooLong => $"Still {text.Trim().Length} characters: lines over {ScriptRules.MaxLength} crash DBVO.",
            LineKind.Fixed => "The script would still reformat this: " + r.Final,
            _ => null,
        };
        var reasons = ScriptRules.Explain(text);
        // A valid line, and a player-name line with no other alias (voiced in player-name patches), have nothing to fix.
        if (problem == null && (r.Kind == LineKind.Valid || r.Kind == LineKind.Broken)) reasons.Clear();
        bool stage = ScriptRules.IsStageDirection(text);
        if (stage)
        {
            // A whole-line stage direction is a choice (voice it or keep it silent), not an error.
            reasons = reasons.Where(x => x.Contains("space") || x.Contains("asterisk") || x.Contains("semicolon") || x.Contains("150")).ToList();
            problem = null;
        }
        return new
        {
            kind = r.Kind.ToString(), length = ScriptRules.Trim(text).Length, max = ScriptRules.MaxLength,
            problem = reasons.Count > 0 ? string.Join("\n", reasons) : problem, reasons,
            fix = r.Kind == LineKind.Fixed ? r.Final : null,
            isPlayerName = ScriptRules.HasPlayerAlias(text),
            stage,
        };
    }

    private object ImportPlugins(JsonElement p)
    {
        var mod = LoadMod(S(p, "id"));
        var paths = Paths(p, "paths").Where(f => new[] { ".esp", ".esm", ".esl", ".txt" }.Contains(Path.GetExtension(f).ToLowerInvariant())).ToList();
        if (paths.Count == 0) throw new InvalidOperationException("Choose .esp, .esm or .esl plugins, or topic .txt files.");
        // An import changes only this mod, so only its own file is backed up: seconds, where a whole-library backup
        // takes minutes on a big library.
        if (!B(p, "noBackup")) _lib.BackupFiles(new[] { Path.Combine(_lib.ModFolder(mod.Id), "mod.json") }, "before-import-" + mod.Name, _settings.BackupsToKeep);
        var svc = new Phase1Service(_lib, Runtime());
        var reports = new List<object>();
        foreach (var f in paths)
        {
            var r = Path.GetExtension(f).Equals(".txt", StringComparison.OrdinalIgnoreCase) ? svc.ImportTopicFile(mod, f) : svc.Import(mod, f);
            reports.Add(new { plugin = r.Plugin.FileName, r.Added, r.Changed, r.Removed, r.Kept, r.UnresolvedStrings, missingMasters = r.MissingMasters });
        }
        return new { mod = ModDto(LoadMod(mod.Id)), reports };
    }

    private object UpdatePhase1Line(JsonElement p)
    {
        var mod = LoadMod(S(p, "modId"));
        var plugin = mod.Plugins.First(x => x.FileName == S(p, "plugin"));
        var line = plugin.Lines.First(x => x.Key == S(p, "key"));
        switch (S(p, "action"))
        {
            case "setFinal": Phase1Service.SetFinal(line, S(p, "value")); break;
            case "accept": Phase1Service.AcceptSuggestion(line); break;
            case "revert": Phase1Service.RevertToOriginal(line); break;
            case "proofread":
                // Proofread lines: the text as the user left it (an edit goes into the DBVO Fix plugin like any edit).
                if (p.TryGetProperty("text", out var pt) && pt.ValueKind == JsonValueKind.String && pt.GetString()!.Trim() != (line.Final ?? line.Original).Trim())
                    Phase1Service.SetFinal(line, pt.GetString());
                line.Proofread = true;
                break;
            case "unproofread": line.Proofread = false; break;
            case "exclude": line.Excluded = B(p, "value"); line.Reviewed = line.Excluded || !line.IsFlagged; break;
            case "includeHidden": line.IncludeAnyway = B(p, "value"); break;
            case "variants":
                line.Variants = Strings(p, "value").Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
                line.Reviewed = !line.IsFlagged;
                break;
            case "keepPrevious":
                if (line.PreviousFinal != null) Phase1Service.SetFinal(line, line.PreviousFinal);
                line.Status = Phase1Status.Active;
                break;
            case "acceptChange": line.Status = Phase1Status.Active; line.Reviewed = true; break;
            case "voice": Phase1Service.SetVoice(line, NB(p, "value")); break;
            case "fix": line.FixApproved = NB(p, "value"); if (!line.IsFlagged) line.Reviewed = true; break;
            case "approve":
                Phase1Service.Approve(line, B(p, "value"));
                break;
            default: throw new InvalidOperationException("Unknown line action.");
        }
        _lib.Save(mod);
        return new { line = Line1Dto(line, plugin.IsTopicFile), plugin = PluginDto(new Phase1Service(_lib, Runtime()), mod, plugin, false) };
    }

    /// <summary>Proofread lines: AI suggestions for up to one batch of lines (spelling, grammar, punctuation).</summary>
    private async Task<object> ProofreadBatch(JsonElement p)
    {
        var mod = LoadMod(S(p, "modId"));
        var plugin = mod.Plugins.First(x => x.FileName == S(p, "plugin"));
        var keys = Strings(p, "keys").Take(Core.Text.Proofreader.BatchSize).ToList();
        var byKey = plugin.Lines.GroupBy(l => l.Key).ToDictionary(g => g.Key, g => g.First());
        var lines = keys.Where(byKey.ContainsKey).Select(k => (k, byKey[k].Final ?? byKey[k].Original)).Where(x => !string.IsNullOrWhiteSpace(x.Item2)).ToList();
        if (lines.Count == 0) return new { suggestions = Array.Empty<object>() };
        var rt = Runtime();
        using var ai = new AutoTagger(rt.AiProvider.Endpoint, rt.AiProvider.ApiKey, rt.AiProvider.Model);
        var (prompt, sent) = Core.Text.Proofreader.BuildBatch(lines);
        var r = await ai.ChatAsync(Core.Text.Proofreader.SystemPrompt, prompt, 0.1, CancellationToken.None);
        if (r.Error != null) throw new InvalidOperationException(r.Error);
        List<Core.Text.ProofSuggestion> list;
        try { list = Core.Text.Proofreader.ParseReply(r.Text!, sent); }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            throw new InvalidOperationException("The AI provider's answer couldn't be read as suggestions. Try again, or try another model in " + FriendlyError.AiPlace + ".");
        }
        return new { suggestions = list.Select(x => new { key = x.Key, text = x.Text, kind = x.Kind, why = x.Why }) };
    }

    private object BulkPhase1(JsonElement p)
    {
        var mod = LoadMod(S(p, "modId"));
        var plugin = mod.Plugins.First(x => x.FileName == S(p, "plugin"));
        var keys = Strings(p, "keys").ToHashSet();
        foreach (var line in plugin.Lines.Where(l => keys.Contains(l.Key)))
        {
            switch (S(p, "action"))
            {
                case "accept": Phase1Service.AcceptSuggestion(line); break;
                case "revert": Phase1Service.RevertToOriginal(line); break;
                case "exclude": line.Excluded = true; line.Reviewed = true; break;
                case "include": line.Excluded = false; if (line.IsFlagged) line.Reviewed = false; break;
                case "voiceOn": Phase1Service.SetVoice(line, true); break;
                case "voiceOff": Phase1Service.SetVoice(line, false); break;
                case "fixOn": line.FixApproved = true; if (!line.IsFlagged) line.Reviewed = true; break;
                case "fixOff": line.FixApproved = false; if (!line.IsFlagged) line.Reviewed = true; break;
                case "approve": Phase1Service.Approve(line); break;
            }
        }
        _lib.Save(mod);
        return ModDto(mod);
    }

    private object WriteModOutputs(JsonElement p)
    {
        var mod = LoadMod(S(p, "id"));
        var svc = new Phase1Service(_lib, Runtime());
        var folders = Strings(p, "fixFolders");
        var topicFolder = S(p, "topicFolder");
        if (string.IsNullOrWhiteSpace(topicFolder)) topicFolder = folders.FirstOrDefault() ?? throw new InvalidOperationException("Choose a folder.");
        var written = mod.Plugins.SelectMany(pl => svc.WriteOutputs(mod, pl, folders, topicFolder, B(p, "keepFix"), keepFiles: KeepFiles(p))).ToList();
        return written;
    }

    // ------------------------------------------------------------------ Phase 2

    private object PatchDto(DbvoPatch patch)
    {
        var voice = _lib.LoadVoicePacks().FirstOrDefault(v => v.Id == patch.VoicePackId);
        var mods = _lib.LoadMods();
        return new
        {
            patch.Id, patch.Name, patch.VoicePackId, patch.ModIds, patch.ReferenceIds, patch.WavLipFolder, patch.FinalRoot,
            fuzTemplate = voice == null ? patch.FuzTemplate : Phase2Service.ResolveFuzTemplate(patch, voice),
            patch.OverwriteWavLip, patch.TagsAsContext, patch.OverwriteFuz, patch.OverwriteFix, patch.FixFolder, patch.Kind, patch.SourceFolders, patch.LastFuzUtc, patch.TtsForMissing, patch.ExportApprovedOnly,
            voiceName = voice?.Name ?? "", voiceColor = voice?.Color ?? "",
            category = mods.FirstOrDefault(m => patch.ModIds.Contains(m.Id))?.Category ?? "Misc",
            mediaBase = "https://media.dbvo/" + Path.GetRelativePath(_lib.Root, _lib.PatchFolder(patch.Id)).Replace('\\', '/') + "/",
            modNames = mods.Where(m => patch.ModIds.Contains(m.Id)).ToDictionary(m => m.Id, m => m.Name),
            lines = patch.Lines.Select(l => Line2Dto(l, voice)).ToList(),
        };
    }

    private static object Line2Dto(Phase2Line l, VoicePack? v) => new
    {
        l.LineId, l.FinalLine, l.OriginalLine, l.Spoken, l.SpokenEdited, status = l.Status.ToString(), l.OmittedBy, l.OverrideOmit,
        omitted = l.IsOmitted, l.LastError, l.TagSuggestion, l.SelectedTakeId, l.Marked, excluded = l.Excluded, undo = l.UndoSpoken != null, approved = l.Approved, effect = l.Effect, soften = l.Soften, noise = l.NoiseReduced,
        hasSource = l.SourceWav != null, sourceWav = l.SourceWav,
        stem = v == null ? "" : LineNaming.Stem(l.FinalLine, v.Naming),
        legacyName = LineNaming.Legacy(l.FinalLine),
        differs = l.SpokenDiffersFromFinal, editedInPhase1 = l.EditedInPhase1, textChanged = l.TextChanged,
        stale = l.SelectedTake != null && l.SelectedTake.SpokenText != l.Spoken,
        sources = l.Sources.Select(s => new { s.ModId, s.Plugin, formId = s.FormId.ToString("X8"), field = s.Field.ToString() }),
        takes = l.Takes.Select(t => new { t.Id, t.Slot, t.CreatedUtc, t.SpokenText, t.Settings, wav = t.WavPath.Replace('\\', '/'), t.DurationSeconds, kept = t.Kept, t.Qa, original = t.OriginalFuz != null }),
    };

    private object UpdatePhase2Line(JsonElement p, bool save = true)
    {
        var patch = LoadPatch(S(p, "id"));
        var voice = LoadVoice(patch.VoicePackId);
        var line = patch.Lines.First(l => l.LineId == S(p, "lineId"));
        // what the Variants Pack reads: stars, takes, and which lines are exported
        if (S(p, "action") is "keep" or "deleteTake" or "selectTake" or "exclude" or "include" or "overrideOmit" or "approve") NotWhilePackBuilds(patch);
        lock (line) // a generation may be putting a new take on this line at the same moment
        switch (S(p, "action"))
        {
            case "spoken":
                line.UndoSpoken = null;
                line.TextChanged = false;
                line.Spoken = S(p, "value");
                line.SpokenEdited = line.Spoken != SpokenText.DefaultFor(line.FinalLine);
                line.TagSuggestion = null;
                line.RefreshStale();
                break;
            case "resetSpoken":
                line.TextChanged = false;
                line.UndoSpoken = line.Spoken;
                line.Spoken = SpokenText.DefaultFor(line.FinalLine);
                line.SpokenEdited = false;
                line.TagSuggestion = null; // made from the text just replaced
                line.RefreshStale();
                break;
            case "undoReset":
                if (line.UndoSpoken != null) { line.Spoken = line.UndoSpoken; line.SpokenEdited = line.Spoken != SpokenText.DefaultFor(line.FinalLine); line.TagSuggestion = null; }
                line.UndoSpoken = null;
                line.RefreshStale();
                break;
            case "exclude": line.Excluded = true; break;
            case "include": line.Excluded = false; break;
            case "okAsIs": line.TextChanged = false; break; // the mod changed the line; the spoken text is fine as it is
            case "keep":
                {
                    var kt = line.Takes.FirstOrDefault(x => x.Id == (S(p, "value") is { Length: > 0 } v ? v : line.SelectedTakeId));
                    if (kt != null) { kt.Kept = p.TryGetProperty("kept", out var kv) ? kv.GetBoolean() : !kt.Kept; kt.VariantPending = false; } // a star decides a Creative variant here too
                }
                break;
            case "selectTake":
                if (line.Takes.Any(x => x.Id == S(p, "value")))
                {
                    line.SelectedTakeId = S(p, "value");
                    line.Status = Phase2Status.Generated;
                    line.RefreshStale();
                }
                break;
            case "deleteTake":
                NoUndoHere();
                var t = line.Takes.FirstOrDefault(x => x.Id == S(p, "value"));
                if (t != null)
                {
                    line.Takes.Remove(t);
                    var dir = Path.GetDirectoryName(Path.Combine(_lib.PatchFolder(patch.Id), t.WavPath));
                    try { if (dir != null && Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
                    try { var dry = TakeEffects.DryPath(_lib.PatchFolder(patch.Id), t); if (File.Exists(dry)) File.Delete(dry); } catch { }
                    if (line.SelectedTakeId == t.Id) line.SelectedTakeId = line.Takes.LastOrDefault()?.Id;
                    if (line.Takes.Count == 0) { line.Status = line.IsOmitted ? Phase2Status.Omitted : Phase2Status.Pending; line.NoAdopt = true; }
                    else line.RefreshStale();
                }
                break;
            case "overrideOmit":
                line.OverrideOmit = B(p, "value");
                if (!line.IsOmitted && line.Status == Phase2Status.Omitted) line.Status = Phase2Status.Pending;
                if (line.IsOmitted && line.Takes.Count == 0) line.Status = Phase2Status.Omitted;
                break;
            case "acceptTags":
                if (line.TagSuggestion != null) { line.Spoken = line.TagSuggestion; line.SpokenEdited = true; }
                line.TagSuggestion = null;
                line.RefreshStale();
                break;
            case "rejectTags":
                line.TagSuggestion = null;
                break;
            case "mark":
                line.Marked = B(p, "value");
                break;
            case "approve":
                line.Approved = B(p, "value") && line.Takes.Count > 0;
                break;
            default: throw new InvalidOperationException("Unknown line action.");
        }
        if (save) _lib.Save(patch);
        return Line2Dto(line, voice);
    }

    private object BulkTags(JsonElement p)
    {
        var patch = LoadPatch(S(p, "id"));
        var voice = LoadVoice(patch.VoicePackId);
        var ids = p.TryGetProperty("lineIds", out var li) && li.ValueKind == JsonValueKind.Array ? Strings(p, "lineIds").ToHashSet() : null;
        var tags = Strings(p, "tags");
        bool remove = S(p, "mode") == "remove";
        var placement = S(p, "placement"); // "" = before everything (tag chips), "after" = after the line's leading tags, "replace" = instead of them
        int n = 0;
        foreach (var line in patch.Lines.Where(l => !l.IsOmitted && (ids == null || ids.Contains(l.LineId))))
        {
            var before = line.Spoken;
            line.Spoken = remove ? SpokenText.RemoveTags(line.Spoken, tags)
                : placement.Length > 0 ? SpokenText.AddTagsAfterLeading(line.Spoken, tags, placement == "replace")
                : SpokenText.AddPrefixTags(line.Spoken, tags);
            if (line.Spoken != before)
            {
                n++;
                line.SpokenEdited = true;
                line.TagSuggestion = null; // an AI tag suggestion was made from the text before this change
                line.RefreshStale();
            }
        }
        _lib.Save(patch);
        return new { changed = n, patch = PatchDto(patch) };
    }

    /// <summary>Credits per character for an ElevenLabs model, from its model_rates (null when the model list can't be read).</summary>
    private async Task<double?> CreditRate(string modelId)
    {
        try
        {
            if (_models == null) { using var c = Client(); _models = await c.GetModelsAsync(); }
            var m = _models.FirstOrDefault(x => x.ModelId == modelId);
            return m?.Rates == null ? null : m.Rates.CharacterCostMultiplier * m.Rates.CostDiscountMultiplier;
        }
        catch { return null; }
    }

    private async Task<object?> EstimateAsync(JsonElement p)
    {
        // Under the lock: the usual estimate, plus the characters actually sent (pronunciation rules applied).
        object? o = null; int sent = 0; string? modelId = null;
        await Locked(() =>
        {
            o = Estimate(p);
            var patch = LoadPatch(S(p, "id"));
            var voice = LoadVoice(patch.VoicePackId);
            if (voice.Engine is not "elevenlabs") return null; // other engines: no ElevenLabs credits
            var lines = SelectLines(patch, p);
            if (patch.Kind == "vc") lines = lines.Where(l => l.SourceWav == null).ToList(); // only text-to-speech lines bill characters
            modelId = voice.Eleven.ModelId;
            sent = Phase2Service.SentCharacters(lines, Phase2Service.MergePronunciations(_settings.Pronunciations, voice.Pronunciations), modelId, patch.TagsAsContext && patch.Kind != "vc");
            return null;
        });
        if (modelId == null || o == null) return o;
        // Outside the lock: what recent takes with the model were charged, else ElevenLabs' listed rate (cached).
        var (rate, measured) = await RateFor(modelId, LoadPatch(S(p, "id")).Lines);
        var d = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(o, JsonOptions), JsonOptions)!;
        var extra = JsonSerializer.SerializeToElement(new { sentCharacters = sent, creditRate = rate, rateMeasured = measured, credits = rate == null ? (int?)null : (int)Math.Ceiling(sent * rate.Value), rateModel = modelId }, JsonOptions);
        foreach (var kv in extra.EnumerateObject()) d[kv.Name] = kv.Value.Clone();
        return d;
    }

    private object Estimate(JsonElement p)
    {
        var patch = LoadPatch(S(p, "id"));
        var voice = LoadVoice(patch.VoicePackId);
        var lines = SelectLines(patch, p);
        var e = voice.Eleven;
        var vs = ModelCapabilities.Build(e.ModelId, e.Stability, e.Similarity, e.Style, e.SpeakerBoost, e.Speed);
        if (patch.Kind == "vc")
        {
            var st = voice.Sts;
            var tts = lines.Where(l => l.SourceWav == null).ToList();
            lines = lines.Where(l => l.SourceWav != null).ToList();
            double seconds = lines.Sum(l => Phase2Service.WavSeconds(l.SourceWav!));
            return new
            {
                kind = "vc", count = lines.Count + tts.Count, srcCount = lines.Count, seconds, voice = st.VoiceName, voiceId = st.VoiceId, model = st.ModelId, st.OutputFormat, st.Concurrency, st.Seed,
                st.Stability, st.Similarity, st.Style, st.SpeakerBoost, st.RemoveBackgroundNoise,
                voice.Loudnorm, voice.GainDb, voice.TrimTailMs, voice.FadeOutMs, naming = voice.Naming.ToString(),
                missingSource = patch.Lines.Count(l => !l.IsOmitted && !l.Excluded && l.SourceWav == null),
                ttsCount = tts.Count, ttsCharacters = tts.Sum(l => l.Spoken.Length), ttsEngine = voice.Engine,
                ttsVoice = voice.CurrentVoice(false).Name,
                standardWarning = voice.StandardVoiceWarning(true),
            };
        }
        if (voice.Engine is not "elevenlabs")
        {
            var prons = Phase2Service.MergePronunciations(_settings.Pronunciations, voice.Pronunciations);
            return new
            {
                kind = voice.Engine, engineName = Core.Engines.TtsEngines.Name(voice.Engine), count = lines.Count, characters = lines.Sum(l => l.Spoken.Length),
                // what the engine is sent: tags kept, translated or left out the way this engine needs
                sentCharacters = lines.Sum(l => Core.Engines.TtsEngines.EngineText(voice.Engine, Phase2Service.ApplyPronunciations(l.Spoken, prons, "local"),
                    voice.MiniMax.Model).Text.Length),
                cloud = Core.Engines.TtsEngines.IsCloud(voice.Engine),
                hasKey = !Core.Engines.TtsEngines.IsCloud(voice.Engine) || HasEngineKey(voice.Engine)
                    || voice.Engine == "openai" && Core.Engines.TtsEngines.IsLocalAddress(voice.OpenAi.BaseUrl),
                voiceId = voice.CurrentVoice(false).Name,
                engineSettings = EngineSettingsOf(voice),
                standardWarning = voice.StandardVoiceWarning(false),
                voice.Loudnorm, voice.GainDb, voice.TrimTailMs, voice.FadeOutMs, naming = voice.Naming.ToString(),
                pronunciations = Phase2Service.MergePronunciations(_settings.Pronunciations, voice.Pronunciations).Count,
            };
        }
        return new
        {
            kind = "elevenlabs",
            count = lines.Count,
            characters = lines.Sum(l => l.Spoken.Length),
            voice = e.VoiceName, voiceId = e.VoiceId, model = e.ModelId, e.OutputFormat, e.Concurrency, e.Seed, e.LanguageCode, e.TextNormalization,
            settings = new { stability = vs.Stability, similarityBoost = vs.SimilarityBoost, style = vs.Style, useSpeakerBoost = vs.UseSpeakerBoost, speed = vs.Speed },
            voice.Loudnorm, voice.GainDb, voice.TrimTailMs, voice.FadeOutMs, naming = voice.Naming.ToString(),
            pronunciations = Phase2Service.MergePronunciations(_settings.Pronunciations, voice.Pronunciations).Count,
            dictionaries = e.PronunciationDictionaryIds.Count,
            standardWarning = voice.StandardVoiceWarning(false),
        };
    }

    private static List<Phase2Line> SelectLines(DbvoPatch patch, JsonElement p)
    {
        var mode = S(p, "mode", "missing");
        List<string>? ids = p.TryGetProperty("lineIds", out var li) && li.ValueKind == JsonValueKind.Array ? Strings(p, "lineIds") : null;
        return mode switch
        {
            "selected" => Phase2Service.Eligible(patch, true, ids ?? new List<string>()),
            "marked" => Phase2Service.Eligible(patch, true, patch.Lines.Where(l => l.Marked).Select(l => l.LineId)),
            "all" => Phase2Service.Eligible(patch, true),
            "edited" => Phase2Service.Eligible(patch, false, null, edited: true),
            _ => Phase2Service.Eligible(patch, false),
        };
    }

    private object StartGenerate(JsonElement p)
    {
        if (_jobCts != null) throw new InvalidOperationException("Another task is still running (see the bar at the top). Wait for it to finish, or press Cancel there.");
        var id = S(p, "id");
        var mode = S(p, "mode", "missing");
        List<string>? ids = p.TryGetProperty("lineIds", out var li) && li.ValueKind == JsonValueKind.Array ? Strings(p, "lineIds") : null;
        _jobCts = NewJob(S(p, "id"));
        var ct = _jobCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                var patch = LoadPatch(id);
                var started = DateTime.UtcNow;
                LiveStart(patch.Id, () => _lib.Save(patch));
                var voice = LoadVoice(patch.VoicePackId);
                var lines = SelectLines(patch, p);
                // A few new takes overwrite nothing, so they start at once; before batches a backup of this patch's file
                // (generating changes nothing else; a whole-library zip took minutes on a big library).
                Emit("progress", new { kind = "generate", done = 0, total = lines.Count, failed = 0, current = (string?)null, message = (string?)null });
                if (lines.Count > 5) _lib.BackupPatch(patch.Id, "before-generate-" + patch.Name, _settings.BackupsToKeep);
                var svc = new Phase2Service(_lib, Runtime());
                var progress = new DirectProgress<GenerationProgress>(g => Emit("progress", new { kind = "generate", g.Done, g.Total, g.Failed, g.Current, g.Message }));
                Emit("progress", new { kind = "generate", done = 0, total = lines.Count, failed = 0, current = (string?)null, message = (string?)null });
                // Tags as context: warn once if ElevenLabs bills a take for more than its words (it started billing the context).
                double? ctxRate = patch.TagsAsContext && patch.Kind != "vc" && voice.Engine == "elevenlabs" ? (await RateFor(voice.Eleven.ModelId, patch.Lines)).Rate : null;
                bool ctxWarned = false;
                Task OnLine(Phase2Line l)
                {
                    Emit("line2", new { patchId = patch.Id, line = Line2Dto(l, voice) });
                    if (ctxRate is { } r && !ctxWarned && l.Takes.OrderByDescending(t => t.CreatedUtc).FirstOrDefault() is { Settings: { TagsAsContext: true, BilledCharacters: { } billed } } t)
                    {
                        var words = System.Text.RegularExpressions.Regex.Replace(t.SpokenText, @"^\s*(?:\[[^\]]*\]\s*)+", "");
                        var tags = t.SpokenText.Length - words.Length;
                        double expected = Math.Ceiling((t.Settings.SentCharacters ?? words.Length) * r); // what was sent, pronunciation rules included
                        if (billed > expected + Math.Max(2, tags * r * 0.5))
                        {
                            ctxWarned = true;
                            App.Log($"Tags as context: \"{l.FinalLine}\" was billed {billed} credits; its words alone come to about {expected}.");
                            Emit("contextBilled", new { patchId = patch.Id, line = l.FinalLine, billed, expected });
                        }
                    }
                    return Task.CompletedTask;
                }
                if (patch.Kind == "vc")
                {
                    // Voice Changer on: lines with a source are converted; the rest (only when allowed) use text-to-speech.
                    var src = lines.Where(l => l.SourceWav != null).ToList();
                    var tts = lines.Where(l => l.SourceWav == null).ToList();
                    if (src.Count > 0) await svc.GenerateAsync(patch, voice, src, Tools(), progress, OnLine, ct, _gate, "sts");
                    if (tts.Count > 0) await svc.GenerateAsync(patch, voice, tts, Tools(), progress, OnLine, ct, _gate, voice.Engine);
                }
                else await svc.GenerateAsync(patch, voice, lines, Tools(), progress, OnLine, ct, _gate);
                NoteCharges(lines, started);
                Emit("jobDone", new { kind = "generate", patchId = patch.Id, ok = true });
            }
            catch (OperationCanceledException)
            {
                Emit("jobDone", new { kind = "generate", patchId = id, ok = false, message = "Cancelled." });
            }
            catch (Exception ex)
            {
                App.Log("Generate failed: " + ex);
                Emit("jobDone", new { kind = "generate", patchId = id, ok = false, message = FriendlyError.From(ex) });
            }
            finally
            {
                await LiveEnd();
                _jobCts = null;
            }
        });
        return true;
    }

    private object StartFuz(JsonElement p)
    {
        if (_jobCts != null) throw new InvalidOperationException("Another task is still running (see the bar at the top). Wait for it to finish, or press Cancel there.");
        var id = S(p, "id");
        var custom = S(p, "customFolder");
        var keepFix = B(p, "keepFix");
        var keepFiles = KeepFiles(p);
        var removeStale = B(p, "removeStale");
        var approved = p.TryGetProperty("stalePaths", out var sp) && sp.ValueKind == JsonValueKind.Array
            ? new HashSet<string>(Strings(p, "stalePaths"), StringComparer.OrdinalIgnoreCase) : null;
        _jobCts = NewJob();
        var ct = _jobCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                var patch = LoadPatch(id);
                var voice = LoadVoice(patch.VoicePackId);
                var svc = new Phase2Service(_lib, Runtime());
                List<string> files;
                await _gate.WaitAsync();
                int removed = 0;
                try
                {
                    files = string.IsNullOrWhiteSpace(custom) ? WriteFixAndTopics(patch, keepFix, keepFiles) : new List<string>();
                    if (removeStale && string.IsNullOrWhiteSpace(custom)) { svc.KeepFiles = SharedFolderFiles(patch, voice, PatchModNames(patch)); removed = svc.RemoveStaleExports(patch, voice, _lib.LoadMods(), null, approved); _lib.Save(patch); }
                }
                finally { _gate.Release(); }
                if (removed > 0) files.Insert(0, $"{removed} file(s) from earlier exports removed (lines no longer exported).");
                var progress = new DirectProgress<GenerationProgress>(g => Emit("progress", new { kind = "fuz", g.Done, g.Total, g.Failed, g.Current }));
                var rep = await svc.ExportFuzAsync(patch, voice, _lib.LoadMods(), Tools(), string.IsNullOrWhiteSpace(custom) ? null : custom, progress, ct, _gate);
                Emit("jobDone", new { kind = "fuz", patchId = id, ok = rep.Failed == 0, report = rep, files, reminders = Phase2Service.EndOfPhaseReminders(patch, voice, _lib.LoadMods()) });
            }
            catch (OperationCanceledException)
            {
                Emit("jobDone", new { kind = "fuz", patchId = id, ok = false, message = "Cancelled." });
            }
            catch (Exception ex)
            {
                App.Log("Fuz failed: " + ex);
                Emit("jobDone", new { kind = "fuz", patchId = id, ok = false, message = FriendlyError.From(ex) });
            }
            finally
            {
                _jobCts = null;
            }
        });
        return true;
    }

    /// <summary>Write each mod's DBVO Fix plugin (when needed) to the WAV+LIP folder and the mod's final folder.</summary>
    private object WritePatchFixPlugins(JsonElement p) => WriteFixAndTopics(LoadPatch(S(p, "id")), B(p, "keepFix"), KeepFiles(p));

    /// <summary>Fix plugins the user chose to leave as they are in this export (full paths).</summary>
    private static HashSet<string> KeepFiles(JsonElement p) =>
        (p.TryGetProperty("keepFiles", out var k) && k.ValueKind == JsonValueKind.Array ? Strings(p, "keepFiles") : new List<string>())
            .Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Before fix plugins are written: plugins whose earlier fix has another name (asked once, see ModPlugin.FixName), and files
    /// made by hand that change lines the new ones wouldn't. For a patch (id) or a mod and a folder (modId, folder).
    /// </summary>
    private object FixCheck(JsonElement p)
    {
        var patch = S(p, "id").Length > 0 ? LoadPatch(S(p, "id")) : null;
        var mods = patch != null ? PatchMods(patch) : new List<Mod> { LoadMod(S(p, "modId")) };
        var voice = patch != null ? LoadVoice(patch.VoicePackId) : null;
        var ask = new List<object>(); var lost = new List<object>();
        foreach (var m in mods)
        {
            var final = patch == null ? S(p, "folder") : string.IsNullOrWhiteSpace(patch.FinalRoot) ? "" : Core.Fomod.FomodService.ModContentFolder(patch, voice!, m);
            var look = new[] { patch?.FixFolder ?? "", patch?.WavLipFolder ?? "", final };
            foreach (var pl in m.Plugins.Where(x => x.NeedsFixPlugin))
            {
                if (pl.FixName == null && FixNames.Find(m, pl, look) is { Count: > 0 } c)
                    ask.Add(new { modId = m.Id, mod = m.Name, plugin = pl.FileName, studioName = pl.StudioFixFileName, candidates = c.Select(x => new { x.Name, x.Lines, modified = x.ModifiedUtc, x.Paths }).ToList() });
                // the DBVO Fix folder's copy is always replaced; the final folder's only with Overwrite on
                foreach (var f in new[] { patch?.FixFolder ?? "", patch is { OverwriteFix: false } ? "" : final }.Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
                    if (FixNames.Loss(pl, Path.Combine(f, pl.FixFileName)) is { } l) lost.Add(new { path = l.Path, plugin = pl.FileName, count = l.Texts.Count, texts = l.Texts.Take(12).ToList() });
            }
        }
        return new { ask, lost };
    }

    /// <summary>The mods of one patch, without reading the whole library.</summary>
    private List<Mod> PatchMods(DbvoPatch patch) => patch.ModIds.Distinct().Select(i => _lib.LoadMod(i)).OfType<Mod>().ToList();

    private object SetFixName(JsonElement p)
    {
        var mod = LoadMod(S(p, "modId"));
        var pl = mod.Plugins.First(x => x.FileName == S(p, "plugin"));
        var name = S(p, "name").Trim();
        if (FixNames.Problem(mod, pl, name) is { } bad) throw new InvalidOperationException(bad);
        pl.FixName = name;
        _lib.Save(mod);
        return ModDto(mod);
    }

    /// <summary>DBVO Fix plugins already in the patch's final folder(s) that an export would replace (Overwrite on), with their dates.</summary>
    private List<object> FixConflicts(DbvoPatch patch)
    {
        if (!patch.OverwriteFix || string.IsNullOrWhiteSpace(patch.FinalRoot)) return new();
        var voice = LoadVoice(patch.VoicePackId);
        return PatchMods(patch)
            .SelectMany(m => Phase1Service.ExistingFixPlugins(m, Core.Fomod.FomodService.ModContentFolder(patch, voice, m))).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(f => (object)new { path = f, modified = File.GetLastWriteTimeUtc(f) }).ToList();
    }

    /// <summary>
    /// Write each mod's DBVO Fix plugin (when needed) and topic file to the patch's WAV + LIP folder and its
    /// final mod folder. Runs automatically with "Copy WAV + LIP" and "Build .fuz".
    /// </summary>
    private List<string> WriteFixAndTopics(DbvoPatch patch, bool keepExistingFinalFix = false, ISet<string>? keepFiles = null)
    {
        var svc1 = new Phase1Service(_lib, Runtime());
        var voice = LoadVoice(patch.VoicePackId);
        if (string.IsNullOrWhiteSpace(patch.FixFolder) && string.IsNullOrWhiteSpace(patch.FinalRoot))
            throw new InvalidOperationException("Set this patch's DBVO Fix folder or final folder first (Folders & options).");
        var written = new List<string>();
        foreach (var mod in _lib.LoadMods().Where(m => patch.ModIds.Contains(m.Id)))
        {
            // The working copy (always replaced) goes to the DBVO Fix folder; the release copy into the mod's folder
            // inside the final folder. Both get the DBVO Fix plugin and the topic file.
            foreach (var pl in mod.Plugins)
            {
                if (!string.IsNullOrWhiteSpace(patch.FixFolder))
                    written.AddRange(svc1.WriteOutputs(mod, pl, new[] { patch.FixFolder }, patch.FixFolder, removeStaleFix: true, keepFiles: keepFiles));
                if (!string.IsNullOrWhiteSpace(patch.FinalRoot))
                {
                    var final = Core.Fomod.FomodService.ModContentFolder(patch, voice, mod);
                    if (!final.Equals(patch.FixFolder, StringComparison.OrdinalIgnoreCase))
                        // Overwrite off: plugins already there stay. On: replaced, unless you chose to keep them when asked.
                        written.AddRange(svc1.WriteOutputs(mod, pl, new[] { final }, final, keepExistingFinalFix || !patch.OverwriteFix, removeStaleFix: true, keepFiles: keepFiles));
                }
            }
        }
        return written;
    }

    /// <summary>A new DBVO Patch: folders filled in from the voice pack's templates ({mod} = mod name).</summary>
    private DbvoPatch CreatePatch(VoicePack voice, List<string> modIds, string name, List<string>? referenceIds, string kind = "tts", List<string>? sourceFolders = null)
    {
        var mods = _lib.LoadMods().Where(x => modIds.Contains(x.Id)).ToList();
        if (mods.Count == 0) throw new InvalidOperationException("Pick at least one mod.");
        string modName = mods.Count == 1 ? mods[0].Name : (string.IsNullOrWhiteSpace(name) ? string.Join(" + ", mods.Select(x => x.Name)) : name.Trim());
        var patch = new DbvoPatch
        {
            Name = string.IsNullOrWhiteSpace(name) ? modName : name.Trim(),
            VoicePackId = voice.Id,
            ModIds = modIds.ToList(),
            ReferenceIds = referenceIds ?? _settings.DefaultReferenceIds.ToList(),
            Kind = kind == "vc" ? "vc" : "tts",
            SourceFolders = sourceFolders ?? new List<string>(),
            // New ElevenLabs patches send leading [tags] as context (not counted against credits, no doubled words on short lines).
            TagsAsContext = _settings.LeadingTagsAsContext && kind != "vc" && voice.Engine == "elevenlabs",
            // The Overwrite switches you last set on a patch.
            OverwriteWavLip = _settings.NewPatchOverwriteWavLip,
            OverwriteFuz = _settings.NewPatchOverwriteFuz,
            OverwriteFix = _settings.NewPatchOverwriteFix,
        };
        string Expand(string t) => string.IsNullOrWhiteSpace(t) ? "" : Phase2Service.ExpandTemplate(t, modName, voice, patch);
        patch.WavLipFolder = Expand(voice.Destinations.WavLipFolder);
        patch.FinalRoot = Expand(voice.Destinations.FinalRoot);
        patch.FixFolder = Expand(voice.Destinations.FixFolder);
        patch.FuzTemplate = Phase2Service.NormalizeFuzTemplate(voice.Destinations.FuzTemplate, patch.FinalRoot, voice.Destinations.FinalRoot);
        _lib.Save(patch);
        lock (_patches) _patches[patch.Id] = patch;
        new Phase2Service(_lib, Runtime()).Sync(patch, voice, _lib.LoadMods());
        _settings.LastVoicePackId = voice.Id;
        _lib.Save(_settings);
        return patch;
    }

    private void EnsureCategory(string category)
    {
        if (string.IsNullOrWhiteSpace(category)) return;
        if (!_settings.Categories.Contains(category, StringComparer.OrdinalIgnoreCase))
        {
            _settings.Categories.Add(category.Trim());
            _lib.Save(_settings);
        }
    }

    private static string SafeFile(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();

    /// <summary>
    /// Point the app at another library folder. An empty (or new) folder gets a copy of the current library;
    /// a folder that already holds a library is used as is. The app restarts afterwards.
    /// </summary>
    private object ChangeLibrary(string target)
    {
        if (string.IsNullOrWhiteSpace(target)) throw new InvalidOperationException("Choose a folder.");
        if (_jobCts != null) throw new InvalidOperationException("Another task is still running (see the bar at the top). Press Cancel there first.");
        target = Path.GetFullPath(target);
        if (string.Equals(target.TrimEnd('\\'), _lib.Root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return new { changed = false };
        bool existingLibrary = File.Exists(Path.Combine(target, "settings.json"));
        if (!existingLibrary)
        {
            // A folder inside the library (or the library inside it) would be copied into itself without end.
            string Slash(string x) => x.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            if (Slash(target).StartsWith(Slash(_lib.Root), StringComparison.OrdinalIgnoreCase) || Slash(_lib.Root).StartsWith(Slash(target), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Choose a folder outside the current library: a folder inside it (or one that holds it) can't take a copy of it.");
            if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
                throw new InvalidOperationException("That folder is not empty and holds no library. Choose an empty folder or an existing DBVO Studio library.");
            CopyDirectory(_lib.Root, target);
        }
        var pointer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DBVOStudio", "library.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(pointer)!);
        File.WriteAllText(pointer, target);
        _owner.Dispatcher.BeginInvoke(() =>
        {
            var exe = Environment.ProcessPath;
            if (exe != null) Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
            Application.Current.Shutdown();
        });
        return new { changed = true, copied = !existingLibrary, path = target };
    }

    private static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), true);
    }

    private object Checks(string id)
    {
        var patch = LoadPatch(id);
        var voice = LoadVoice(patch.VoicePackId);
        var mods = _lib.LoadMods();
        var svc = new Phase2Service(_lib, Runtime());
        var root = svc.FinalRoot(patch, voice);
        var fuzFolders = string.IsNullOrWhiteSpace(root) ? new List<string>()
            : patch.ModIds.Select(mid => mods.FirstOrDefault(m => m.Id == mid)?.Name ?? "Mod")
                .Select(n => Path.Combine(root, Phase2Service.ExpandTemplate(Phase2Service.PackFolderTemplate(patch, voice), n, voice, patch))).ToList();
        var warnings = PathChecks.Check(patch.Lines.Where(l => !l.IsOmitted).Select(l => l.FinalLine), voice.Naming, svc.WavLipFolder(patch, voice), fuzFolders, svc.TakesFolder(patch));
        var unreviewed = mods.Where(m => patch.ModIds.Contains(m.Id))
            .SelectMany(m => m.Plugins.Select(pl => new { mod = m.Name, plugin = pl.FileName, count = Phase1Service.UnreviewedFlags(pl).Count }))
            .Where(x => x.count > 0).ToList();
        return new
        {
            pathWarnings = warnings,
            reminders = Phase2Service.EndOfPhaseReminders(patch, voice, mods),
            unreviewed,
            fuzOnly = svc.FindFuzOnly(patch, voice, mods).Count,
            fuzFolders,
            wavLipFolder = svc.WavLipFolder(patch, voice),
            finalRoot = root,
            tools = new
            {
                ffmpeg = File.Exists(_settings.FfmpegPath), faceFx = File.Exists(_settings.FaceFxWrapperPath),
                xwma = File.Exists(_settings.XwmaEncodePath), fonix = File.Exists(_settings.FonixDataPath),
                apiKey = !string.IsNullOrEmpty(Secrets.Unprotect(_settings.ElevenLabsApiKey)),
            },
        };
    }

    private async Task<object> AutoTag(JsonElement p)
    {
        var patch = LoadPatch(S(p, "id"));
        var voice = LoadVoice(patch.VoicePackId);
        var ids = Strings(p, "lineIds").ToHashSet();
        var rt = Runtime();
        using var tagger = new AutoTagger(rt.AiProvider.Endpoint, rt.AiProvider.ApiKey, rt.AiProvider.Model);
        var lines = patch.Lines.Where(l => ids.Contains(l.LineId)).ToList();
        // The text each suggestion was made from: a line edited while the AI worked gets no (outdated) suggestion.
        var asked = lines.ToDictionary(l => l.LineId, l => l.Spoken);
        var sem = new SemaphoreSlim(4);
        var results = await Task.WhenAll(lines.Select(async l =>
        {
            await sem.WaitAsync();
            try { return await tagger.TagAsync(l.LineId, l.Spoken, null, voice.Tags); }
            finally { sem.Release(); }
        }));
        await _gate.WaitAsync();
        try
        {
            // The patch as it is now, not as it was before the AI calls: everything changed meanwhile (edits, new takes) stays.
            patch = LoadPatch(patch.Id);
            foreach (var r in results.Where(r => r.Suggestion != null))
            {
                var l = patch.Lines.FirstOrDefault(x => x.LineId == r.LineId);
                if (l != null && asked.TryGetValue(r.LineId, out var was) && l.Spoken == was && r.Suggestion != l.Spoken) l.TagSuggestion = r.Suggestion;
            }
            _lib.Save(patch);
        }
        finally { _gate.Release(); }
        return new { results, patch = PatchDto(patch) };
    }

    // ------------------------------------------------------------------ json helpers

    private static string S(JsonElement p, string name, string fallback = "") =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : fallback;

    /// <summary>true / false, or null (back to the default).</summary>
    private static bool? NB(JsonElement p, string name) =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var v) ? v.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null;

    private static bool B(JsonElement p, string name) =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static List<string> Strings(JsonElement p, string name) =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
            : new List<string>();

    private static List<string> Paths(JsonElement p, string name) => Strings(p, name).Where(File.Exists).ToList();
}
