using DbvoStudio.Core.Text;
using DbvoStudio.Core.Audio;
using DbvoStudio.Core.ElevenLabs;
using DbvoStudio.Core.Engines;
using DbvoStudio.Core.Naming;
using DbvoStudio.Core.Plugins;
using DbvoStudio.Core.Rules;
using DbvoStudio.Core.Tools;
using DbvoStudio.Core.Topics;

namespace DbvoStudio.Core.Projects;

public sealed class SyncReport
{
    public int Total { get; set; }
    public int Added { get; set; }
    public int Removed { get; set; }
    /// <summary>Removed lines whose takes are kept (hidden) in case the line comes back.</summary>
    public int Parked { get; set; }
    /// <summary>Lines whose in-game text changed and kept their takes.</summary>
    public int Carried { get; set; }
    public int Omitted { get; set; }
    public int Stale { get; set; }
    /// <summary>Lines that got a take from WAV + LIP files already in the patch's WAV + LIP folder.</summary>
    public int Adopted { get; set; }
    /// <summary>Lines without a take that have a .fuz in the final folder (can be imported).</summary>
    public int FuzOnly { get; set; }
}

public sealed record GenerationProgress(int Done, int Total, int Failed, string? Current, string? Message);

public sealed class ExportReport
{
    public int Written { get; set; }
    public int Skipped { get; set; }
    public int Failed { get; set; }
    /// <summary>.fuz files taken unchanged from an imported pack (no second encode).</summary>
    public int Reused { get; set; }
    /// <summary>.fuz files taken from the encode cache (same audio and LIP as an earlier build).</summary>
    public int Cached { get; set; }
    public List<string> Errors { get; } = new();
}

/// <summary>Phase 2: build the line list for a DBVO Patch, generate takes, and export WAV + LIP and .fuz.</summary>
public sealed partial class Phase2Service
{
    private readonly Library _lib;
    private readonly AppSettings _settings;

    public Phase2Service(Library lib, AppSettings settings)
    {
        _lib = lib;
        _settings = settings;
    }

    public string TakesFolder(DbvoPatch p) => Path.Combine(_lib.PatchFolder(p.Id), "takes");

    /// <summary>The patch's own WAV + LIP folder (filled from the voice pack template when the patch was made).</summary>
    public string WavLipFolder(DbvoPatch p, VoicePack v) => p.WavLipFolder;

    /// <summary>The patch's final mod folder: receives the DBVO Fix plugin; .fuz files go below it.</summary>
    public string FinalRoot(DbvoPatch p, VoicePack v) => p.FinalRoot;

    /// <summary>Sub-folder for .fuz files under the final folder, e.g. Sound\DBVO\{packId}.</summary>
    public string FuzTemplate(DbvoPatch p, VoicePack v) => ResolveFuzTemplate(p, v);

    /// <summary>The folder a pack's .fuz files go in (as a template): the .fuz sub-folder, or its DBReV form for DBReV packs.</summary>
    public static string PackFolderTemplate(DbvoPatch p, VoicePack v) =>
        v.Naming == NamingMode.Dbrev ? DbrevTemplate(ResolveFuzTemplate(p, v)) : ResolveFuzTemplate(p, v);

    public const string DefaultFuzTemplate = @"Sound\DBVO\{packId}";

    /// <summary>The patch's .fuz sub-folder (or the voice pack's), made valid: see <see cref="NormalizeFuzTemplate"/>.</summary>
    public static string ResolveFuzTemplate(DbvoPatch p, VoicePack v) =>
        NormalizeFuzTemplate(!string.IsNullOrWhiteSpace(p.FuzTemplate) ? p.FuzTemplate : v.Destinations.FuzTemplate, p.FinalRoot, v.Destinations.FinalRoot);

    /// <summary>
    /// A .fuz sub-folder is relative to the final folder and ends in DBVO's own Sound\DBVO\&lt;voice pack ID&gt; folder.
    /// Empty becomes Sound\DBVO\{packId}; a full path that starts with the final folder loses that part
    /// (otherwise the final folder was doubled, or the Sound\DBVO part was missing); a folder without a
    /// Sound\ part gets \Sound\DBVO\{packId} added ("Vamp - {mod}" → "Vamp - {mod}\Sound\DBVO\{packId}").
    /// </summary>
    public static string NormalizeFuzTemplate(string? template, params string?[] finalRoots)
    {
        var t = (template ?? "").Trim().Replace('/', '\\');
        // Only a drive (C:\…) or network path (\\server\…) is a full path. On Windows Path.IsPathRooted is also true for
        // "\Sound\DBVO\Vampira", which people type meaning "inside the final folder"; that one stays relative.
        if ((t.Length > 1 && t[1] == ':') || t.StartsWith("\\\\", StringComparison.Ordinal))
        {
            string? root = finalRoots.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r!.Trim().Replace('/', '\\').TrimEnd('\\'))
                .FirstOrDefault(r => t.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase) || t.Equals(r, StringComparison.OrdinalIgnoreCase));
            t = root != null ? t[root.Length..] : "";
        }
        t = t.Trim('\\', ' ');
        if (t.Length == 0) return DefaultFuzTemplate;
        var parts = t.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (!parts.Any(x => x.Equals("Sound", StringComparison.OrdinalIgnoreCase))) t += "\\" + DefaultFuzTemplate;
        return t;
    }

    /// <summary>Expand a folder template: {mod}, {packId}, {voicePack}, {patch}.</summary>
    public static string ExpandTemplate(string template, string modName, VoicePack v, DbvoPatch p) =>
        template.Replace("{mod}", Safe(modName), StringComparison.OrdinalIgnoreCase)
            .Replace("{packId}", Safe(v.PackId), StringComparison.OrdinalIgnoreCase)
            .Replace("{voicePack}", Safe(v.Name), StringComparison.OrdinalIgnoreCase)
            .Replace("{patch}", Safe(p.Name), StringComparison.OrdinalIgnoreCase);

    private static string Safe(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();

    /// <summary>Keys of every line in the given reference sets, by naming mode.</summary>
    public Dictionary<string, string> ReferenceKeys(IEnumerable<string> referenceIds, NamingMode mode)
    {
        var keys = new Dictionary<string, string>();
        foreach (var id in referenceIds)
        {
            var r = _settings.References.FirstOrDefault(x => x.Id == id);
            if (r == null || !File.Exists(r.StoredFile)) continue;
            foreach (var line in TopicFile.Read(r.StoredFile))
                keys.TryAdd(LineNaming.Key(line, mode), r.Name);
        }
        return keys;
    }

    /// <summary>
    /// Rebuild the patch's lines from its mods' Phase 1 results. Existing lines keep their spoken text,
    /// takes and status (matched by naming key). Lines found in active reference sets are marked omitted.
    /// </summary>
    public SyncReport Sync(DbvoPatch patch, VoicePack voice, IReadOnlyList<Mod> mods)
    {
        var report = new SyncReport();
        // DBReV finds a line by plugin and FormID, never by its text, so another pack's file for the same text can't stand in.
        var refKeys = voice.Naming == NamingMode.Dbrev ? new Dictionary<string, string>() : ReferenceKeys(patch.ReferenceIds, voice.Naming);
        // Parked lines (left Phase 1 earlier, with takes) come back with their takes when the line returns.
        var old = patch.Lines.Concat(patch.Parked).GroupBy(l => l.Key).ToDictionary(g => g.Key, g => g.First());
        var result = new Dictionary<string, Phase2Line>();

        foreach (var mod in mods.Where(m => patch.ModIds.Contains(m.Id)))
        {
            foreach (var plugin in mod.Plugins)
            {
                foreach (var l in plugin.Lines.OrderBy(x => x.Order))
                {
                    foreach (var final in l.TopicLines())
                    {
                        var key = LineNaming.Key(final, voice.Naming);
                        if (!result.TryGetValue(key, out var line))
                        {
                            if (old.TryGetValue(key, out var prev))
                            {
                                line = prev;
                                line.FinalLine = final;
                                line.Sources.Clear();
                            }
                            else
                            {
                                line = new Phase2Line
                                {
                                    Key = key,
                                    LineId = NewId.FromKey(key),
                                    FinalLine = final,
                                    Spoken = SpokenText.DefaultFor(final),
                                };
                                report.Added++;
                            }
                            line.OriginalLine = l.Variants.Contains(final) ? final : l.Original;
                            result[key] = line;
                        }
                        line.Sources.Add(new LineSource { ModId = mod.Id, Plugin = plugin.FileName, FormId = l.FormId, Field = l.Field });
                    }
                }
            }
        }

        report.Carried = CarryTakes(old, result);
        if (report.Carried > 0) report.Added -= report.Carried;

        foreach (var line in result.Values)
        {
            line.OmittedBy = refKeys.TryGetValue(line.Key, out var name) ? name : null;
            if (line.IsOmitted) report.Omitted++;
            if (line.Status == Phase2Status.Omitted && !line.IsOmitted) line.Status = line.Takes.Count > 0 ? Phase2Status.Generated : Phase2Status.Pending;
            if (line.IsOmitted && line.Takes.Count == 0) line.Status = Phase2Status.Omitted;
            if (line.SelectedTake != null && line.SelectedTake.SpokenText != line.Spoken && line.Status == Phase2Status.Generated)
            {
                line.Status = Phase2Status.Stale;
                report.Stale++;
            }
        }
        report.Removed = patch.Lines.Count(l => !result.ContainsKey(l.Key));
        // Lines that left Phase 1 keep their takes out of sight: toggling a line off in Phase 1 (or editing it and
        // changing it back) must not lose them.
        patch.Parked = old.Values.Where(l => !result.ContainsKey(l.Key) && HasWork(l)).ToList();
        foreach (var l in patch.Parked) l.Sources.Clear();
        report.Parked = patch.Lines.Count(l => !result.ContainsKey(l.Key) && l.Takes.Count > 0);
        patch.Lines = result.Values.ToList();
        report.Total = patch.Lines.Count;
        if (patch.Kind == "vc") MatchSources(patch);
        report.Adopted = AdoptExisting(patch, voice);
        report.FuzOnly = FindFuzOnly(patch, voice, mods).Count;
        _lib.Save(patch);
        return report;
    }

    /// <summary>
    /// A record whose in-game text changed (a mod update, or texts read again from the game's own strings) keeps its takes:
    /// the line with the new text takes over the old line (takes, spoken text with its tags, review state) when they come from
    /// the same record and nothing else uses the old text. When only the spelling or capitals changed ("moulded" → "molded")
    /// the take in use still counts as current; other changes show as Edited since take.
    /// </summary>
    private static int CarryTakes(Dictionary<string, Phase2Line> old, Dictionary<string, Phase2Line> result)
    {
        var bySource = new Dictionary<(string, string, uint, LineField), List<Phase2Line>>();
        foreach (var o in old.Values.Where(o => HasWork(o) && !result.ContainsKey(o.Key)))
            foreach (var src in o.Sources)
            {
                var k = (src.ModId, src.Plugin.ToLowerInvariant(), src.FormId, src.Field);
                if (!bySource.TryGetValue(k, out var list)) bySource[k] = list = new();
                if (!list.Contains(o)) list.Add(o);
            }
        if (bySource.Count == 0) return 0;
        var claimed = new HashSet<string>();
        int n = 0;
        foreach (var key in result.Keys.ToList())
        {
            var line = result[key];
            if (old.ContainsKey(key) || line.Takes.Count > 0) continue;
            Phase2Line? from = null;
            foreach (var src in line.Sources)
                if (bySource.TryGetValue((src.ModId, src.Plugin.ToLowerInvariant(), src.FormId, src.Field), out var c) && c.Count == 1 && claimed.Add(c[0].Key)) { from = c[0]; break; }
            if (from == null) continue;
            var oldFinal = from.FinalLine;
            var oldSpoken = from.Spoken;
            from.Key = key;
            from.FinalLine = line.FinalLine;
            from.OriginalLine = line.OriginalLine;
            from.Sources = line.Sources;
            // Your tags go on the new text; words you changed yourself are kept, and the line is marked to check.
            bool keptAsWritten = false;
            var oldDefault = SpokenText.DefaultFor(oldFinal);
            if (oldSpoken == oldDefault) from.Spoken = line.Spoken;
            else if (oldSpoken.Contains(oldFinal, StringComparison.Ordinal)) from.Spoken = oldSpoken.Replace(oldFinal, line.FinalLine, StringComparison.Ordinal);
            else if (oldDefault.Length > 0 && oldSpoken.Contains(oldDefault, StringComparison.Ordinal)) from.Spoken = oldSpoken.Replace(oldDefault, SpokenText.DefaultFor(line.FinalLine), StringComparison.Ordinal);
            // Tags in front and the line's own words with ?/! read as a full stop (the tag rule): the tags go on the new words the
            // same way, [Curious]/[Forceful] following the new line's ?/!.
            else if (FormulaTags(oldSpoken, oldDefault) is { } tags && WithTagFormula(tags, SpokenText.DefaultFor(line.FinalLine)) is { } re) from.Spoken = re;
            else { from.Spoken = oldSpoken; keptAsWritten = true; }
            from.SpokenEdited = from.Spoken != SpokenText.DefaultFor(from.FinalLine);
            if (keptAsWritten && !SoundsSame(oldFinal, line.FinalLine)) from.TextChanged = true;
            from.TagSuggestion = null;
            if (from.SelectedTake is { } t && t.SpokenText == oldSpoken && SoundsSame(oldFinal, line.FinalLine)) t.SpokenText = from.Spoken;
            from.RefreshStale();
            result[key] = from;
            n++;
        }
        // Text that differs only in spaces (an iteration whose double space was squeezed before 12.4.12, now written out as
        // the topic text has it): the same words, so its takes carry over too, when exactly one old line matches.
        static string Squeeze(string s) => System.Text.RegularExpressions.Regex.Replace(s.Trim(), @"\s+", " ");
        var bySpaces = old.Values.Where(o => HasWork(o) && !result.ContainsKey(o.Key) && !claimed.Contains(o.Key))
            .GroupBy(o => Squeeze(o.FinalLine), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        foreach (var key in result.Keys.ToList())
        {
            var line = result[key];
            if (old.ContainsKey(key) || line.Takes.Count > 0) continue;
            if (!bySpaces.TryGetValue(Squeeze(line.FinalLine), out var c) || c.Count != 1 || !claimed.Add(c[0].Key)) continue;
            var from = c[0];
            from.Key = key;
            from.FinalLine = line.FinalLine;
            from.OriginalLine = line.OriginalLine;
            from.Sources = line.Sources;
            from.RefreshStale(); // the spoken text and takes are unchanged, so the take in use stays current
            result[key] = from;
            n++;
        }
        return n;
    }

    /// <summary>
    /// The tags in front of a spoken text made by the tag rule: tags, then the in-game words with each ?/! read as a full stop.
    /// The [Curious]/[Forceful] the rule added for the old line's ?/! are left out (the new line gets its own). Null when the
    /// spoken text is anything else (words you changed yourself).
    /// </summary>
    public static List<string>? FormulaTags(string spoken, string oldDefault)
    {
        var m = System.Text.RegularExpressions.Regex.Match(spoken, @"^\s*((?:\[[^\]]*\]\s*)+)");
        if (!m.Success) return null;
        var rest = spoken[m.Length..].Trim();
        if (rest.Length == 0 || rest != System.Text.RegularExpressions.Regex.Replace(oldDefault.Trim(), @"[?!]+", ".")) return null;
        var tags = System.Text.RegularExpressions.Regex.Matches(m.Groups[1].Value, @"\[[^\]]*\]").Select(x => x.Value).ToList();
        if (oldDefault.Contains('?')) tags.RemoveAll(t => t.Equals("[Curious]", StringComparison.OrdinalIgnoreCase));
        if (oldDefault.Contains('!')) tags.RemoveAll(t => t.Equals("[Forceful]", StringComparison.OrdinalIgnoreCase));
        return tags;
    }

    /// <summary>The tag rule on a new in-game line: the tags, [Curious] for a ?, [Forceful] for a !, then the words with ?/! as a full stop.</summary>
    public static string? WithTagFormula(List<string> tags, string newDefault)
    {
        newDefault = newDefault.Trim();
        if (newDefault.Length == 0 || newDefault.StartsWith('[')) return null; // a voiced stage direction is a tag of its own
        var t = new List<string>(tags);
        if (newDefault.Contains('?')) t.Add("[Curious]");
        if (newDefault.Contains('!')) t.Add("[Forceful]");
        var words = System.Text.RegularExpressions.Regex.Replace(newDefault, @"[?!]+", ".");
        return t.Count == 0 ? words : string.Join(" ", t) + " " + words;
    }

    /// <summary>Anything of yours on a line that a sync must not drop: takes, your spoken text or tags, Exclude, the omit override, a flag.</summary>
    private static bool HasWork(Phase2Line l) => l.Takes.Count > 0 || l.SpokenEdited || l.Excluded || l.OverrideOmit || l.Marked;

    /// <summary>The same words read aloud: case, punctuation and British/American spelling ignored (honour/honor, travelling/traveling, apologise/apologize, centre/center, moulded/molded).</summary>
    public static bool SoundsSame(string a, string b)
    {
        static string[] Words(string s) => System.Text.RegularExpressions.Regex.Matches(SpokenText.StripTags(s).ToLowerInvariant(), "[a-z0-9]+").Select(m => Canon(m.Value)).ToArray();
        static string Canon(string w)
        {
            w = w switch { "ok" => "okay", "artefact" => "artifact", "artefacts" => "artifacts", "grey" => "gray", "jewellery" => "jewelry", _ => w };
            w = w.Replace("ould", "old").Replace("our", "or").Replace("is", "iz").Replace("ys", "yz").Replace("ll", "l").Replace("ogue", "og");
            w = System.Text.RegularExpressions.Regex.Replace(w, "([^aeiou])re$", "$1er");
            return System.Text.RegularExpressions.Regex.Replace(w, "nce$", "nse");
        }
        return Words(a).SequenceEqual(Words(b));
    }

    /// <summary>
    /// Names a line's files may have: for a DBReV pack &lt;plugin&gt;\dbrev_line_&lt;FormID&gt; per source first; then the
    /// voice pack's DBVO naming, then the other one.
    /// </summary>
    private IEnumerable<string> Stems(Phase2Line l, VoicePack v, ISet<string>? shared = null)
    {
        if (v.Naming == NamingMode.Dbrev)
        {
            // A FormID several lines of the patch share (text variants of one record) is left out: its base file
            // belongs to one of them only, and its numbered files depend on the kept takes, so a guess would give a line
            // another line's audio.
            foreach (var name in DbrevBases(l))
                if (shared == null || !shared.Contains(name)) yield return name;
        }
        var naming = v.Naming == NamingMode.Dbrev ? NamingMode.Dbvo2Hash : v.Naming;
        yield return LineNaming.Stem(l.FinalLine, naming);
        yield return LineNaming.Stem(l.FinalLine, naming == NamingMode.Legacy ? NamingMode.Dbvo2Hash : NamingMode.Legacy);
    }
    private IReadOnlyList<Mod>? _mods;

    /// <summary>A line's DBReV base names, &lt;plugin&gt;\dbrev_line_&lt;FormID&gt;, one per source plugin.</summary>
    private IEnumerable<string> DbrevBases(Phase2Line l)
    {
        var mods = _mods ??= _lib.LoadMods();
        foreach (var src in l.Sources.Where(x => !string.IsNullOrWhiteSpace(x.Plugin)))
        {
            var pl = mods.FirstOrDefault(m => m.Id == src.ModId)?.Plugins.FirstOrDefault(x => string.Equals(x.FileName, src.Plugin, StringComparison.OrdinalIgnoreCase));
            yield return Path.Combine(src.Plugin, LineNaming.DbrevName(LineNaming.DbrevFormId(src.FormId, pl != null && IsLight(pl), pl?.Masters.Count ?? 0), 0));
        }
    }

    /// <summary>DBReV base names that more than one line of the patch has.</summary>
    private HashSet<string>? SharedDbrevBases(DbvoPatch patch, VoicePack v)
    {
        if (v.Naming != NamingMode.Dbrev) return null;
        return patch.Lines.SelectMany(l => DbrevBases(l).Distinct(StringComparer.OrdinalIgnoreCase)).GroupBy(x => x, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>A file's lookup names: its stem, and for a DBReV file also &lt;plugin folder&gt;\dbrev_line_….</summary>
    private static void AddFileKeys(Dictionary<string, string> into, string file)
    {
        var stem = Path.GetFileNameWithoutExtension(file);
        into.TryAdd(stem, file);
        if (stem.StartsWith("dbrev_line_", StringComparison.OrdinalIgnoreCase))
            into.TryAdd(Path.Combine(Path.GetFileName(Path.GetDirectoryName(file)) ?? "", stem), file);
    }

    /// <summary>
    /// Lines without a take whose WAV (and LIP) already exist in the patch's WAV + LIP folder get that pair as
    /// take #1, so earlier work counts and can be played, exported and built into .fuz. The files are hardlinked
    /// into the take folder (copied across drives). Returns how many lines were adopted.
    /// </summary>
    public int AdoptExisting(DbvoPatch patch, VoicePack voice)
    {
        if (string.IsNullOrWhiteSpace(patch.WavLipFolder) || !Directory.Exists(patch.WavLipFolder)) return 0;
        var wavs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.EnumerateFiles(patch.WavLipFolder, "*.wav", SearchOption.AllDirectories)) AddFileKeys(wavs, f);
        if (wavs.Count == 0) return 0;
        int n = 0;
        var shared = SharedDbrevBases(patch, voice);
        foreach (var line in patch.Lines.Where(l => l.Takes.Count == 0 && !l.NoAdopt))
        {
            string? wav = null;
            foreach (var stem in Stems(line, voice, shared)) if (wavs.TryGetValue(stem, out wav)) break;
            if (wav == null) continue;
            var lip = Path.ChangeExtension(wav, ".lip");
            if (!File.Exists(lip)) continue; // a WAV without its LIP is not a finished line
            var adopted = AddExistingTake(patch, voice, line, wav, lip, "existing");
            Remember(patch, adopted, wav, lip); // these files are this take's export, so a later edit or new take replaces them
            n++;
        }
        return n;
    }

    /// <summary>
    /// After the WAV + LIP folder changed: every line with a WAV + LIP pair in the new folder gets it. A line without takes
    /// adopts it as take #1; a line with takes gets it as a new take, in use, unless one of its takes already has the same
    /// audio. Earlier takes are kept. Returns (adopted, added).
    /// </summary>
    public (int Adopted, int Added) ReloadWavLipFolder(DbvoPatch patch, VoicePack voice)
    {
        if (string.IsNullOrWhiteSpace(patch.WavLipFolder) || !Directory.Exists(patch.WavLipFolder)) return (0, 0);
        var wavs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.EnumerateFiles(patch.WavLipFolder, "*.wav", SearchOption.AllDirectories)) AddFileKeys(wavs, f);
        if (wavs.Count == 0) return (0, 0);
        var root = _lib.PatchFolder(patch.Id);
        int adopted = 0, added = 0;
        var shared = SharedDbrevBases(patch, voice);
        foreach (var line in patch.Lines)
        {
            string? wav = null;
            foreach (var stem in Stems(line, voice, shared)) if (wavs.TryGetValue(stem, out wav)) break;
            if (wav == null) continue;
            var lip = Path.ChangeExtension(wav, ".lip");
            if (!File.Exists(lip)) continue;
            if (line.Takes.Count > 0 && line.Takes.Any(t => SameAudio(Path.Combine(root, t.WavPath), wav))) continue;
            bool had = line.Takes.Count > 0;
            var took = AddExistingTake(patch, voice, line, wav, lip, "existing", label: "imported WAV + LIP (" + Path.GetFileName(patch.WavLipFolder.TrimEnd('\\', '/')) + ")");
            Remember(patch, took, wav, lip);
            line.NoAdopt = false;
            line.RefreshStale();
            if (had) added++; else adopted++;
        }
        return (adopted, added);
    }

    private static bool SameAudio(string a, string b)
    {
        try
        {
            var fa = new FileInfo(a); var fb = new FileInfo(b);
            if (!fa.Exists || !fb.Exists || fa.Length != fb.Length) return false;
            return File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));
        }
        catch { return false; }
    }

    private Take AddExistingTake(DbvoPatch patch, VoicePack voice, Phase2Line line, string wav, string lip, string source, string? originalFuz = null, string? label = null, string? root = null, string? stemOverride = null)
    {
        var stem = stemOverride ?? LineNaming.Stem(line.FinalLine, voice.Naming);
        var folder = root ?? _lib.PatchFolder(patch.Id);
        var take = new Take
        {
            Slot = line.Takes.Count == 0 ? 1 : line.Takes.Max(t => t.Slot) + 1,
            SpokenText = line.Spoken,
            DurationSeconds = WavSeconds(wav),
            Settings = new TakeSettings { Engine = source, ModelId = label ?? (source == "fuz" ? "imported from .fuz" : "imported WAV + LIP") },
        };
        var rel = Path.Combine("takes", line.LineId, take.Slot.ToString("00"));
        take.WavPath = Path.Combine(rel, stem + ".wav");
        take.LipPath = Path.Combine(rel, stem + ".lip");
        if (source == "existing" && TrimImported(wav, Path.Combine(folder, take.WavPath), voice)) take.DurationSeconds = WavSeconds(Path.Combine(folder, take.WavPath));
        else FileLinks.LinkOrCopy(wav, Path.Combine(folder, take.WavPath), true);
        FileLinks.LinkOrCopy(lip, Path.Combine(folder, take.LipPath), true);
        if (originalFuz != null && File.Exists(originalFuz))
        {
            take.OriginalFuz = Path.Combine(rel, stem + ".fuz");
            FileLinks.LinkOrCopy(originalFuz, Path.Combine(folder, take.OriginalFuz), true);
        }
        line.Takes.Add(take);
        line.SelectedTakeId = take.Id;
        line.Status = Phase2Status.Generated;
        line.LastError = null;
        return take;
    }

    /// <summary>
    /// An imported WAV (an earlier pack, or files found in the WAV + LIP folder) gets the voice pack's tail trim and fade,
    /// as generated takes do, so the noise some engines leave at the very end goes. A WAV that already ends in a fade to
    /// silence (made by DBVO Studio, or trimmed before) is left as it is, so nothing is trimmed twice. The source file is
    /// never changed: the trimmed copy is written to <paramref name="dest"/>. False: nothing written (link the original).
    /// </summary>
    public static bool TrimImported(string wav, string dest, VoicePack voice)
    {
        if (voice.TrimTailMs <= 0 && voice.FadeOutMs <= 0) return false;
        try
        {
            var w = WavFile.Read(wav);
            int ch = Math.Max(1, w.Channels), frames = w.Samples.Length / ch;
            if (frames < w.SampleRate / 10) return false; // under 0.1 s: leave it
            // already faded: DBVO Studio's fade ends on an exactly silent sample (raw engine output practically never does)
            bool lastSilent = true;
            for (int c = 0; c < ch; c++) if (w.Samples[(frames - 1) * ch + c] != 0) lastSilent = false;
            if (lastSilent) return false;
            w.TrimTailAndFade(voice.TrimTailMs, voice.FadeOutMs);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            if (File.Exists(dest)) File.Delete(dest);
            w.Write(dest);
            return true;
        }
        catch { return false; }
    }

    /// <summary>A finished WAV + LIP made outside generation (a microphone recording, converted or not) becomes a new take.</summary>
    public Take AddRecordedTake(DbvoPatch patch, VoicePack voice, Phase2Line line, string wav, string lip, bool converted, string? root = null, string? stem = null)
    {
        var t = AddExistingTake(patch, voice, line, wav, lip, converted ? "microphone+vc" : "microphone",
            label: converted ? "microphone, converted with the Voice Changer" : "microphone recording", root: root, stemOverride: stem);
        t.SpokenText = line.Spoken;
        return t;
    }

    /// <summary>Lines without a take that have a .fuz (in either naming) in the patch's .fuz folders.</summary>
    public List<(Phase2Line Line, string Fuz)> FindFuzOnly(DbvoPatch patch, VoicePack voice, IReadOnlyList<Mod> mods)
    {
        var list = new List<(Phase2Line, string)>();
        var root = FinalRoot(patch, voice);
        if (string.IsNullOrWhiteSpace(root)) return list;
        var folders = patch.ModIds.Select(id => mods.FirstOrDefault(m => m.Id == id)?.Name ?? "Mod")
            .Select(n => Path.Combine(root, ExpandTemplate(PackFolderTemplate(patch, voice), n, voice, patch))).Where(Directory.Exists).Distinct().ToList();
        if (folders.Count == 0) return list;
        var fuz = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in folders)
            foreach (var f in Directory.EnumerateFiles(d, "*.fuz", voice.Naming == NamingMode.Dbrev ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)) AddFileKeys(fuz, f);
        var shared = SharedDbrevBases(patch, voice);
        foreach (var line in patch.Lines.Where(l => l.Takes.Count == 0 && !l.IsOmitted && !l.NoAdopt))
            foreach (var stem in Stems(line, voice, shared))
                if (fuz.TryGetValue(stem, out var f)) { list.Add((line, f)); break; }
        return list;
    }

    /// <summary>Turn .fuz files from the final folder back into WAV + LIP takes (ffmpeg decodes the xWMA).</summary>
    public async Task<int> ImportFuzAsync(DbvoPatch patch, VoicePack voice, IReadOnlyList<Mod> mods, ExternalTools tools,
        IProgress<GenerationProgress>? progress, CancellationToken ct, SemaphoreSlim? stateGate = null)
    {
        var todo = FindFuzOnly(patch, voice, mods);
        var workRoot = Path.Combine(Path.GetTempPath(), "dbvo");
        Directory.CreateDirectory(workRoot);
        int done = 0, ok = 0, failed = 0;
        var gate = stateGate ?? new SemaphoreSlim(1, 1);
        foreach (var (line, fuzPath) in todo)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var work = new WorkFolder(workRoot);
                var (lipBytes, xwm) = FuzFile.Split(await File.ReadAllBytesAsync(fuzPath, ct));
                var x = work.File("a.xwm");
                await File.WriteAllBytesAsync(x, xwm, ct);
                var wav = work.File("a.wav");
                await tools.ToWavAsync(x, wav, 44100, false, 0, ct);
                var lip = work.File("a.lip");
                await File.WriteAllBytesAsync(lip, lipBytes, ct);
                await gate.WaitAsync(ct);
                try { if (line.Takes.Count == 0) { var ft = AddExistingTake(patch, voice, line, wav, lip, "fuz", fuzPath); Remember(patch, ft, fuzPath); ok++; } }
                finally { gate.Release(); }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { failed++; line.LastError = "Could not import the .fuz: " + FriendlyError.From(ex); }
            progress?.Report(new GenerationProgress(++done, todo.Count, failed, line.FinalLine, null));
        }
        await gate.WaitAsync(CancellationToken.None);
        try { _lib.Save(patch); } finally { gate.Release(); }
        return ok;
    }

    /// <summary>Lines eligible for generation: not omitted, and (unless <paramref name="regenerate"/>) without a usable take.</summary>
    /// <summary>
    /// The lines a generation would make. regenerate: every line (or every listed one). Otherwise "missing" (no take at all)
    /// or, with edited, the lines that have takes but whose spoken text changed since (failed lines are left out: they have their own choice).
    /// </summary>
    public static List<Phase2Line> Eligible(DbvoPatch patch, bool regenerate, IEnumerable<string>? onlyLineIds = null, bool edited = false)
    {
        var only = onlyLineIds?.ToHashSet();
        return patch.Lines.Where(l => !l.IsOmitted)
            .Where(l => !l.Excluded)
            .Where(l => patch.Kind != "vc" || l.SourceWav != null || patch.TtsForMissing)
            .Where(l => only == null || only.Contains(l.LineId))
            .Where(l => regenerate || only != null || (edited ? l.IsTextEdited : l.IsMissing))
            .ToList();
    }

    /// <summary>
    /// The global DBVO dictionary plus the voice pack's own; for the same word the voice pack wins.
    /// Longer words come first, so "Alduin's" is handled before "Alduin".
    /// </summary>
    public static List<Pronunciation> MergePronunciations(IEnumerable<Pronunciation> global, IEnumerable<Pronunciation> voice)
    {
        var map = new Dictionary<string, Pronunciation>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in global.Where(p => !string.IsNullOrWhiteSpace(p.Word))) map[p.Word.Trim()] = p;
        foreach (var p in voice.Where(p => !string.IsNullOrWhiteSpace(p.Word))) map[p.Word.Trim()] = p;
        return map.Values.OrderByDescending(p => p.Word.Trim().Length).ToList();
    }

    /// <summary>Apply the pronunciation dictionary (local layer) to the spoken text before sending.</summary>
    /// <summary>The characters ElevenLabs bills for these lines: the text actually sent, with the pronunciation rules applied.</summary>
    public static int SentCharacters(IEnumerable<Phase2Line> lines, IReadOnlyList<Pronunciation> pronunciations, string modelId, bool leadingTagsAsContext = false) =>
        lines.Sum(l =>
        {
            var t = ApplyPronunciations(l.Spoken, pronunciations, modelId);
            if (leadingTagsAsContext && !modelId.Contains("v3", StringComparison.OrdinalIgnoreCase))
            {
                var m = System.Text.RegularExpressions.Regex.Match(t, @"^\s*((?:\[[^\]]*\]\s*)+)");
                if (m.Success && t.Length > m.Length) t = t[m.Length..]; // sent as context, not counted
            }
            return t.Length;
        });

    public static string ApplyPronunciations(string text, IEnumerable<Pronunciation> entries, string modelId)
    {
        var t = text;
        foreach (var e in entries.Where(e => !string.IsNullOrWhiteSpace(e.Word)))
        {
            string replacement = e.Kind == "phoneme"
                ? (ModelCapabilities.SupportsPhonemeRules(modelId) ? "/" + e.Replacement.Trim('/') + "/" : e.Word)
                : e.Replacement;
            var pattern = System.Text.RegularExpressions.Regex.Escape(e.Word);
            if (e.WholeWord) pattern = @"(?<![\p{L}\p{N}_])" + pattern + @"(?![\p{L}\p{N}_])";
            var opts = e.CaseSensitive ? System.Text.RegularExpressions.RegexOptions.None : System.Text.RegularExpressions.RegexOptions.IgnoreCase;
            t = System.Text.RegularExpressions.Regex.Replace(t, pattern, replacement.Replace("$", "$$"), opts);
        }
        return t;
    }

    /// <summary>Audio for one line from the voice pack's engine, before conversion.</summary>
    private sealed record EngineAudio(byte[] Audio, string Format, TakeSettings Settings);

    /// <summary>
    /// Generate one take for each line: engine (ElevenLabs, VoxCPM, OmniVoice, or ElevenLabs speech-to-speech for
    /// Voice Changer patches) -> WAV (44.1 kHz mono 16-bit) -> trim 15 ms + fade 10 ms -> LIP from the trimmed WAV
    /// with tags removed. Tools only see short work-folder paths; finished files are saved as
    /// takes\&lt;lineId&gt;\NN\&lt;stem&gt;.wav/.lip and the new take is selected.
    /// </summary>
    /// <param name="stateGate">Lock shared with any other code that edits or saves the same patch object.</param>
    public async Task GenerateAsync(DbvoPatch patch, VoicePack voice, IReadOnlyList<Phase2Line> lines, ExternalTools tools,
        IProgress<GenerationProgress>? progress = null, Func<Phase2Line, Task>? onLineDone = null, CancellationToken ct = default,
        SemaphoreSlim? stateGate = null, string? engineOverride = null, string? folder = null, Action? save = null,
        bool makeLip = true, Func<Phase2Line, string>? takeFolder = null, Func<Phase2Line, (string? Previous, string? Next)>? context = null,
        Func<Phase2Line, Variants.VariantSpec?>? variant = null)
    {
        // variant (the Variants view only): the take's own text, stability, speed and seed; it is kept (★) or left to
        // listen to, and the take in use stays as it was. Without it, generation is exactly as before.
        string root = folder ?? _lib.PatchFolder(patch.Id);
        bool vc = patch.Kind == "vc";
        string engine = engineOverride ?? (vc ? "sts" : voice.Engine);
        var es = voice.Eleven.Clone();
        var sts = voice.Sts;
        var pronunciations = MergePronunciations(_settings.Pronunciations, voice.Pronunciations);
        ElevenLabsClient? client = null;
        LocalEngineClient? local = null;
        CloudTtsClient? cloud = null;
        int concurrency;
        if (TtsEngines.IsCloud(engine))
        {
            _settings.EngineKeys.TryGetValue(engine, out var ek);
            cloud = new CloudTtsClient(engine, ek);
            var (vid, _) = voice.CurrentVoice(false);
            if (string.IsNullOrWhiteSpace(vid)) throw new InvalidOperationException($"Enter a {TtsEngines.Name(engine)} voice for this voice pack (Phase 2 toolbar).");
            if (string.IsNullOrWhiteSpace(ek) && !(engine == "openai" && TtsEngines.IsLocalAddress(voice.OpenAi.BaseUrl)))
                throw new InvalidOperationException($"{TtsEngines.Name(engine)} needs your API key, and none is saved. Add it in Global Settings → General & tools → Voice engines.");
            concurrency = engine switch { "fish" => voice.Fish.Concurrency, "inworld" => voice.Inworld.Concurrency, "cartesia" => voice.Cartesia.Concurrency, "minimax" => voice.MiniMax.Concurrency, _ => voice.OpenAi.Concurrency };
        }
        else
        switch (engine)
        {
            case "sts":
                if (string.IsNullOrWhiteSpace(_settings.ElevenLabsApiKey)) throw new InvalidOperationException("ElevenLabs needs your API key, and none is saved. Add it in Global Settings → General & tools → ElevenLabs.");
                if (string.IsNullOrWhiteSpace(sts.VoiceId)) throw new InvalidOperationException("Pick the target voice for the Voice Changer.");
                client = new ElevenLabsClient(_settings.ElevenLabsApiKey);
                concurrency = sts.Concurrency;
                break;
            case LocalEngineClient.VoxCpm:
                local = new LocalEngineClient(_settings.LocalEngines.VoxCpmAddress);
                if (string.IsNullOrWhiteSpace(voice.VoxCpm.Voice)) throw new InvalidOperationException("Pick a VoxCPM reference voice for this voice pack.");
                concurrency = voice.VoxCpm.Concurrency;
                break;
            case LocalEngineClient.OmniVoice:
                local = new LocalEngineClient(_settings.LocalEngines.OmniVoiceAddress);
                if (string.IsNullOrWhiteSpace(voice.OmniVoice.Voice)) throw new InvalidOperationException("Pick an OmniVoice reference voice for this voice pack.");
                concurrency = voice.OmniVoice.Concurrency;
                break;
            default:
                if (string.IsNullOrWhiteSpace(_settings.ElevenLabsApiKey)) throw new InvalidOperationException("ElevenLabs needs your API key, and none is saved. Add it in Global Settings → General & tools → ElevenLabs.");
                if (string.IsNullOrWhiteSpace(es.VoiceId)) throw new InvalidOperationException("Pick a voice for this voice pack.");
                client = new ElevenLabsClient(_settings.ElevenLabsApiKey);
                concurrency = es.Concurrency;
                break;
        }
        using var _c = client;
        using var _l = local;
        using var _cl = cloud;
        var limiter = new AdaptiveLimiter(Math.Max(1, concurrency));
        var workRoot = Path.Combine(Path.GetTempPath(), "dbvo");
        Directory.CreateDirectory(workRoot);
        int done = 0, failed = 0, total = lines.Count;
        var saveLock = stateGate ?? new SemaphoreSlim(1, 1);
        var convertGate = new SemaphoreSlim(Math.Max(2, Environment.ProcessorCount / 2));

        async Task<EngineAudio> Synthesize(Phase2Line line, string spoken, Variants.VariantSpec? spec, CancellationToken c)
        {
            switch (engine)
            {
                case "sts":
                {
                    if (line.SourceWav == null || !File.Exists(line.SourceWav)) throw new InvalidOperationException("No source WAV or .fuz found for this line in the source folders.");
                    var bytes = line.SourceWav.EndsWith(".fuz", StringComparison.OrdinalIgnoreCase)
                        ? await FuzToWavAsync(line.SourceWav, tools, workRoot, c)
                        : await File.ReadAllBytesAsync(line.SourceWav, c);
                    var vs = ModelCapabilities.Build(sts.ModelId, sts.Stability, sts.Similarity, sts.Style, sts.SpeakerBoost, 1.0);
                    if (vs != null) vs.Speed = null;
                    var audio = await limiter.RunAsync(x => client!.SpeechToSpeechAsync(sts.VoiceId, sts.ModelId, bytes, "source.wav", vs, sts.Seed, sts.RemoveBackgroundNoise, sts.OutputFormat, x),
                        ex => ex is ElevenLabsException { Retryable: true }, ct: c);
                    return new EngineAudio(audio, sts.OutputFormat, new TakeSettings
                    {
                        Engine = "elevenlabs-sts", VoiceId = sts.VoiceId, ModelId = sts.ModelId, Stability = sts.Stability, Similarity = sts.Similarity,
                        Style = sts.Style, SpeakerBoost = sts.SpeakerBoost, Speed = 1, Seed = sts.Seed, OutputFormat = sts.OutputFormat,
                    });
                }
                case LocalEngineClient.VoxCpm:
                {
                    var text = ApplyPronunciations(SpokenText.StripTags(spoken), pronunciations, "local");
                    var audio = await limiter.RunAsync(x => local!.VoxCpmAsync(text, voice.VoxCpm, x), ex => ex is HttpRequestException, ct: c);
                    return new EngineAudio(audio, "wav", new TakeSettings { Engine = "voxcpm", VoiceId = voice.VoxCpm.Voice, ModelId = "voxcpm", Stability = voice.VoxCpm.CfgValue, OutputFormat = "wav" });
                }
                case "fish": case "inworld": case "cartesia": case "minimax": case "openai":
                {
                    var (et, emotion, instr) = TtsEngines.EngineText(engine, ApplyPronunciations(spoken, pronunciations, "local"),
                        engine == "minimax" ? voice.MiniMax.Model : "", engine == "cartesia" ? voice.Cartesia.Emotion : engine == "minimax" ? voice.MiniMax.Emotion : "",
                        engine == "openai" ? voice.OpenAi.Instructions : "");
                    var got = await limiter.RunAsync(x => cloud!.SpeakAsync(et, emotion, instr, voice, x), ex => ex is CloudTtsException { Retryable: true }, ct: c);
                    var (vid, _) = voice.CurrentVoice(false);
                    return new EngineAudio(got.Pcm44100, "pcm_44100", new TakeSettings
                    {
                        Engine = engine, VoiceId = vid, OutputFormat = "pcm_44100",
                        ModelId = engine switch { "fish" => voice.Fish.Model, "inworld" => voice.Inworld.ModelId, "cartesia" => voice.Cartesia.ModelId, "minimax" => voice.MiniMax.Model, _ => voice.OpenAi.Model },
                        Speed = engine switch { "fish" => voice.Fish.Speed, "inworld" => voice.Inworld.SpeakingRate, "cartesia" => voice.Cartesia.Speed, "minimax" => voice.MiniMax.Speed, _ => voice.OpenAi.Speed },
                        Style = 0, BilledCharacters = got.BilledCharacters, SentCharacters = et.Length,
                        Emotion = emotion ?? instr,
                    });
                }
                case LocalEngineClient.OmniVoice:
                {
                    // OmniVoice performs [laughter] and [sigh]; other tags would be read out, so they are left out
                    var text = ApplyPronunciations(TtsEngines.EngineText("omnivoice", spoken).Text, pronunciations, "local");
                    var audio = await limiter.RunAsync(x => local!.OmniVoiceAsync(text, voice.OmniVoice, x), ex => ex is HttpRequestException, ct: c);
                    return new EngineAudio(audio, "wav", new TakeSettings { Engine = "omnivoice", VoiceId = voice.OmniVoice.Voice, ModelId = voice.OmniVoice.Model, Speed = voice.OmniVoice.Speed, OutputFormat = "wav" });
                }
                default:
                {
                    var text = ApplyPronunciations(spoken, pronunciations, es.ModelId);
                    // Experiment: the [tags] at the start go in previous_text (context, not billed) instead of the text.
                    string? tagContext = null;
                    if ((spec?.TagsAsContext ?? patch.TagsAsContext) && !es.ModelId.Contains("v3", StringComparison.OrdinalIgnoreCase))
                    {
                        var m = System.Text.RegularExpressions.Regex.Match(text, @"^\s*((?:\[[^\]]*\]\s*)+)");
                        if (m.Success && text.Length > m.Length) { tagContext = m.Groups[1].Value.Trim(); text = text[m.Length..]; }
                    }
                    double stability = spec?.Stability ?? es.Stability, speed = spec?.Speed ?? es.Speed;
                    long? seed = spec != null ? spec.Seed : es.Seed;
                    var req = new TtsRequest
                    {
                        VoiceId = es.VoiceId,
                        ModelId = es.ModelId,
                        Text = text,
                        OutputFormat = es.OutputFormat,
                        Seed = seed,
                        LanguageCode = string.IsNullOrWhiteSpace(es.LanguageCode) ? null : es.LanguageCode,
                        ApplyTextNormalization = es.TextNormalization == "auto" ? null : es.TextNormalization,
                        VoiceSettings = ModelCapabilities.Build(es.ModelId, stability, es.Similarity, es.Style, es.SpeakerBoost, speed),
                        PronunciationDictionaries = es.PronunciationDictionaryIds.Count == 0 ? null
                            : es.PronunciationDictionaryIds.Take(3).Select(id => new PronunciationLocator { DictionaryId = id }).ToList(),
                    };
                    if (context != null && !es.ModelId.Contains("v3", StringComparison.OrdinalIgnoreCase))
                    {
                        // Request stitching: the neighbouring text keeps the voice's flow across parts (not available on eleven_v3).
                        var (prevText, nextText) = context(line);
                        req.PreviousText = string.IsNullOrWhiteSpace(prevText) ? null : ApplyPronunciations(prevText, pronunciations, es.ModelId);
                        req.NextText = string.IsNullOrWhiteSpace(nextText) ? null : ApplyPronunciations(nextText, pronunciations, es.ModelId);
                    }
                    if (tagContext != null) req.PreviousText = string.IsNullOrWhiteSpace(req.PreviousText) ? tagContext : req.PreviousText + " " + tagContext;
                    var audio = await limiter.RunAsync(x => client!.TextToSpeechAsync(req, x), ex => ex is ElevenLabsException { Retryable: true }, ct: c);
                    return new EngineAudio(audio, es.OutputFormat, new TakeSettings
                    {
                        Engine = "elevenlabs", VoiceId = es.VoiceId, ModelId = es.ModelId, Stability = req.VoiceSettings?.Stability ?? 0,
                        Similarity = es.Similarity, Style = es.Style, SpeakerBoost = es.SpeakerBoost, Speed = speed, Seed = seed, OutputFormat = es.OutputFormat,
                        BilledCharacters = req.BilledCharacters, SentCharacters = req.Text.Length, TagsAsContext = tagContext != null,
                    });
                }
            }
        }

        async Task One(Phase2Line line)
        {
            ct.ThrowIfCancellationRequested();
            line.Status = Phase2Status.Generating;
            line.LastError = null;
            Take? newTake = null;
            // The text as it is now: an edit made while this line generates must leave the new take marked as changed.
            var spec = variant?.Invoke(line);
            var spoken = spec?.Spoken ?? line.Spoken;
            try
            {
                var got = await Synthesize(line, spoken, spec, ct);
                // The audio is paid for now: a Stop pressed from here on still lets it become a take (a few seconds).
                var post = CancellationToken.None;
                await convertGate.WaitAsync(post);
                try
                {
                    using var work = new WorkFolder(workRoot);
                    var wav = work.File("a.wav");
                    if (got.Format.StartsWith("pcm_", StringComparison.OrdinalIgnoreCase))
                    {
                        int rate = int.Parse(got.Format.Split('_')[1]);
                        var raw = work.File("raw.wav");
                        ExternalTools.PcmToWav(got.Audio, rate, raw);
                        await tools.ToWavAsync(raw, wav, 44100, voice.Loudnorm, voice.GainDb, post);
                    }
                    else
                    {
                        var src = work.File(got.Format == "wav" ? "src.wav" : "a.mp3");
                        await File.WriteAllBytesAsync(src, got.Audio, post);
                        await tools.ToWavAsync(src, wav, 44100, voice.Loudnorm, voice.GainDb, post);
                    }

                    var w = WavFile.Read(wav);
                    w.TrimTailAndFade(voice.TrimTailMs, voice.FadeOutMs);
                    w.Write(wav);

                    var lip = work.File("a.lip");
                    if (makeLip) await tools.MakeLipAsync(wav, work.File("r.wav"), lip, SpokenText.StripTags(spoken), post);

                    var take = new Take
                    {
                        Slot = line.Takes.Count == 0 ? 1 : line.Takes.ToList().Max(t => t.Slot) + 1,
                        SpokenText = spoken,
                        DurationSeconds = w.DurationSeconds,
                        Settings = got.Settings,
                    };
                    var stem = line.FileStem ?? LineNaming.Stem(line.FinalLine, voice.Naming);
                    var rel = Path.Combine(takeFolder?.Invoke(line) ?? Path.Combine("takes", line.LineId), take.Slot.ToString("00"));
                    var dir = Path.Combine(root, rel);
                    Directory.CreateDirectory(dir);
                    take.WavPath = Path.Combine(rel, stem + ".wav");
                    take.LipPath = makeLip ? Path.Combine(rel, stem + ".lip") : "";
                    File.Copy(wav, Path.Combine(root, take.WavPath), true);
                    if (makeLip) File.Copy(lip, Path.Combine(root, take.LipPath), true);
                    newTake = take;
                }
                finally { convertGate.Release(); }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                line.Status = line.Takes.Count > 0 ? Phase2Status.Generated : Phase2Status.Pending;
                line.RefreshStale(); // a line whose take says older words stays Stale
                throw;
            }
            catch (Exception ex)
            {
                line.Status = Phase2Status.Failed;
                line.LastError = FriendlyError.From(ex);
                Interlocked.Increment(ref failed);
            }
            finally
            {
                // The line's effect (reverb, filter, voice) and Soften peaks (the line's, else the voice pack's) go on the new take too.
                // Noise-reduced pauses likewise: the line's, else the voice pack's. All three keep the dry original, so each can be taken off.
                var soften = line.Soften.Length > 0 ? line.Soften : voice.SoftenPeaks ?? "";
                bool noise = line.NoiseReduced || voice.NoiseReducedPauses;
                if (newTake != null && (line.Effect.Length > 0 || PeakSoftener.IsMode(soften) || noise))
                {
                    try { await TakeEffects.RenderAsync(root, newTake, line.Effect, soften, null, tools, CancellationToken.None, noise); }
                    catch (Exception ex) { line.LastError = "The take was made, but its post-processing couldn't be added: " + FriendlyError.From(ex); }
                }
                int d = Interlocked.Increment(ref done);
                progress?.Report(new GenerationProgress(d, total, failed, line.FinalLine, line.LastError));
                await saveLock.WaitAsync(CancellationToken.None);
                try
                {
                    // An edit to this line made during the generation (the app applies those at once) never interleaves with this.
                    lock (line)
                    {
                    if (newTake != null && spec != null)
                    {
                        // A variant: starred (or left to listen to); the take in use stays, unless the line had none.
                        newTake.Kept = spec.Keep;
                        newTake.VariantPending = !spec.Keep;
                        bool first = line.SelectedTake == null;
                        line.Takes.Add(newTake);
                        if (first) line.SelectedTakeId = newTake.Id;
                        if (line.Status is Phase2Status.Generating or Phase2Status.Pending or Phase2Status.Failed)
                            line.Status = line.SelectedTake != null ? Phase2Status.Generated : Phase2Status.Pending;
                        line.RefreshStale();
                    }
                    else if (newTake != null)
                    {
                        line.Takes.Add(newTake);
                        line.SelectedTakeId = newTake.Id;
                        line.Status = Phase2Status.Generated;
                        line.RefreshStale();
                    }
                    else if (spec != null && line.Status == Phase2Status.Failed && line.SelectedTake != null)
                    {
                        // A failed variant leaves the line's own take as it was; the error is reported, not stuck on the line.
                        line.Status = Phase2Status.Generated;
                        line.LastError = null;
                        line.RefreshStale();
                    }
                    }
                    if (save != null) save(); else _lib.Save(patch);
                    if (onLineDone != null) await onLineDone(line);
                }
                finally { saveLock.Release(); }
            }
        }

        // Network concurrency is enforced by the limiter; convertGate only bounds the CPU-bound conversion stage.
        await Task.WhenAll(lines.Select(One));
    }

    /// <summary>
    /// Voice Changer: find each line's source WAV in the source folders (with sub-folders). Files are matched by
    /// both naming modes, so a Legacy source pack works for a DBVO 2.0 target and the other way round.
    /// Returns how many lines have a source.
    /// </summary>
    public static int MatchSources(DbvoPatch patch)
    {
        var index = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // WAV first; a .fuz (as in a released voice pack) is used when there is no WAV of that name.
        foreach (var pattern in new[] { "*.wav", "*.fuz" })
            foreach (var folder in patch.SourceFolders.Where(Directory.Exists))
                foreach (var f in Directory.EnumerateFiles(folder, pattern, SearchOption.AllDirectories))
                    index.TryAdd(Path.GetFileNameWithoutExtension(f), f);
        int found = 0;
        foreach (var line in patch.Lines)
        {
            line.SourceWav = index.TryGetValue(LineNaming.Stem(line.FinalLine, NamingMode.Legacy), out var a) ? a
                : index.TryGetValue(LineNaming.Stem(line.FinalLine, NamingMode.Dbvo2Hash), out var b) ? b : null;
            if (line.SourceWav != null) found++;
        }
        return found;
    }

    /// <summary>Decode a .fuz's xWMA audio to WAV bytes (for Voice Changer sources and previews).</summary>
    public static async Task<byte[]> FuzToWavAsync(string fuzPath, ExternalTools tools, string workRoot, CancellationToken ct)
    {
        Directory.CreateDirectory(workRoot);
        using var work = new WorkFolder(workRoot);
        var (_, xwm) = FuzFile.Split(await File.ReadAllBytesAsync(fuzPath, ct));
        var x = work.File("s.xwm");
        await File.WriteAllBytesAsync(x, xwm, ct);
        var wav = work.File("s.wav");
        await tools.ToWavAsync(x, wav, 44100, false, 0, ct);
        return await File.ReadAllBytesAsync(wav, ct);
    }

    /// <summary>Delete every take except the one in use (for the given lines, or all). Returns how many were removed.</summary>
    public int PurgeUnusedTakes(DbvoPatch patch, IEnumerable<string>? lineIds = null)
    {
        var only = lineIds?.ToHashSet();
        int n = 0;
        foreach (var line in patch.Lines.Where(l => only == null || only.Contains(l.LineId)))
        {
            foreach (var t in line.Takes.Where(t => t.Id != line.SelectedTakeId && !t.Kept && !t.VariantPending).ToList()) // Creative variants not heard yet stay
            {
                var dir = Path.GetDirectoryName(Path.Combine(_lib.PatchFolder(patch.Id), t.WavPath));
                try { if (dir != null && Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
                line.Takes.Remove(t);
                n++;
            }
        }
        _lib.Save(patch);
        return n;
    }

    /// <summary>
    /// Deletes the takes (and their files) of every omitted line, keeping takes marked ★. Lines left without a take are
    /// not filled again from the WAV + LIP folder.
    /// </summary>
    public int DeleteOmittedTakes(DbvoPatch patch)
    {
        var root = _lib.PatchFolder(patch.Id);
        int n = 0;
        foreach (var line in patch.Lines.Where(l => l.IsOmitted))
        {
            foreach (var t in line.Takes.Where(t => !t.Kept).ToList())
            {
                var dir = Path.GetDirectoryName(Path.Combine(root, t.WavPath));
                try { if (dir != null && Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
                try { var dry = Path.Combine(root, "dry", t.Id + ".wav"); if (File.Exists(dry)) File.Delete(dry); } catch { }
                line.Takes.Remove(t);
                n++;
            }
            if (line.Takes.Count == 0) { line.SelectedTakeId = null; line.Status = Phase2Status.Omitted; line.NoAdopt = true; }
            else
            {
                if (!line.Takes.Any(t => t.Id == line.SelectedTakeId)) line.SelectedTakeId = line.Takes.Last().Id;
                line.RefreshStale();
            }
        }
        _lib.Save(patch);
        return n;
    }

    /// <summary>Seconds of audio in a WAV file, from its header (0 if unreadable).</summary>
    public static double WavSeconds(string path)
    {
        if (path.EndsWith(".fuz", StringComparison.OrdinalIgnoreCase))
        {
            // xWMA: estimate from size at the 48 kbps Yakitori/2.7.0 bitrate
            try { return Math.Max(0, new FileInfo(path).Length - 2000) / 6000.0; } catch { return 0; }
        }
        try
        {
            using var fs = File.OpenRead(path);
            using var br = new BinaryReader(fs);
            if (new string(br.ReadChars(4)) != "RIFF") return 0;
            br.ReadInt32();
            if (new string(br.ReadChars(4)) != "WAVE") return 0;
            int byteRate = 0;
            while (fs.Position + 8 <= fs.Length)
            {
                var id = new string(br.ReadChars(4));
                int size = br.ReadInt32();
                if (id == "fmt ")
                {
                    var fmt = br.ReadBytes(size);
                    byteRate = BitConverter.ToInt32(fmt, 8);
                }
                else if (id == "data") return byteRate > 0 ? (double)size / byteRate : 0;
                else fs.Seek(size + (size & 1), SeekOrigin.Current);
            }
        }
        catch { }
        return 0;
    }

    /// <summary>Copy (hardlink) each selected take into the WAV + LIP folder. Existing files are skipped unless overwrite is on.</summary>
    /// <summary>
    /// The takes to export for a line and their file names. Legacy names: the selected take. DBVO 2.0 names: every
    /// kept take (variants, as in DBVO Voice Pack Maker 2.7.0); with two or more they go to &lt;name&gt;\0, &lt;name&gt;\1 …;
    /// without kept takes, the selected one.
    /// </summary>
    public static List<(Take Take, string Stem)> ExportTakes(Phase2Line line, NamingMode naming)
    {
        var stem = line.FileStem ?? LineNaming.Stem(line.FinalLine, naming);
        var kept = line.Takes.Where(t => t.Kept).ToList();
        if (naming == NamingMode.Legacy || kept.Count == 0)
        {
            var t = line.SelectedTake ?? kept.LastOrDefault();
            return t == null ? new() : new() { (t, stem) };
        }
        if (kept.Count == 1) return new() { (kept[0], stem) };
        return kept.Select((t, i) => (t, Path.Combine(stem, i.ToString()))).ToList();
    }

    // ------------------------------------------------------------------ DBReV (Dragonborn ReVoiced) packs

    /// <summary>
    /// Every DBReV file an export writes, per line: one per source of the line (plugin + FormID), as
    /// &lt;plugin&gt;\dbrev_line_&lt;FormID&gt; without extension, with the mod each source belongs to. A line's selected take is
    /// the line itself; its other kept (★) takes become variations (1), (2)… which DBReV picks from at random. Lines that
    /// share a FormID (a line's text variants in Phase 1) add their takes as further variations of that FormID, up to 20.
    /// Format and FormID rules confirmed by DBReV's author: the load-order byte is stripped, an ESL plugin's own records
    /// keep 3 digits, and a record a mod overrides from a master goes in the overriding plugin's own folder.
    /// </summary>
    public static Dictionary<Phase2Line, List<(Take Take, string ModName, string Rel)>> DbrevPlan(IEnumerable<Phase2Line> lines, IReadOnlyList<Mod> mods)
    {
        var plan = new Dictionary<Phase2Line, List<(Take, string, string)>>();
        var next = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); // next variation number per plugin\FormID
        foreach (var line in lines)
        {
            var list = new List<(Take, string, string)>();
            plan[line] = list;
            var kept = line.Takes.Where(t => t.Kept).ToList();
            var main = line.SelectedTake ?? kept.LastOrDefault();
            if (main == null) continue;
            var takes = new List<Take> { main };
            takes.AddRange(kept.Where(t => t != main));
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // a source listed twice gives one file, not two
            foreach (var src in line.Sources)
            {
                var mod = mods.FirstOrDefault(m => m.Id == src.ModId);
                var plugin = mod?.Plugins.FirstOrDefault(pl => string.Equals(pl.FileName, src.Plugin, StringComparison.OrdinalIgnoreCase));
                if (plugin is { IsTopicFile: true } || string.IsNullOrWhiteSpace(src.Plugin)) continue; // a topic .txt has no FormIDs
                var id = LineNaming.DbrevFormId(src.FormId, plugin != null && IsLight(plugin), plugin?.Masters.Count ?? 0);
                var key = (mod?.Name ?? "Mod") + "|" + src.Plugin + "|" + id;
                if (!seen.Add(key)) continue;
                next.TryGetValue(key, out int n);
                foreach (var t in takes)
                {
                    if (n >= 20) break; // DBReV: up to 20 versions of a line
                    list.Add((t, mod?.Name ?? "Mod", Path.Combine(SafeName(src.Plugin), LineNaming.DbrevName(id, n))));
                    n++;
                }
                next[key] = n;
            }
        }
        return plan;
    }

    /// <summary>plugin\dbrev_line_00000D63(2) → plugin\dbrev_line_00000D63: which FormID a file belongs to, whatever its version.</summary>
    private static string DbrevBase(string rel) => System.Text.RegularExpressions.Regex.Replace(rel, @"\(\d+\)$", "");

    private static string SafeName(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    /// <summary>Whether a plugin is ESL-flagged; read from its stored copy for plugins imported before this was recorded.</summary>
    public static bool IsLight(ModPlugin p)
    {
        if (p.Light is { } known) return known;
        bool light = p.FileName.EndsWith(".esl", StringComparison.OrdinalIgnoreCase);
        try
        {
            if (!light && File.Exists(p.StoredFile))
            {
                using var fs = File.OpenRead(p.StoredFile);
                var h = new byte[12];
                if (fs.Read(h, 0, 12) == 12 && h[0] == 'T' && h[1] == 'E' && h[2] == 'S' && h[3] == '4')
                    light = (BitConverter.ToUInt32(h, 8) & PluginFile.HeaderFlagLight) != 0;
            }
        }
        catch { }
        p.Light = light;
        return light;
    }

    /// <summary>The .fuz folder of a DBReV pack: the part of the template above Sound\, then Sound\DBReV\{packId}.</summary>
    /// <summary>Where the folder named Sound starts in a path (a whole folder name, not "My Sound\"); -1 if none.</summary>
    public static int SoundFolderAt(string path)
    {
        var m = System.Text.RegularExpressions.Regex.Match(path, @"(?<=^|[\\/])Sound[\\/]", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success ? m.Index : -1;
    }

    public static string DbrevTemplate(string template)
    {
        var t = template.Replace('/', '\\');
        int i = SoundFolderAt(t);
        var prefix = i < 0 ? "" : t[..i];
        return prefix + @"Sound\DBReV\{packId}";
    }

    /// <summary>
    /// Every .fuz an export writes for a line, grouped by take (one encode per take): DBVO names in each source mod's
    /// folder, or DBReV names per source. customFolder: everything below that one folder instead.
    /// </summary>
    public List<(Take Take, List<string> Targets)> FuzTargets(Phase2Line line, VoicePack voice, DbvoPatch patch, IReadOnlyList<Mod> mods, string root,
        string? customFolder = null, Dictionary<Phase2Line, List<(Take Take, string ModName, string Rel)>>? plan = null)
    {
        var template = FuzTemplate(patch, voice);
        if (voice.Naming == NamingMode.Dbrev)
        {
            var tpl = DbrevTemplate(template);
            var mine = plan != null && plan.TryGetValue(line, out var l) ? l : DbrevPlan(new[] { line }, mods)[line];
            return mine.GroupBy(x => x.Take)
                .Select(g => (g.Key, g.Select(x => Path.Combine(customFolder ?? Path.Combine(root, ExpandTemplate(tpl, x.ModName, voice, patch)), x.Rel + ".fuz"))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList())).ToList();
        }
        var folders = customFolder != null ? new List<string> { customFolder }
            : line.Sources.Select(s => mods.FirstOrDefault(m => m.Id == s.ModId)?.Name ?? "Mod").Distinct()
                .Select(name => Path.Combine(root, ExpandTemplate(template, name, voice, patch))).ToList();
        return ExportTakes(line, voice.Naming).Select(x => (x.Take, folders.Select(f => Path.Combine(f, x.Stem + ".fuz")).ToList())).ToList();
    }

    /// <summary>Every WAV + LIP pair an export writes for a line, as (take, path without extension).</summary>
    public static List<(Take Take, string Path)> WavLipTargets(Phase2Line line, VoicePack voice, IReadOnlyList<Mod> mods, string folder,
        Dictionary<Phase2Line, List<(Take Take, string ModName, string Rel)>>? plan = null) =>
        voice.Naming == NamingMode.Dbrev
            ? (plan != null && plan.TryGetValue(line, out var l) ? l : DbrevPlan(new[] { line }, mods)[line]).Select(x => (x.Take, Path.Combine(folder, x.Rel))).Distinct().ToList()
            : ExportTakes(line, voice.Naming).Select(x => (x.Take, Path.Combine(folder, x.Stem))).ToList();

    private static string ExportKey(string path) => Path.GetFullPath(path);

    /// <summary>Files already in the patch's own export folders that a take was adopted from: recorded as that take's export.</summary>
    private static void Remember(DbvoPatch patch, Take t, params string[] files)
    {
        if (patch.Exported.Comparer != StringComparer.OrdinalIgnoreCase)
            patch.Exported = new Dictionary<string, string>(patch.Exported, StringComparer.OrdinalIgnoreCase);
        foreach (var f in files) patch.Exported[ExportKey(f)] = ExportStamp(t);
    }

    /// <summary>Lines an export writes: not omitted or excluded, and approved when the patch exports approved lines only.</summary>
    public static IEnumerable<Phase2Line> ExportLines(DbvoPatch patch) =>
        patch.Lines.Where(l => !l.IsOmitted && !l.Excluded && (!patch.ExportApprovedOnly || l.Approved));

    /// <summary>The export map, compared without case like Windows paths (a loaded map has no comparer).</summary>
    private static void ExportMap(DbvoPatch patch)
    {
        if (patch.Exported.Comparer != StringComparer.OrdinalIgnoreCase)
            patch.Exported = new Dictionary<string, string>(patch.Exported, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Write a target unless it holds this take already, or it is someone else's file and overwriting is off.</summary>
    /// <summary>
    /// What an export remembers about a take: its id, plus its post-processing and edit count when it has any, so a take
    /// whose audio changed since (Post-processing, Edit take → Save over) is written again. Plain takes keep the bare id.
    /// </summary>
    public static string ExportStamp(Take t) =>
        t.Effect.Length == 0 && t.Soften.Length == 0 && !t.NoiseReduced && t.Rev == 0 ? t.Id : $"{t.Id}:{t.Effect}:{t.Soften}:{(t.NoiseReduced ? 1 : 0)}:{t.Rev}";

    /// <summary>
    /// Overwrite on: every file is written, whatever is there. Off: a missing file is written, a file this patch wrote is
    /// rebuilt when its line has another take, and any other file already there is left alone.
    /// </summary>
    private static bool ShouldWrite(DbvoPatch patch, string target, Take take, bool overwrite)
    {
        if (overwrite || !File.Exists(target)) return true;
        if (patch.Exported.TryGetValue(ExportKey(target), out var tid)) return tid != ExportStamp(take);
        return overwrite;
    }

    /// <summary>The files a full export would write now: WAV + LIP folder and each mod's .fuz folder.</summary>
    public HashSet<string> PlannedExports(DbvoPatch patch, VoicePack voice, IReadOnlyList<Mod> mods)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var wl = WavLipFolder(patch, voice);
        var root = FinalRoot(patch, voice);
        var template = FuzTemplate(patch, voice);
        var plan = voice.Naming == NamingMode.Dbrev ? DbrevPlan(ExportLines(patch), mods) : null;
        foreach (var line in ExportLines(patch))
        {
            if (!string.IsNullOrWhiteSpace(wl))
                foreach (var (_, path) in WavLipTargets(line, voice, mods, wl, plan)) { set.Add(ExportKey(path + ".wav")); set.Add(ExportKey(path + ".lip")); }
            if (!string.IsNullOrWhiteSpace(root))
                foreach (var (_, targets) in FuzTargets(line, voice, patch, mods, root, null, plan))
                    foreach (var t in targets) set.Add(ExportKey(t));
        }
        return set;
    }

    /// <summary>Files another patch exported to the same folders: never removed as this patch's stale files.</summary>
    public ISet<string>? KeepFiles { get; set; }

    /// <summary>The folders a patch exports to (WAV + LIP folder, and each mod's .fuz folder), as full paths.</summary>
    public static HashSet<string> ExportFolders(DbvoPatch patch, VoicePack voice, IEnumerable<string> modNames)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static string Norm(string f) { try { return Path.GetFullPath(f).TrimEnd('\\', '/'); } catch { return f; } }
        if (!string.IsNullOrWhiteSpace(patch.WavLipFolder)) set.Add(Norm(patch.WavLipFolder));
        if (!string.IsNullOrWhiteSpace(patch.FinalRoot))
        {
            var template = PackFolderTemplate(patch, voice);
            foreach (var n in modNames) set.Add(Norm(Path.Combine(patch.FinalRoot, ExpandTemplate(template, n, voice, patch))));
        }
        return set;
    }

    /// <summary>.fuz files from earlier exports that a full export would no longer write (still on disk).</summary>
    public List<string> StaleExports(DbvoPatch patch, VoicePack voice, IReadOnlyList<Mod> mods)
    {
        ExportMap(patch);
        var planned = PlannedExports(patch, voice, mods);
        // Only .fuz files: they are what plays in game and goes into the FOMOD. The WAV + LIP folder is a working copy that
        // many keep as an archive of past takes, so its files are never offered for removal.
        return patch.Exported.Keys.Where(k => k.EndsWith(".fuz", StringComparison.OrdinalIgnoreCase) && !planned.Contains(k) && File.Exists(k)
            && (KeepFiles == null || !KeepFiles.Contains(k))).OrderBy(k => k).ToList();
    }

    /// <summary>Each stale file with the reason its line is no longer exported, in plain words.</summary>
    public List<(string Path, string Why)> StaleExportReasons(DbvoPatch patch, VoicePack voice, IReadOnlyList<Mod> mods)
    {
        var byStem = new Dictionary<string, Phase2Line>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in patch.Lines) byStem.TryAdd(l.FileStem ?? LineNaming.Stem(l.FinalLine, voice.Naming), l);
        var list = new List<(string, string)>();
        // DBReV names carry no text: find each file's line by its plugin\dbrev_line_… name across every line with a take
        var dbrev = new Dictionary<string, Phase2Line>(StringComparer.OrdinalIgnoreCase);
        if (voice.Naming == NamingMode.Dbrev)
            foreach (var (l, items) in DbrevPlan(patch.Lines, mods))
                foreach (var it in items) dbrev.TryAdd(DbrevBase(it.Rel), l);
        foreach (var f in StaleExports(patch, voice, mods))
        {
            var stem = System.IO.Path.GetFileNameWithoutExtension(f);
            if (voice.Naming == NamingMode.Dbrev && stem.StartsWith("dbrev_line_", StringComparison.OrdinalIgnoreCase))
            {
                var rel = System.IO.Path.Combine(System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(f)) ?? "", stem);
                string w;
                if (!dbrev.TryGetValue(DbrevBase(rel), out var dl)) w = "its line is no longer in this patch, or has fewer versions now (removed in Phase 1, or fewer ★ takes kept)";
                else if (dl.Excluded) w = "the line is excluded";
                else if (dl.IsOmitted) w = "the line is omitted (players already have it)";
                else if (patch.ExportApprovedOnly && !dl.Approved) w = "the line isn't approved, and Export is set to approved lines only";
                else w = "the line has fewer versions now (fewer ★ takes kept), or is exported under another name";
                list.Add((f, w));
                continue;
            }
            var variant = false;
            if (!byStem.ContainsKey(stem) && int.TryParse(stem, out _)) { stem = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(f)) ?? stem; variant = true; }
            string why;
            if (!byStem.TryGetValue(stem, out var line)) why = "its line is no longer in this patch (removed or renamed in Phase 1, or the naming mode changed)";
            else if (line.Excluded) why = "the line is excluded";
            else if (line.IsOmitted) why = "the line is omitted (players already have it)";
            else if (patch.ExportApprovedOnly && !line.Approved) why = "the line isn't approved, and Export is set to approved lines only";
            else if (line.Takes.Count == 0) why = "the line's takes were deleted";
            else if (variant) why = "an older variant of the line (fewer ★ takes are kept now)";
            else why = "the line is now exported under another name or folder";
            list.Add((f, why));
        }
        return list;
    }

    /// <summary>Delete the stale exported files (and empty folders they leave). Returns how many were removed.</summary>
    /// <param name="only">The files the user saw and approved: only those are removed (a build queued behind another job
    /// may find more stale files by the time it runs).</param>
    public int RemoveStaleExports(DbvoPatch patch, VoicePack voice, IReadOnlyList<Mod> mods, List<string>? errors = null, ISet<string>? only = null)
    {
        int n = 0;
        foreach (var f in StaleExports(patch, voice, mods).Where(f => only == null || only.Contains(f)))
        {
            try
            {
                File.Delete(f);
                patch.Exported.Remove(f);
                n++;
                var dir = Path.GetDirectoryName(f);
                if (dir != null && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
            }
            catch (Exception ex) { errors?.Add($"{f}: not removed ({FriendlyError.From(ex)})"); }
        }
        // forget entries whose files are gone (stale .wav/.lip stay on record, so they're never taken for another patch's)
        foreach (var k in patch.Exported.Keys.Where(k => !File.Exists(k)).ToList()) patch.Exported.Remove(k);
        return n;
    }

    public ExportReport ExportWavLip(DbvoPatch patch, VoicePack voice, IReadOnlyList<Mod>? mods = null)
    {
        var rep = new ExportReport();
        var folder = WavLipFolder(patch, voice);
        if (string.IsNullOrWhiteSpace(folder)) throw new InvalidOperationException("Set the WAV + LIP folder first.");
        mods ??= _lib.LoadMods();
        ExportMap(patch);
        var plan = voice.Naming == NamingMode.Dbrev ? DbrevPlan(ExportLines(patch), mods) : null;
        foreach (var (line, t, stem) in ExportLines(patch).SelectMany(l => WavLipTargets(l, voice, mods, folder, plan).Select(x => (l, x.Take, x.Path))))
        {
            try
            {
                bool any = false;
                foreach (var (srcRel, ext) in new[] { (t.WavPath, ".wav"), (t.LipPath, ".lip") })
                {
                    var target = stem + ext;
                    if (!ShouldWrite(patch, target, t, patch.OverwriteWavLip)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    FileLinks.LinkOrCopy(Path.Combine(_lib.PatchFolder(patch.Id), srcRel), target, true);
                    // A hard link keeps the take's own date; dated now, an export sorts to the top in Explorer.
                    try { File.SetLastWriteTimeUtc(target, DateTime.UtcNow); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                    patch.Exported[ExportKey(target)] = ExportStamp(t);
                    any = true;
                }
                if (any) rep.Written++; else rep.Skipped++;
            }
            catch (Exception ex)
            {
                rep.Failed++;
                rep.Errors.Add($"{Path.GetRelativePath(folder, stem)}: {FriendlyError.From(ex)}");
            }
        }
        _lib.Save(patch);
        return rep;
    }

    /// <summary>
    /// Build .fuz files from the selected takes into each source mod's template folder (or one custom folder).
    /// A line shared by several mods is encoded once and hardlinked into each folder. A .fuz this patch made earlier
    /// is rebuilt when its line has another take; other files follow "Overwrite .fuz".
    /// </summary>
    public async Task<ExportReport> ExportFuzAsync(DbvoPatch patch, VoicePack voice, IReadOnlyList<Mod> mods, ExternalTools tools,
        string? customFolder = null, IProgress<GenerationProgress>? progress = null, CancellationToken ct = default, SemaphoreSlim? stateGate = null)
    {
        var rep = new ExportReport();
        var root = FinalRoot(patch, voice);
        var template = FuzTemplate(patch, voice);
        if (customFolder == null && string.IsNullOrWhiteSpace(root)) throw new InvalidOperationException("Set the final folder first.");
        var workRoot = Path.Combine(Path.GetTempPath(), "dbvo");
        var plan = voice.Naming == NamingMode.Dbrev ? DbrevPlan(ExportLines(patch), mods) : null;
        var lines = ExportLines(patch).SelectMany(l => FuzTargets(l, voice, patch, mods, root, customFolder, plan).Select(x => (Line: l, x.Take, x.Targets)))
            .Where(x => x.Targets.Count > 0).ToList();
        var cache = new FuzCache(_lib.FuzCacheFolder);
        var encoder = FuzCache.EncoderId(tools.XwmaEncodePath, 48000);
        int done = 0;
        var gate = new SemaphoreSlim(Math.Max(2, Environment.ProcessorCount / 2));
        var written = new List<(string Target, string TakeId)>();
        bool track = customFolder == null;
        ExportMap(patch);

        try
        {
        await Task.WhenAll(lines.Select(async item =>
        {
            var (line, take, targets) = item;
            await gate.WaitAsync(ct);
            try
            {
                List<string> needed;
                lock (rep) needed = targets.Where(t => track ? ShouldWrite(patch, t, take, patch.OverwriteFuz) : patch.OverwriteFuz || !File.Exists(t)).ToList();
                if (needed.Count == 0)
                {
                    lock (rep) rep.Skipped++;
                    return;
                }
                var t = take;
                var pf = _lib.PatchFolder(patch.Id);
                byte[] fuz;
                var original = t.OriginalFuz != null ? Path.Combine(pf, t.OriginalFuz) : null;
                if (original != null && File.Exists(original))
                {
                    fuz = await File.ReadAllBytesAsync(original, ct); // imported audio: as it was, no second encode
                    lock (rep) rep.Reused++;
                }
                else
                {
                    var wavPath = Path.Combine(pf, t.WavPath);
                    var lipBytes = await File.ReadAllBytesAsync(Path.Combine(pf, t.LipPath), ct);
                    var key = FuzCache.Key(await File.ReadAllBytesAsync(wavPath, ct), lipBytes, encoder);
                    if (cache.TryGet(key) is { } hit)
                    {
                        fuz = hit;
                        lock (rep) rep.Cached++;
                    }
                    else
                    {
                        using var work = new WorkFolder(workRoot);
                        var wav = work.File("a.wav");
                        File.Copy(wavPath, wav, true);
                        var xwm = work.File("a.xwm");
                        await tools.ToXwmaAsync(wav, xwm, 48000, ct);
                        fuz = FuzFile.Build(lipBytes, await File.ReadAllBytesAsync(xwm, ct));
                        cache.Put(key, fuz);
                    }
                }
                var first = needed[0];
                Directory.CreateDirectory(Path.GetDirectoryName(first)!);
                // A new file in place, never written through: an imported take can be a hard link to this .fuz,
                // and a write cut short (cancel, full disk) must not leave a truncated file behind.
                await File.WriteAllBytesAsync(first + ".tmp", fuz, ct);
                File.Move(first + ".tmp", first, true);
                foreach (var other in needed.Skip(1)) FileLinks.LinkOrCopy(first, other, true);
                lock (rep)
                {
                    rep.Written++;
                    if (track) foreach (var n in needed) written.Add((n, ExportStamp(t)));
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                lock (rep)
                {
                    rep.Failed++;
                    rep.Errors.Add($"{line.FinalLine}: {FriendlyError.From(ex)}");
                }
            }
            finally
            {
                gate.Release();
                int d = Interlocked.Increment(ref done);
                progress?.Report(new GenerationProgress(d, lines.Count, rep.Failed, line.FinalLine, null));
            }
        }));
        }
        finally
        {
            // Also after a cancel: the files written so far are remembered as this patch's.
            var sg = stateGate ?? new SemaphoreSlim(1, 1);
            await sg.WaitAsync(CancellationToken.None);
            try
            {
                foreach (var (target, takeId) in written) patch.Exported[ExportKey(target)] = takeId;
                if (track && !ct.IsCancellationRequested) patch.LastFuzUtc = DateTime.UtcNow;
                _lib.Save(patch);
            }
            finally { sg.Release(); }
        }
        return rep;
    }

    /// <summary>Reminders shown at the end of Phase 2: unfixed TOO LONG lines (Legacy) and unreviewed BROKEN lines.</summary>
    public static List<string> EndOfPhaseReminders(DbvoPatch patch, VoicePack voice, IReadOnlyList<Mod> mods)
    {
        var list = new List<string>();
        if (voice.Naming == NamingMode.Dbrev)
        {
            // DBReV finds a line by plugin and FormID: a line that only comes from a topic .txt has none
            var dplan = DbrevPlan(ExportLines(patch), mods);
            int noId = dplan.Count(kv => kv.Value.Count == 0 && kv.Key.SelectedTake != null);
            // Takes beyond the 20 files one FormID can have (kept takes of text variants add up).
            var cut = dplan.Where(kv => kv.Value.Count > 0).Count(kv => kv.Value.Count < kv.Key.Takes.Where(t => t.Kept || t == kv.Key.SelectedTake).Distinct().Count() * kv.Value.Select(x => DbrevBase(x.Rel)).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            if (cut > 0) list.Add($"{cut} line(s) have more kept takes than DBReV's 20 files per line allow (text variants of one line share them). The extra takes were left out.");
            if (noId > 0) list.Add($"{noId} line(s) only come from topic files, so they have no FormID and Dragonborn ReVoiced can't play them. They were left out of the DBReV export.");
        }
        foreach (var mod in mods.Where(m => patch.ModIds.Contains(m.Id)))
        foreach (var p in mod.Plugins)
        {
            var active = p.Lines.Where(l => l.Status != Phase1Status.Removed && !l.Excluded).ToList();
            if (voice.Naming == NamingMode.Legacy)
            {
                int tooLong = active.Count(l => l.Kind == LineKind.TooLong && (!l.UserEdited || (l.Final ?? l.Original).Trim().Length > ScriptRules.MaxLength));
                if (tooLong > 0) list.Add($"{p.FileName}: {tooLong} TOO LONG WILL CTD line(s) were not fixed in {p.FixFileName}.");
            }
            // the same rows Phase 1 flags as not reviewed (a player-name line is not one of them)
            int broken = Phase1Service.UnreviewedFlags(p).Count(l => l.Kind == LineKind.Broken);
            if (broken > 0) list.Add($"{p.FileName}: {broken} BROKEN LINE row(s) are not decided yet.");
        }
        return list;
    }
}
