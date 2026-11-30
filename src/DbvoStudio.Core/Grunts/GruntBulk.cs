using System.Text.RegularExpressions;
using DbvoStudio.Core.Projects;

namespace DbvoStudio.Core.Grunts;

/// <summary>
/// Bulk tools of the Player Grunts Tool: the spoken text of each DDF line, the PPA groups' prompts, tag operations on them,
/// the lines a scope covers, and the plan of a bulk generation (which lines get a take, and the characters billed).
/// Lines hidden by the voice's sex (<see cref="GruntEventDef.HiddenSlots"/>) are never in a scope.
/// </summary>
public static partial class GruntBulk
{
    // ------------------------------------------------------------------ spoken text (DDF)

    public static string SpokenKey(string eventId, string slotId) => eventId + "|" + slotId;

    /// <summary>What the voice says by default: the line's text without {partnerName} (DDF puts the name only into the subtitle).</summary>
    public static string DefaultSpoken(GruntSlotDef slot) => DdfPacks.WithoutPlaceholders(slot.Text ?? "");

    public static string SpokenFor(GruntProject proj, GruntEventDef ev, GruntSlotDef slot) =>
        proj.Ddf.Spoken.TryGetValue(SpokenKey(ev.Id, slot.Id), out var v) && v.Trim().Length > 0 ? v : DefaultSpoken(slot);

    public static bool HasOwnSpoken(GruntProject proj, GruntEventDef ev, GruntSlotDef slot) =>
        proj.Ddf.Spoken.TryGetValue(SpokenKey(ev.Id, slot.Id), out var v) && v.Trim().Length > 0 && v != DefaultSpoken(slot);

    /// <summary>
    /// Sets a line's spoken text; the default (or nothing) removes the line's own text, so it follows the subtitle again.
    /// The subtitle it was written for is kept with it, so a later change of the subtitle shows (<see cref="IsStale"/>).
    /// </summary>
    public static bool SetSpoken(GruntProject proj, GruntEventDef ev, GruntSlotDef slot, string? text) => SetSpoken(proj, SpokenKey(ev.Id, slot.Id), slot.Text ?? "", text);

    private static bool SetSpoken(GruntProject proj, string key, string subtitle, string? text)
    {
        var t = Regex.Replace(text ?? "", @"\s+", " ").Trim();
        var before = proj.Ddf.Spoken.TryGetValue(key, out var b) ? b : null;
        var baseBefore = proj.Ddf.SpokenBase.TryGetValue(key, out var bb) ? bb : null;
        if (t.Length == 0 || t == DdfPacks.WithoutPlaceholders(subtitle)) { proj.Ddf.Spoken.Remove(key); proj.Ddf.SpokenBase.Remove(key); }
        else { proj.Ddf.Spoken[key] = t; proj.Ddf.SpokenBase[key] = subtitle; }
        var after = proj.Ddf.Spoken.TryGetValue(key, out var a) ? a : null;
        var baseAfter = proj.Ddf.SpokenBase.TryGetValue(key, out var ba) ? ba : null;
        return before != after || baseBefore != baseAfter;
    }

    /// <summary>
    /// The line has its own spoken text, written for another subtitle than the line has now (a copy's text was changed, or
    /// the pack was updated): it may say older words.
    /// </summary>
    public static bool IsStale(GruntProject proj, GruntEventDef ev, GruntSlotDef slot)
    {
        var key = SpokenKey(ev.Id, slot.Id);
        return HasOwnSpoken(proj, ev, slot) && proj.Ddf.SpokenBase.TryGetValue(key, out var b) && b != (slot.Text ?? "");
    }

    /// <summary>The subtitle the line's own spoken text was written for (null: none kept).</summary>
    public static string? SpokenBaseFor(GruntProject proj, GruntEventDef ev, GruntSlotDef slot) =>
        proj.Ddf.SpokenBase.TryGetValue(SpokenKey(ev.Id, slot.Id), out var b) ? b : null;

    /// <summary>
    /// A line's subtitle changed (your copy of a pack): its own spoken text follows when it still holds the old words (they are
    /// replaced by the new ones); otherwise it stays as it is and shows as saying older words. True when it was brought up to date.
    /// </summary>
    public static bool FollowSubtitle(GruntProject proj, string eventId, string slotId, string oldSubtitle, string newSubtitle)
    {
        var key = SpokenKey(eventId, slotId);
        if (!proj.Ddf.Spoken.TryGetValue(key, out var own) || own.Trim().Length == 0) return false;
        var oldWords = DdfPacks.WithoutPlaceholders(oldSubtitle ?? "");
        var newWords = DdfPacks.WithoutPlaceholders(newSubtitle ?? "");
        if (oldWords.Length == 0 || !own.Contains(oldWords, StringComparison.Ordinal))
        {
            // Not followed: keep what it was written for (legacy texts without it get the old subtitle), so it shows as older words.
            if (!proj.Ddf.SpokenBase.ContainsKey(key)) proj.Ddf.SpokenBase[key] = oldSubtitle ?? "";
            return false;
        }
        SetSpoken(proj, key, newSubtitle ?? "", own.Replace(oldWords, newWords, StringComparison.Ordinal));
        return true;
    }

    /// <summary>Moves the spoken texts of one dialogue pack's topics to another pack ID (a copy made of it).</summary>
    public static int MoveSpoken(GruntProject proj, string fromPrefix, string toPrefix)
    {
        int n = 0;
        foreach (var dict in new[] { proj.Ddf.Spoken, proj.Ddf.SpokenBase })
            foreach (var key in dict.Keys.Where(k => k.StartsWith(fromPrefix, StringComparison.Ordinal)).ToList())
            {
                dict[toPrefix + key[fromPrefix.Length..]] = dict[key];
                dict.Remove(key);
                if (dict == proj.Ddf.Spoken) n++;
            }
        return n;
    }

    // ------------------------------------------------------------------ prompts (PPA)

    /// <summary>
    /// Starting prompts for the built-in groups that need no words (moans, breathing, gagging, reactions). Groups with words
    /// (talk) start empty: what a voice says there is the user's to write.
    /// </summary>
    private static readonly Dictionary<string, string[]> BuiltInPrompts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["moan_calm"] = new[] { "[soft moan] Mmm...", "[soft moan] Ahh...", "[breathy] Hnn..." },
        ["moan_hard"] = new[] { "[loud moan] Ahh!", "[moaning] Oh! Oh!", "[breathless] Hah... ahh!" },
        ["breathing"] = new[] { "[heavy breathing] Hhh... hhh...", "[breathy] Haah..." },
        ["gag_calm"] = new[] { "[gagging] Glk...", "[muffled] Mmph..." },
        ["gag_hard"] = new[] { "[gagging] Glk! Gkh!", "[muffled] Mmph!" },
        ["cum_mouth"] = new[] { "[muffled gasp] Mmph!", "[surprised] Mm!" },
        ["cum_anus"] = new[] { "[gasps] Oh!", "[breathy] Ahh..." },
        ["cum_vagina"] = new[] { "[gasps] Oh!", "[breathy] Ahh..." },
        ["cum_body"] = new[] { "[gasps] Oh!", "[surprised] Ah!" },
        ["orgasm"] = new[] { "[climax moan] Ahh... AHH!", "[trembling] Oh... oh!" },
    };

    public const int DefaultTakes = 5;
    public const int MaxTakes = 100;

    /// <summary>Groups whose takes come from prompts: every PPA group, the sound groups of an OStim voice.</summary>
    public static bool UsesPrompts(GruntProject proj, GruntEventDef ev) => proj.Target == GruntTargets.Ppa || (proj.Target == GruntTargets.Ostim && ev.Kind == "pool");

    /// <summary>Projects whose lines have a spoken text of their own (DDF lines, OStim dialogue lines).</summary>
    public static bool HasSpokenLines(GruntProject proj) => proj.Target is GruntTargets.Ddf or GruntTargets.Ostim;

    private static Dictionary<string, PpaPrompts> PromptStore(GruntProject proj) => proj.Target == GruntTargets.Ostim ? proj.Ostim.Prompts : proj.Ppa.Prompts;

    /// <summary>A group's prompts and take count: the project's own, or the group's defaults.</summary>
    public static PpaPrompts PromptsFor(GruntProject proj, GruntEventDef ev)
    {
        if (PromptStore(proj).TryGetValue(ev.Id, out var own)) return own;
        var starting = proj.Target == GruntTargets.Ostim ? OStimCatalog.StartingPrompts : BuiltInPrompts;
        return new PpaPrompts
        {
            Texts = ev.Origin == "built-in" && starting.TryGetValue(ev.Folder, out var t) ? t.ToList() : new List<string>(),
            Takes = DefaultTakes,
        };
    }

    public static bool HasOwnPrompts(GruntProject proj, GruntEventDef ev) => PromptStore(proj).ContainsKey(ev.Id);

    /// <summary>Takes a group's prompts back to its defaults.</summary>
    public static bool ResetPrompts(GruntProject proj, GruntEventDef ev) => PromptStore(proj).Remove(ev.Id);

    /// <summary>Saves a group's prompts (empty lines dropped, spaces tidied) and take count (0 to <see cref="MaxTakes"/>).</summary>
    public static void SetPrompts(GruntProject proj, GruntEventDef ev, IEnumerable<string> texts, int takes)
    {
        PromptStore(proj)[ev.Id] = new PpaPrompts
        {
            Texts = texts.Select(x => Regex.Replace(x ?? "", @"\s+", " ").Trim()).Where(x => x.Length > 0).ToList(),
            Takes = Math.Clamp(takes, 0, MaxTakes),
        };
    }

    // ------------------------------------------------------------------ tag operations

    /// <summary>add-start | add-end | remove | replace | reset</summary>
    public sealed class TagOp
    {
        public string Kind { get; set; } = "add-start";
        public string Tag { get; set; } = "";
        /// <summary>add-start: merge the tag into the line's last leading tag ("[A]" + "b" → "[A, b]") instead of adding its own.</summary>
        public bool Merge { get; set; } = true;
        public string Find { get; set; } = "";
        public string Replace { get; set; } = "";
    }

    /// <summary>"breathy", "[breathy]" or " [ breathy ] " → "breathy" (empty when nothing is left).</summary>
    public static string TagWord(string? tag) => Regex.Replace((tag ?? "").Replace('[', ' ').Replace(']', ' '), @"\s+", " ").Trim();

    [GeneratedRegex(@"^\s*((?:\[[^\]]*\]\s*)*)")] private static partial Regex LeadingTags();
    [GeneratedRegex(@"\[([^\]]*)\]")] private static partial Regex AnyTag();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();

    /// <summary>
    /// One tag operation on one spoken text. <paramref name="subtitleDefault"/> is what "reset" goes back to (for DDF the
    /// subtitle without {partnerName}; PPA prompts have none, so reset leaves them).
    /// </summary>
    public static string Apply(TagOp op, string text, string? subtitleDefault = null)
    {
        text ??= "";
        var word = TagWord(op.Tag);
        switch (op.Kind)
        {
            case "add-start":
            {
                if (word.Length == 0) return text;
                if (op.Merge) return Variants.VariantsService.VariantText(text, "", word);
                var m = LeadingTags().Match(text);
                // Already there, on its own or inside a merged leading tag ([British Baleful, breathy]): left alone.
                if (AnyTag().Matches(m.Groups[1].Value).SelectMany(t => t.Groups[1].Value.Split(',')).Any(x => string.Equals(TagWord(x), word, StringComparison.OrdinalIgnoreCase))) return text;
                return ("[" + word + "] " + text.TrimStart()).Trim();
            }
            case "add-end":
            {
                if (word.Length == 0) return text;
                var trimmed = text.TrimEnd();
                if (trimmed.EndsWith("[" + word + "]", StringComparison.OrdinalIgnoreCase)) return text;
                return (trimmed + " [" + word + "]").Trim();
            }
            case "remove":
            {
                if (word.Length == 0) return text;
                // A tag on its own goes; a word of a merged tag ("[A, b]") leaves the rest of the tag ("[A]").
                var r = AnyTag().Replace(text, m =>
                {
                    var parts = m.Groups[1].Value.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
                    var kept = parts.Where(x => !string.Equals(x, word, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (kept.Count == parts.Count) return m.Value;
                    return kept.Count == 0 ? "" : "[" + string.Join(", ", kept) + "]";
                });
                return r == text ? text : Spaces().Replace(r, " ").Trim();
            }
            case "replace":
            {
                if (op.Find.Length == 0) return text;
                var r = text.Replace(op.Find, op.Replace ?? "", StringComparison.Ordinal);
                return r == text ? text : Spaces().Replace(r, " ").Trim();
            }
            case "reset":
                return subtitleDefault ?? text;
            default:
                throw new InvalidOperationException("Unknown bulk tag operation: " + op.Kind);
        }
    }

    /// <summary>The tags used in these texts (each tag of a merged list on its own), most used first.</summary>
    public static List<string> TagsIn(IEnumerable<string> texts, int max = 40) =>
        texts.SelectMany(t => AnyTag().Matches(t ?? "").SelectMany(m => m.Groups[1].Value.Split(',')).Select(x => x.Trim()).Where(x => x.Length > 0))
            .GroupBy(x => x, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Take(max).Select(g => "[" + g.First() + "]").ToList();

    // ------------------------------------------------------------------ scopes

    /// <summary>project | pack (one DDF dialogue pack) | events (one topic or group, the shown ones, the selected ones)</summary>
    public sealed class Scope
    {
        public string Kind { get; set; } = "project";
        public string PackId { get; set; } = "";
        public List<string> EventIds { get; set; } = new();
    }

    /// <summary>The events a scope covers, in the catalog's order.</summary>
    public static List<GruntEventDef> EventsIn(IEnumerable<GruntEventDef> events, Scope scope)
    {
        switch (scope.Kind)
        {
            case "project": return events.ToList();
            case "pack": return events.Where(e => e.PackId.Length > 0 && string.Equals(e.PackId, scope.PackId, StringComparison.OrdinalIgnoreCase)).ToList();
            case "events":
            {
                var ids = scope.EventIds.ToHashSet(StringComparer.Ordinal);
                return events.Where(e => ids.Contains(e.Id)).ToList();
            }
            default: throw new InvalidOperationException("Unknown scope: " + scope.Kind);
        }
    }

    public sealed record ScopeCount(int Lines, int Topics, int Hidden, int WithAudio);

    /// <summary>Topics (groups) a scope shows lines for: DDF topics with at least one line the voice says; every PPA group.</summary>
    public static int TopicsInView(GruntProject proj, IEnumerable<GruntEventDef> events) =>
        events.Count(e => UsesPrompts(proj, e) || e.Slots.Count > 0);

    /// <summary>
    /// DDF: the lines in scope (hidden ones only counted, never included) and the topics that have any; PPA: the groups and
    /// their prompts.
    /// </summary>
    public static ScopeCount Count(GruntProject proj, List<GruntEventDef> events)
    {
        int lines = 0, topics = TopicsInView(proj, events), hidden = 0, withAudio = 0;
        foreach (var e in events)
        {
            if (UsesPrompts(proj, e))
            {
                // Prompts: the lines are the prompts; "with audio" = groups that have takes.
                lines += PromptsFor(proj, e).Texts.Count;
                if (GruntService.State(proj, e.Id).Lines.Count > 0) withAudio++;
                continue;
            }
            hidden += e.HiddenSlots.Count;
            if (e.Slots.Count == 0) continue;
            lines += e.Slots.Count;
            var st = proj.Events.TryGetValue(e.Id, out var s) ? s : null;
            if (st != null) withAudio += e.Slots.Count(x => st.Lines.Any(l => l.Slot == x.Id));
        }
        return new ScopeCount(lines, topics, hidden, withAudio);
    }

    public sealed record TagResult(int Changed, int Lines, int Topics, int Hidden, List<(string Before, string After)> Samples);

    /// <summary>
    /// Runs a tag operation over the scope. DDF: every visible line's spoken text; PPA: every prompt of the groups (a group's
    /// default prompts become its own when changed). With <paramref name="write"/> off nothing changes (the preview).
    /// </summary>
    public static TagResult ApplyTags(GruntProject proj, List<GruntEventDef> events, TagOp op, bool write, int samples = 4)
    {
        int changed = 0, lines = 0, topics = 0, hidden = 0;
        var list = new List<(string, string)>();
        foreach (var e in events.Where(e => UsesPrompts(proj, e)))
        {
            {
                var pr = PromptsFor(proj, e);
                topics++;
                var next = new List<string>();
                bool any = false;
                foreach (var t in pr.Texts)
                {
                    lines++;
                    var n = Apply(op, t, null);
                    if (n != t) { changed++; any = true; if (list.Count < samples) list.Add((t, n)); }
                    next.Add(n);
                }
                if (any && write) SetPrompts(proj, e, next, pr.Takes);
            }
        }
        foreach (var e in events.Where(e => !UsesPrompts(proj, e)))
        {
            hidden += e.HiddenSlots.Count;
            if (e.Slots.Count == 0) continue;
            topics++;
            foreach (var s in e.Slots)
            {
                lines++;
                var before = SpokenFor(proj, e, s);
                if (before.Trim().Length == 0) continue; // nothing to say (the line is only {partnerName}): left alone
                var after = Apply(op, before, DefaultSpoken(s));
                if (after == before && !(op.Kind == "reset" && HasOwnSpoken(proj, e, s))) continue;
                if (after.Trim().Length == 0) continue; // a line the voice would have nothing to say for is left as it is
                changed++;
                if (list.Count < samples) list.Add((before, after));
                if (write) SetSpoken(proj, e, s, after);
            }
        }
        return new TagResult(changed, lines, topics, hidden, list);
    }

    // ------------------------------------------------------------------ generation plan

    public sealed class PlanItem
    {
        /// <summary>PPA: the take's number in its group (1, 2…); DDF: 0.</summary>
        public int Take { get; init; }
        public string EventId { get; init; } = "";
        public string Slot { get; init; } = "";
        public string Spoken { get; init; } = "";
        /// <summary>DDF: the line's subtitle (its .lip text); PPA: the prompt's words without tags.</summary>
        public string Text { get; init; } = "";
        /// <summary>DDF redo: the line whose audio the take replaces.</summary>
        public string ReplaceLineId { get; init; } = "";
        public string Label { get; init; } = "";
    }

    public sealed class Plan
    {
        public List<PlanItem> Items { get; } = new();
        /// <summary>DDF: lines in scope that have audio and are left as they are (redo off).</summary>
        public int KeptWithAudio { get; set; }
        /// <summary>DDF: lines in scope that have audio and get a new take (redo on).</summary>
        public int Redone { get; set; }
        public int Hidden { get; set; }
        /// <summary>OStim: written lines changed after their audio was made (the audio says older words).</summary>
        public int AudioStale { get; set; }
        /// <summary>DDF: lines whose own spoken text was written for an older subtitle.</summary>
        public int Stale { get; set; }
        /// <summary>Events left out because they are skipped (left out of the export on purpose).</summary>
        public int SkippedEvents { get; set; }
        /// <summary>Groups without prompts or with 0 takes (part of <see cref="Empty"/>).</summary>
        public int EmptyGroups { get; set; }
        /// <summary>DDF: lines with nothing to say (the text is only {partnerName}); PPA: groups without prompts or with 0 takes.</summary>
        public int Empty { get; set; }
        public int Events { get; set; }
    }

    /// <summary>
    /// DDF: one take per visible line without audio (and, with <paramref name="redo"/>, per line with audio); PPA: each group's
    /// take count, cycling through its prompts. Skipped events are left out.
    /// </summary>
    public static Plan MakePlan(GruntProject proj, List<GruntEventDef> events, bool redo)
    {
        var plan = new Plan();
        foreach (var e in events)
        {
            plan.Hidden += e.HiddenSlots.Count;
            var st = proj.Events.TryGetValue(e.Id, out var s) ? s : null;
            if (st?.Skipped == true) { plan.SkippedEvents++; continue; }
            if (UsesPrompts(proj, e))
            {
                var pr = PromptsFor(proj, e);
                if (pr.Texts.Count == 0 || pr.Takes <= 0) { plan.Empty++; plan.EmptyGroups++; continue; }
                plan.Events++;
                for (int i = 0; i < pr.Takes; i++)
                {
                    var t = pr.Texts[i % pr.Texts.Count];
                    plan.Items.Add(new PlanItem { EventId = e.Id, Take = i + 1, Spoken = t, Text = Naming.SpokenText.StripTags(t), Label = $"{e.Category} · {e.Label} · take {i + 1}: {Short(t)}" });
                }
                continue;
            }
            bool any = false;
            foreach (var slot in e.Slots)
            {
                var line = st?.Lines.FirstOrDefault(l => l.Slot == slot.Id);
                if (line != null && proj.Target == GruntTargets.Ostim && GruntService.AudioSaysOlderWords(line, slot)) plan.AudioStale++;
                if (line != null && !redo) { plan.KeptWithAudio++; continue; }
                var spoken = SpokenFor(proj, e, slot);
                if (spoken.Trim().Length == 0 || Naming.SpokenText.StripTags(spoken).Trim().Length == 0) { plan.Empty++; continue; }
                if (line != null) plan.Redone++;
                if (IsStale(proj, e, slot)) plan.Stale++;
                plan.Items.Add(new PlanItem { EventId = e.Id, Slot = slot.Id, Spoken = spoken, Text = slot.Text, ReplaceLineId = line?.Id ?? "", Label = $"{e.Category} · {e.Label} · {slot.Label}: “{Short(DefaultSpoken(slot))}”" });
                any = true;
            }
            if (any) plan.Events++;
        }
        return plan;
    }

    /// <summary>
    /// Copies (or moves) a finished take into the project's audio folder under a new name, never over another file: a name
    /// that is taken gets another try. Returns the path relative to the project folder.
    /// </summary>
    public static string CopyToNewTake(string wav, string folder, string eventId, string prefix = "tts", bool move = false, Func<string>? name = null)
    {
        var dir = Path.Combine("audio", Regex.Replace(eventId, @"[^A-Za-z0-9]+", "_").Trim('_'));
        Directory.CreateDirectory(Path.Combine(folder, dir));
        name ??= () => $"{prefix}-{DateTime.Now:yyyyMMdd-HHmmss}-{NewId.Short(4)}";
        for (int i = 0; ; i++)
        {
            var rel = Path.Combine(dir, name() + ".wav");
            var dest = Path.Combine(folder, rel);
            try
            {
                if (move) File.Move(wav, dest, false); else File.Copy(wav, dest, false);
                return rel;
            }
            catch (IOException) when (i < 20 && File.Exists(dest)) { /* that name is taken: another one */ }
        }
    }

    /// <summary>The first words of a text for a list (about 40 characters).</summary>
    public static string Short(string text)
    {
        var t = Regex.Replace(text ?? "", @"\s+", " ").Trim();
        if (t.Length <= 40) return t;
        var cut = t.LastIndexOf(' ', 40);
        return (cut > 20 ? t[..cut] : t[..40]) + "...";
    }

    /// <summary>
    /// Whether a planned take is still wanted right before its request is sent (nothing is paid for a take that would be thrown
    /// away): the topic or group is still in the project and not skipped, the line is still there, and it has no audio unless
    /// it is the line being redone. Null = still wanted; else why not.
    /// </summary>
    public static string? StillNeeded(GruntProject proj, GruntEventDef? ev, PlanItem it)
    {
        if (ev == null) return "the topic or group isn't in the project any more";
        var st = proj.Events.TryGetValue(ev.Id, out var s) ? s : null;
        if (st?.Skipped == true) return "skipped while the job ran";
        if (ev.Kind != "slots") return null;
        if (ev.Slots.All(x => x.Id != it.Slot)) return "the line isn't in the pack (or the voice) any more";
        var line = st?.Lines.FirstOrDefault(l => l.Slot == it.Slot);
        if (line != null && line.Id != it.ReplaceLineId) return "the line got audio while the job ran";
        return null;
    }

    /// <summary>
    /// Puts a finished take (already copied to <paramref name="rel"/> in the project folder) on its line or at the end of its
    /// group. A redone line keeps its place; its old file is returned to be deleted only after the project is saved (never
    /// before). A skipped topic stays skipped. Throws when the take is no longer wanted (see <see cref="StillNeeded"/>).
    /// </summary>
    public static (GruntLine Line, string? DeleteAfterSave, Action Undo) ApplyTake(GruntProject proj, GruntEventDef ev, PlanItem it, string rel, double seconds, int rate, int channels, string folder)
    {
        if (StillNeeded(proj, ev, it) is { } why) throw new InvalidOperationException($"The take wasn't kept: {why}.");
        var st = GruntService.State(proj, ev.Id);
        var slot = ev.Kind == "slots" ? ev.Slots.First(x => x.Id == it.Slot) : null;
        var old = slot != null ? st.Lines.FirstOrDefault(l => l.Slot == slot.Id) : null;
        string? delete = null;
        Action undo;
        GruntLine line;
        if (old != null)
        {
            var saved = System.Text.Json.JsonSerializer.Serialize(old);
            undo = () => { var back = System.Text.Json.JsonSerializer.Deserialize<GruntLine>(saved)!; int i = st.Lines.IndexOf(old); if (i >= 0) st.Lines[i] = back; };
            // Redone: same line and place; the project's own old audio goes once the project is saved.
            GruntService.ReleaseReverb(proj, old, folder);
            if (!Path.IsPathRooted(old.Source) && !proj.Events.Values.SelectMany(x => x.Lines).Any(l => l != old && l.Source == old.Source))
                delete = GruntService.SourcePath(old, folder);
            old.TrimStart = 0; old.TrimEnd = 0; old.FadeInMs = 0; old.FadeOutMs = 0; // the old take's trim doesn't fit the new one
            line = old;
        }
        else
        {
            line = new GruntLine();
            if (slot != null) line.Slot = slot.Id;
            st.Lines.Add(line);
            undo = () => st.Lines.Remove(line);
        }
        line.Source = rel; line.Origin = "generated";
        line.Text = slot != null ? slot.Text : it.Text; // DDF: the subtitle (the .lip text); PPA: the prompt's words
        line.Spoken = it.Spoken;
        line.DurationSeconds = seconds; line.SampleRate = rate; line.Channels = channels; line.Lufs = null; line.PeakDb = null;
        return (line, delete, undo);
    }

    /// <summary>Exactly the takes that failed last time (DDF lines, PPA takes), as far as they are still wanted.</summary>
    public static Plan RetryPlan(GruntProject proj, IReadOnlyList<GruntEventDef> events, IEnumerable<PlanItem> failed)
    {
        var plan = new Plan();
        foreach (var it in failed)
            if (StillNeeded(proj, events.FirstOrDefault(e => e.Id == it.EventId), it) == null) plan.Items.Add(it);
        plan.Events = plan.Items.Select(i => i.EventId).Distinct().Count();
        plan.Redone = plan.Items.Count(i => i.ReplaceLineId.Length > 0);
        return plan;
    }

    /// <summary>
    /// The start of a bulk generation must match what its confirm showed: the same number of takes, the same characters billed
    /// and the same leading-tags-as-context choice. Null when it does; else what changed.
    /// </summary>
    public static string? CheckExpected(int items, int chars, bool ctx, int? expectItems, int? expectChars, bool? expectCtx)
    {
        if (expectItems is { } n && n != items) return $"The count changed ({n} → {items} takes). Check the new count and start again.";
        if (expectChars is { } c && c != chars) return $"The characters billed changed ({c:N0} → {chars:N0}). Check the new count and start again.";
        if (expectCtx is { } x && x != ctx) return "Leading tags as context changed since the count was shown. Check the new count and start again.";
        return null;
    }

    /// <summary>
    /// Characters ElevenLabs bills for these texts: the text sent, with the pronunciation rules applied; with the leading tags
    /// sent as context (not on eleven_v3), those tags aren't counted (unless they are all the text there is).
    /// </summary>
    public static int BilledCharacters(IEnumerable<string> texts, IReadOnlyList<Pronunciation> prons, string modelId, bool tagsAsContext)
    {
        bool ctx = tagsAsContext && !modelId.Contains("v3", StringComparison.OrdinalIgnoreCase);
        return texts.Sum(x =>
        {
            var t = Phase2Service.ApplyPronunciations(x ?? "", prons, modelId);
            if (ctx)
            {
                var m = Regex.Match(t, @"^\s*((?:\[[^\]]*\]\s*)+)");
                if (m.Success && t.Length > m.Length) t = t[m.Length..];
            }
            return t.Length;
        });
    }
}
