using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DbvoStudio.Core.Grunts;

/// <summary>One voiceable entry of a DDF topic: a line, or a question-and-answer pair.</summary>
public sealed class DdfEntry
{
    public string Id { get; set; } = "";
    public bool IsPair { get; set; }
    public string Text { get; set; } = "";
    public string Speaker { get; set; } = "";
    public string Mouth { get; set; } = "";
    public string Question { get; set; } = "";
    public string QuestionSpeaker { get; set; } = "";
    public string QuestionMouth { get; set; } = "";
    public string Answer { get; set; } = "";
    public string AnswerSpeaker { get; set; } = "";
    public string AnswerMouth { get; set; } = "";
    /// <summary>The entry's own sex conditions (actorSex, playerSex, questionSex…), male | female.</summary>
    public Dictionary<string, string> Sex { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class DdfTopic
{
    public string Name { get; set; } = "";
    /// <summary>The topic's event (or events, joined).</summary>
    public string Event { get; set; } = "";
    public List<DdfEntry> Entries { get; set; } = new();
    /// <summary>The topic's sex conditions, which every entry inherits unless it sets its own.</summary>
    public Dictionary<string, string> Sex { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Plain strings in a line list: no ID, so DDF can't give them a voice.</summary>
    public int WithoutId { get; set; }
}

/// <summary>A DDF pack JSON (dialogue or voice), kept as its JSON tree so unknown fields survive a copy.</summary>
public sealed class DdfPack
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>dialogue | voice | voiceOverride</summary>
    public string Type { get; set; } = "";
    public string TargetPack { get; set; } = "";
    public string VoiceProfile { get; set; } = "";
    /// <summary>Where the file is.</summary>
    public string Path { get; set; } = "";
    /// <summary>installed (in the DDF packs folder) | library (added to DBVO Studio) | copy (your own editable copy)</summary>
    public string Origin { get; set; } = "installed";
    /// <summary>Copies: the pack.id of the pack it was copied from.</summary>
    public string CopiedFrom { get; set; } = "";
    /// <summary>Copies: the file number of each slot, kept when lines are added or removed so other files keep their names.</summary>
    public Dictionary<string, int> Numbers { get; set; } = new(StringComparer.Ordinal);
    /// <summary>Installed packs found in MO2's mods folder without a readable profile: the mod may be switched off.</summary>
    public bool MaybeDisabled { get; set; }
    public JsonObject Root { get; set; } = new();
    public List<DdfTopic> Topics { get; set; } = new();
    public int Lines => Topics.Sum(t => t.Entries.Count(e => !e.IsPair));
    public int Pairs => Topics.Sum(t => t.Entries.Count(e => e.IsPair));
    /// <summary>Voice packs: true when a voiceOverrides entry uses [VOICE_TYPE] (the NPC voice file of a dialogue pack).</summary>
    public bool IsTemplate { get; set; }
}

/// <summary>What planning a DDF export needs to know besides the project.</summary>
public sealed class DdfContext
{
    /// <summary>Whether a plugin (by file name) is ESL-flagged, where it can be read (null: not found).</summary>
    public Func<string, bool?>? IsLight { get; set; }
    /// <summary>The project's dialogue packs, by pack.id.</summary>
    public Dictionary<string, DdfPack> Packs { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Every pack found in the DDF packs folder (outside the project's output folder), for the duplicate checks.</summary>
    public List<DdfPack> Installed { get; } = new();
    /// <summary>NPC voice files with [VOICE_TYPE] paths, by the dialogue pack they voice.</summary>
    public Dictionary<string, DdfPack> Templates { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Copies: the original they were made from (when it is known), by the copy's id.</summary>
    public Dictionary<string, DdfPack> Originals { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Reading, copying, editing and writing DDF (Dynamic Dialogue Framework) pack files.</summary>
public static partial class DdfPacks
{
    public static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal) { "pack", "DISABLED", "voiceOverrides" };
    /// <summary>The arrays of a topic that hold lines (DDF's schema: lines, text, texts); pairs are in "pairs".</summary>
    private static readonly string[] LineArrays = { "lines", "text", "texts" };
    public static readonly string[] Speakers = { "actor", "target", "player", "partner", "anynpc", "anyfollower", "nonfollower", "male", "female", "performer", "observer", "speaker1", "speaker2", "speaker3", "speaker4" };
    public static readonly string[] MouthValues = { "free", "occupied", "any" };
    public const string PacksFolder = @"TMSDynamicDialogue\Packs";

    private static string Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    /// <summary>A pack from its JSON text, or null when the text isn't a DDF pack (no "pack" object with an id) or can't be read.</summary>
    public static DdfPack? Parse(string text, string path, string origin) => TryParse(text, path, origin, out var p, out _) ? p : null;

    /// <summary>Like <see cref="Parse"/>, with the reason when it fails (bad JSON, duplicate keys, no pack header). Never throws.</summary>
    public static bool TryParse(string text, string path, string origin, out DdfPack? pack, out string why)
    {
        pack = null; why = "";
        try
        {
            var node = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (node is not JsonObject root || root["pack"] is not JsonObject pk || Str(pk["id"]).Trim().Length == 0) { why = "not a DDF pack (no \"pack\" header with an id)"; return false; }
            var p = new DdfPack
            {
                Id = Str(pk["id"]).Trim(), Name = Str(pk["name"]), Type = Str(pk["type"]).Trim().ToLowerInvariant(),
                TargetPack = Str(pk["targetPack"]).Trim(), VoiceProfile = Str(pk["voiceProfile"]).Trim(), Path = path, Origin = origin, Root = root,
            };
            if (p.Name.Length == 0) p.Name = p.Id;
            if (p.Type == "dialogue" || (p.Type.Length == 0 && root.Any(kv => !Reserved.Contains(kv.Key) && kv.Value is JsonObject)))
                p.Topics = ReadTopics(root);
            else if (root["voiceOverrides"] is JsonObject vo)
                p.IsTemplate = vo.Any(kv => kv.Value is JsonObject o && o.Any(f => f.Value is JsonObject m && m.ContainsKey("[VOICE_TYPE]")));
            pack = p;
            return true;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // JsonException (bad JSON), ArgumentException (the same key twice), InvalidOperationException (odd value kinds)…
            why = e is JsonException ? "not valid JSON: " + e.Message : e.Message;
            return false;
        }
    }

    public static DdfPack? Load(string path, string origin) => TryLoad(path, origin, out var p, out _) ? p : null;

    /// <summary>Reads a pack file; false with the reason when it can't be read. Never throws.</summary>
    public static bool TryLoad(string path, string origin, out DdfPack? pack, out string why)
    {
        pack = null;
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { why = e.Message; return false; }
        return TryParse(text, path, origin, out pack, out why);
    }

    private static List<DdfTopic> ReadTopics(JsonObject root)
    {
        var list = new List<DdfTopic>();
        foreach (var (name, value) in root)
        {
            if (Reserved.Contains(name) || value is not JsonObject t) continue;
            var topic = new DdfTopic { Name = name, Sex = SexConditions(t) };
            topic.Event = Str(t["event"]);
            if (topic.Event.Length == 0 && t["events"] is JsonArray evs) topic.Event = string.Join(", ", evs.Select(Str).Where(x => x.Length > 0));
            foreach (var key in LineArrays)
            {
                if (t[key] is not JsonArray arr) continue;
                foreach (var item in arr)
                {
                    if (item is JsonObject o && Str(o["id"]).Trim().Length > 0)
                        topic.Entries.Add(new DdfEntry { Id = Str(o["id"]).Trim(), Text = Str(o["text"]), Speaker = Str(o["speaker"]), Mouth = Str(o["mouthOccupied"]), Sex = SexConditions(o) });
                    else topic.WithoutId++;
                }
            }
            if (t["pairs"] is JsonArray pairs)
                foreach (var item in pairs)
                {
                    if (item is not JsonObject o || Str(o["id"]).Trim().Length == 0) { topic.WithoutId++; continue; }
                    topic.Entries.Add(new DdfEntry
                    {
                        Id = Str(o["id"]).Trim(), IsPair = true,
                        Question = Str(o["question"]), QuestionSpeaker = Str(o["questionSpeaker"]), QuestionMouth = Str(o["questionMouthOccupied"]),
                        Answer = Str(o["answer"]), AnswerSpeaker = Str(o["answerSpeaker"]), AnswerMouth = Str(o["answerMouthOccupied"]),
                        Sex = SexConditions(o),
                    });
                }
            list.Add(topic);
        }
        return list;
    }

    // ------------------------------------------------------------------ finding packs

    /// <summary>
    /// The TMSDynamicDialogue\Packs folders under a folder: the folder itself (a mod or Data), each folder in it (MO2's
    /// mods folder: only the mods the selected profile switches on, when the profile can be read), or the folder when it is a
    /// Packs folder or inside one. <paramref name="profile"/> is MO2's profile when it was used.
    /// </summary>
    public static List<string> PackRoots(string folder, out Mo2Profile? profile)
    {
        profile = null;
        var roots = new List<string>();
        if (!Directory.Exists(folder)) return roots;
        void Try(string dir)
        {
            var p = System.IO.Path.Combine(dir, "TMSDynamicDialogue", "Packs");
            if (Directory.Exists(p)) roots.Add(p);
        }
        var full = System.IO.Path.GetFullPath(folder).TrimEnd('\\', '/');
        if (full.Replace('/', '\\').Contains(@"\TMSDynamicDialogue\Packs", StringComparison.OrdinalIgnoreCase)) { roots.Add(full); return roots; }
        if (System.IO.Path.GetFileName(full).Equals("TMSDynamicDialogue", StringComparison.OrdinalIgnoreCase) && Directory.Exists(System.IO.Path.Combine(full, "Packs")))
        { roots.Add(System.IO.Path.Combine(full, "Packs")); return roots; }
        Try(full);
        if (roots.Count == 0)
        {
            profile = Mo2Profile.For(full);
            foreach (var d in Mo2Profile.ModFolders(full, profile)) { try { Try(d); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
        }
        return roots;
    }

    public static List<string> PackRoots(string folder) => PackRoots(folder, out _);

    /// <summary>Every pack JSON file under the folder's Packs folders (with their write times, for a change stamp).</summary>
    public static List<string> PackFiles(string folder, List<string> problems, out Mo2Profile? profile)
    {
        var files = new List<string>();
        foreach (var root in PackRoots(folder, out profile))
        {
            try { files.AddRange(Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { problems.Add($"{root} can't be read: {e.Message}"); }
        }
        return files;
    }

    /// <summary>
    /// Every pack JSON under the folder's Packs folders (MO2: every switched-on mod). Files under <paramref name="exclude"/>
    /// are left out. A file that can't be read is reported in <paramref name="problems"/> by its path and never stops the scan.
    /// </summary>
    public static List<DdfPack> Scan(string folder, string? exclude, List<string> problems)
    {
        var list = new List<DdfPack>();
        var ex = string.IsNullOrWhiteSpace(exclude) ? null : System.IO.Path.GetFullPath(exclude).TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar;
        var files = PackFiles(folder, problems, out var profile);
        bool unsure = profile == null && Mo2Profile.For(folder) == null && System.IO.Path.GetFileName(System.IO.Path.GetFullPath(folder).TrimEnd('\\', '/')).Equals("mods", StringComparison.OrdinalIgnoreCase);
        foreach (var f in files)
        {
            if (ex != null && System.IO.Path.GetFullPath(f).StartsWith(ex, StringComparison.OrdinalIgnoreCase)) continue;
            if (!TryLoad(f, "installed", out var pk, out var why)) { problems.Add($"{f}: {why}"); continue; }
            pk!.MaybeDisabled = unsure;
            list.Add(pk);
        }
        return list;
    }

    // ------------------------------------------------------------------ events for the Player Grunts Tool

    public static string SlotId(string entryId, string part) => part switch { "question" => entryId + "~q", "answer" => entryId + "~a", _ => entryId };

    /// <summary>The entry ID and part (line | question | answer) of a slot ID.</summary>
    public static (string EntryId, string Part) SplitSlot(string slotId) =>
        slotId.EndsWith("~q", StringComparison.Ordinal) ? (slotId[..^2], "question")
        : slotId.EndsWith("~a", StringComparison.Ordinal) ? (slotId[..^2], "answer")
        : (slotId, "line");

    public static string EventId(string packId, string topic) => "ddf:" + packId + ":" + topic;

    private static string SpeakerLabel(string speaker, string mouth) =>
        (speaker.Length > 0 ? speaker : "any speaker") + (mouth.Equals("occupied", StringComparison.OrdinalIgnoreCase) ? " · mouth full" : "");

    /// <summary>DDF's sex conditions (DDF_ConditionSchema: male | female, aliases m | f).</summary>
    private static readonly string[] SexKeys = { "sex", "actorSex", "targetSex", "performerSex", "playerSex", "partnerSex", "questionSex", "answerSex" };

    private static string SexValue(JsonNode? n)
    {
        // A single value; a list counts only when all its values agree. "!male" and anything else mean "not a fixed sex".
        if (n is JsonArray arr) { var vs = arr.Select(x => SexValue(x)).Distinct().ToList(); return vs.Count == 1 ? vs[0] : ""; }
        var s = Str(n).Trim().ToLowerInvariant();
        return s switch { "male" or "m" => "male", "female" or "f" => "female", _ => "" };
    }

    private static Dictionary<string, string> SexConditions(JsonObject o)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in SexKeys) if (o[k] is { } n && SexValue(n) is { Length: > 0 } v) d[k] = v;
        return d;
    }

    /// <summary>
    /// The sex a slot's speaker must have: the speaker named as male/female, else the condition on its role (actor → actorSex,
    /// target → targetSex, performer → performerSex, player → playerSex, partner → partnerSex), else questionSex/answerSex for
    /// a pair's part, else "sex" (the selected speaker's sex) on a line. The entry's own conditions win over the topic's.
    /// </summary>
    public static string SpeakerSexOf(DdfTopic t, DdfEntry e, string speaker, string part)
    {
        string? Get(string key) => e.Sex.TryGetValue(key, out var v) ? v : t.Sex.TryGetValue(key, out var w) ? w : null;
        var sp = speaker.Trim().ToLowerInvariant();
        if (sp is "male" or "female") return sp;
        var role = sp switch { "actor" => "actorSex", "target" => "targetSex", "performer" => "performerSex", "player" => "playerSex", "partner" => "partnerSex", _ => "" };
        if (role.Length > 0 && Get(role) is { } r) return r;
        if (part is "question" or "answer" && Get(part + "Sex") is { } q) return q;
        if (part == "line" && Get("sex") is { } s) return s;
        return "";
    }

    private static string PlayerSexOf(DdfTopic t, DdfEntry e) => e.Sex.TryGetValue("playerSex", out var v) ? v : t.Sex.TryGetValue("playerSex", out var w) ? w : "";

    /// <summary>
    /// Leaves out the slots a voice of this sex never says: the speaker must be the other sex, or (player voices) the line needs a
    /// player of the other sex. "both" (or no sex) keeps everything. The left-out slot IDs go to each event's HiddenSlots.
    /// </summary>
    public static int FilterForVoice(List<GruntEventDef> events, string gender, bool playerVoice)
    {
        var sex = gender?.Trim().ToLowerInvariant();
        if (sex is not ("female" or "male")) return 0;
        int hidden = 0;
        foreach (var ev in events)
        {
            var keep = new List<GruntSlotDef>();
            foreach (var s in ev.Slots)
            {
                bool other = (s.SpeakerSex.Length > 0 && s.SpeakerSex != sex) || (playerVoice && s.PlayerSex.Length > 0 && s.PlayerSex != sex);
                if (other) { ev.HiddenSlots.Add(s.Id); hidden++; }
                else keep.Add(s);
            }
            ev.Slots = keep;
        }
        return hidden;
    }

    /// <summary>Every slot of the pack in the pack's order: lines, and the question and the answer of each pair.</summary>
    public static IEnumerable<(DdfTopic Topic, GruntSlotDef Slot)> AllSlots(DdfPack pack)
    {
        foreach (var t in pack.Topics)
            foreach (var e in t.Entries)
            {
                if (!e.IsPair)
                {
                    yield return (t, new GruntSlotDef { Id = e.Id, EntryId = e.Id, Part = "line", Text = e.Text, Speaker = e.Speaker, Mouth = e.Mouth, Label = SpeakerLabel(e.Speaker, e.Mouth),
                        SpeakerSex = SpeakerSexOf(t, e, e.Speaker, "line"), PlayerSex = PlayerSexOf(t, e) });
                    continue;
                }
                yield return (t, new GruntSlotDef { Id = SlotId(e.Id, "question"), EntryId = e.Id, Part = "question", Text = e.Question, Speaker = e.QuestionSpeaker, Mouth = e.QuestionMouth, Label = "Q · " + SpeakerLabel(e.QuestionSpeaker, e.QuestionMouth),
                    SpeakerSex = SpeakerSexOf(t, e, e.QuestionSpeaker, "question"), PlayerSex = PlayerSexOf(t, e) });
                yield return (t, new GruntSlotDef { Id = SlotId(e.Id, "answer"), EntryId = e.Id, Part = "answer", Text = e.Answer, Speaker = e.AnswerSpeaker, Mouth = e.AnswerMouth, Label = "A · " + SpeakerLabel(e.AnswerSpeaker, e.AnswerMouth),
                    SpeakerSex = SpeakerSexOf(t, e, e.AnswerSpeaker, "answer"), PlayerSex = PlayerSexOf(t, e) });
            }
    }

    /// <summary>
    /// Every slot with its file number: a copy's own numbers (kept when lines are added or removed), else the slot's place in
    /// the pack. Slots a copy has no number for yet get the next free ones.
    /// </summary>
    public static List<(DdfTopic Topic, GruntSlotDef Slot, int N)> Numbered(DdfPack pack)
    {
        var all = AllSlots(pack).ToList();
        if (pack.Numbers.Count == 0) return all.Select((x, i) => (x.Topic, x.Slot, i + 1)).ToList();
        int next = pack.Numbers.Values.DefaultIfEmpty(0).Max() + 1;
        var used = new HashSet<int>();
        var result = new List<(DdfTopic, GruntSlotDef, int)>();
        foreach (var (t, s) in all)
        {
            int n = pack.Numbers.TryGetValue(s.Id, out var k) && used.Add(k) ? k : next++;
            used.Add(n);
            result.Add((t, s, n));
        }
        return result;
    }

    /// <summary>A copy's numbers brought up to date: kept for every slot that has one, the next free numbers for new slots.</summary>
    public static Dictionary<string, int> RenumberKeeping(DdfPack pack, Dictionary<string, int> numbers)
    {
        var tmp = new DdfPack { Topics = pack.Topics, Numbers = numbers.Count == 0 ? AllSlots(pack).Select((x, i) => (x.Slot.Id, i + 1)).ToDictionary(x => x.Id, x => x.Item2, StringComparer.Ordinal) : numbers };
        var result = new Dictionary<string, int>(numbers, StringComparer.Ordinal);
        foreach (var (_, s, n) in Numbered(tmp)) result[s.Id] = n;
        return result;
    }

    /// <summary>The pack's topics as Player Grunts events: one slot per line, two per pair (question and answer).</summary>
    public static List<GruntEventDef> Events(DdfPack pack)
    {
        var events = new List<GruntEventDef>();
        bool copy = pack.Origin == "copy";
        foreach (var t in pack.Topics)
        {
            var slots = AllSlots(new DdfPack { Topics = new List<DdfTopic> { t } }).Select(x => x.Slot).ToList();
            int lines = t.Entries.Count(e => !e.IsPair), pairs = t.Entries.Count(e => e.IsPair);
            if (slots.Count == 0 && !copy) continue; // nothing to voice (a copy keeps the topic, so lines can be added to it)
            events.Add(new GruntEventDef
            {
                Id = EventId(pack.Id, t.Name),
                Target = GruntTargets.Ddf,
                Category = pack.Name + (copy ? " · your copy" : ""),
                Label = t.Name,
                Description = $"DDF event: {(t.Event.Length > 0 ? t.Event : "(none)")}. {lines} line(s), {pairs} pair(s) (a question and an answer each)."
                    + (t.WithoutId > 0 ? $" {t.WithoutId} text(s) have no ID, so DDF can't give them a voice." : ""),
                Kind = "slots",
                Spoken = true,
                Origin = copy ? "copy" : "pack",
                PackId = pack.Id,
                Topic = t.Name,
                Slots = slots,
            });
        }
        return events;
    }

    // ------------------------------------------------------------------ copies and edits

    [GeneratedRegex(@"[^A-Za-z0-9_-]+")] private static partial Regex NotFolderChars();
    [GeneratedRegex(@"^[A-Za-z0-9_.-]+$")] private static partial Regex IdChars();

    /// <summary>A pack ID as a folder or file name.</summary>
    public static string SafeName(string id) => NotFolderChars().Replace(id, "_").Trim('_') is { Length: > 0 } s ? s : "pack";

    public static bool ValidId(string id) => IdChars().IsMatch(id);

    /// <summary>
    /// A file for a pack in a folder that never takes another pack's file: the safe name of the ID, or with _2, _3… when a
    /// file of that name holds another pack (two IDs can have the same safe name, e.g. a.b and a_b). A file that holds the same
    /// pack ID is returned as it is (an update).
    /// </summary>
    public static string FileFor(string folder, string id, string suffix = "")
    {
        var b = SafeName(id) + suffix;
        for (int i = 1; ; i++)
        {
            var f = System.IO.Path.Combine(folder, (i == 1 ? b : b + "_" + i) + ".json");
            if (!File.Exists(f)) return f;
            if (Load(f, "library") is { } existing && existing.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) return f;
        }
    }

    /// <summary>Plain characters for game text: curly quotes, long dashes and the ellipsis character (boxes in Skyrim's fonts).</summary>
    public static string PlainText(string s) => s
        .Replace('\u2018', '\'').Replace('\u2019', '\'').Replace('\u201A', '\'').Replace('\u2032', '\'')
        .Replace('\u201C', '"').Replace('\u201D', '"').Replace('\u201E', '"').Replace('\u2033', '"')
        .Replace('\u2013', '-').Replace('\u2014', '-').Replace('\u2212', '-').Replace("\u2026", "...").Replace('\u00A0', ' ');

    /// <summary>An editable copy: the same JSON (every field kept) with its own pack.id and name, numbered as the original.</summary>
    public static DdfPack MakeCopy(DdfPack original, string newId, string newName, string path)
    {
        if (original.Type is not ("dialogue" or "")) throw new InvalidOperationException("Only dialogue packs can be copied.");
        var root = (JsonObject)original.Root.DeepClone();
        var pk = (JsonObject)root["pack"]!;
        pk["id"] = newId;
        pk["name"] = newName;
        var copy = Reread(root, path, "copy", original.Id, new());
        copy.Numbers = RenumberKeeping(copy, new());
        return copy;
    }

    private static DdfPack Reread(JsonObject root, string path, string origin, string copiedFrom, Dictionary<string, int> numbers)
    {
        var p = Parse(root.ToJsonString(), path, origin) ?? throw new InvalidOperationException("The pack couldn't be read back.");
        p.CopiedFrom = copiedFrom;
        p.Numbers = RenumberKeeping(p, numbers);
        return p;
    }

    /// <summary>A change to a copy, made on a clone: the copy passed in stays as it was (so a failed save changes nothing).</summary>
    private static DdfPack Edit(DdfPack copy, Action<JsonObject> change)
    {
        RequireCopy(copy);
        var root = (JsonObject)copy.Root.DeepClone();
        change(root);
        return Reread(root, copy.Path, "copy", copy.CopiedFrom, copy.Numbers);
    }

    public static string Serialize(DdfPack p) => p.Root.ToJsonString(WriteOptions);

    private static JsonObject? FindEntry(JsonObject root, string entryId, out JsonArray? array, out JsonObject? topic)
    {
        array = null; topic = null;
        foreach (var (name, value) in root)
        {
            if (Reserved.Contains(name) || value is not JsonObject t) continue;
            foreach (var key in LineArrays.Append("pairs"))
                if (t[key] is JsonArray arr)
                    foreach (var item in arr)
                        if (item is JsonObject o && Str(o["id"]).Trim() == entryId) { array = arr; topic = t; return o; }
        }
        return null;
    }

    private static bool IsPairEntry(JsonObject o, JsonArray? arr, JsonObject? topic) =>
        topic != null && arr != null && topic["pairs"] == arr;

    /// <summary>Changes the text of a line, or of a pair's question or answer. Only for copies. Curly quotes and dashes become plain ones.</summary>
    public static DdfPack SetText(DdfPack copy, string entryId, string part, string text)
    {
        text = PlainText(text).Trim();
        if (text.Length == 0) throw new InvalidOperationException("A line needs its text.");
        return Edit(copy, root =>
        {
            var o = FindEntry(root, entryId, out var arr, out var topic) ?? throw new InvalidOperationException("That line isn't in the pack.");
            bool pair = IsPairEntry(o, arr, topic);
            if (pair && part is not ("question" or "answer")) throw new InvalidOperationException("That entry is a pair: change its question or its answer.");
            if (!pair && part != "line") throw new InvalidOperationException("That entry is a line, not a pair: it has no question or answer.");
            o[part switch { "question" => "question", "answer" => "answer", _ => "text" }] = text;
        });
    }

    private static string NewEntryId(JsonObject root)
    {
        var known = ReadTopics(root).SelectMany(t => t.Entries).Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        string id;
        do id = "ddf.studio." + Projects.NewId.Short(10); while (known.Contains(id));
        return id;
    }

    /// <summary>Adds a line to a topic of a copy. Returns the copy and the new line's ID.</summary>
    public static (DdfPack Pack, string Id) AddLine(DdfPack copy, string topic, string speaker, string mouth, string text)
    {
        text = PlainText(text).Trim();
        if (text.Length == 0) throw new InvalidOperationException("Write the new line's text first.");
        string id = "";
        var p = Edit(copy, root =>
        {
            if (Reserved.Contains(topic) || root[topic] is not JsonObject t) throw new InvalidOperationException("That topic isn't in the pack.");
            if (t["lines"] is not JsonArray arr) { arr = new JsonArray(); t["lines"] = arr; }
            id = NewEntryId(root);
            arr.Add(new JsonObject { ["id"] = id, ["speaker"] = speaker.Length > 0 ? speaker : "target", ["mouthOccupied"] = mouth.Length > 0 ? mouth : "free", ["text"] = text });
        });
        return (p, id);
    }

    /// <summary>Adds a question-and-answer pair to a topic of a copy. Returns the copy and the new pair's ID.</summary>
    public static (DdfPack Pack, string Id) AddPair(DdfPack copy, string topic, string questionSpeaker, string question, string answerSpeaker, string answer, string mouth = "free")
    {
        question = PlainText(question).Trim(); answer = PlainText(answer).Trim();
        if (question.Length == 0 || answer.Length == 0) throw new InvalidOperationException("Write the question and the answer first.");
        string id = "";
        var p = Edit(copy, root =>
        {
            if (Reserved.Contains(topic) || root[topic] is not JsonObject t) throw new InvalidOperationException("That topic isn't in the pack.");
            if (t["pairs"] is not JsonArray arr) { arr = new JsonArray(); t["pairs"] = arr; }
            id = NewEntryId(root);
            arr.Add(new JsonObject
            {
                ["id"] = id, ["questionSpeaker"] = questionSpeaker.Length > 0 ? questionSpeaker : "actor", ["questionMouthOccupied"] = mouth, ["question"] = question,
                ["answerSpeaker"] = answerSpeaker.Length > 0 ? answerSpeaker : "target", ["answerMouthOccupied"] = mouth, ["answer"] = answer,
            });
        });
        return (p, id);
    }

    /// <summary>Removes a line or a pair from a copy.</summary>
    public static DdfPack RemoveEntry(DdfPack copy, string entryId) => Edit(copy, root =>
    {
        var o = FindEntry(root, entryId, out var arr, out _) ?? throw new InvalidOperationException("That line isn't in the pack.");
        arr!.Remove(o);
    });

    /// <summary>
    /// Puts an entry of the original back into the copy (removed by mistake): into the same topic, at the place it has in
    /// the original as far as the copy allows. The copy keeps every other change, and the entry keeps its file number.
    /// </summary>
    public static DdfPack RestoreEntry(DdfPack copy, DdfPack original, string entryId) => Edit(copy, root =>
    {
        if (FindEntry(root, entryId, out _, out _) != null) throw new InvalidOperationException("That line is in your copy already.");
        var src = FindEntry(original.Root, entryId, out var srcArr, out var srcTopic) ?? throw new InvalidOperationException("That line isn't in the original pack.");
        var topicName = original.Root.First(kv => kv.Value == srcTopic).Key;
        var arrayName = srcTopic!.First(kv => kv.Value == srcArr).Key;
        if (root[topicName] is not JsonObject t)
        {
            // The whole topic is gone from the copy: it comes back with only this entry.
            t = (JsonObject)srcTopic.DeepClone();
            foreach (var key in LineArrays.Append("pairs")) if (t[key] is JsonArray) t[key] = new JsonArray();
            root[topicName] = t;
        }
        if (t[arrayName] is not JsonArray dest) { dest = new JsonArray(); t[arrayName] = dest; }
        // After the entry that comes before it in the original, if the copy still has it.
        int at = 0;
        int idx = srcArr!.IndexOf(src);
        for (int i = idx - 1; i >= 0; i--)
        {
            var prevId = Str((srcArr[i] as JsonObject)?["id"]);
            int pos = -1;
            for (int k = 0; k < dest.Count; k++) if (Str((dest[k] as JsonObject)?["id"]) == prevId) { pos = k; break; }
            if (pos >= 0) { at = pos + 1; break; }
        }
        dest.Insert(Math.Min(at, dest.Count), src.DeepClone());
    });

    /// <summary>Entries of the original that the copy doesn't have (removed lines), with their topic.</summary>
    public static List<(string Topic, DdfEntry Entry)> Missing(DdfPack copy, DdfPack original)
    {
        var have = ReadTopics(copy.Root).SelectMany(t => t.Entries).Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        return original.Topics.SelectMany(t => t.Entries.Where(e => !have.Contains(e.Id)).Select(e => (t.Name, e))).ToList();
    }

    private static void RequireCopy(DdfPack p)
    {
        if (p.Origin != "copy") throw new InvalidOperationException("Original packs aren't changed. Make your own copy of the pack first.");
    }

    // ------------------------------------------------------------------ export helpers

    /// <summary>
    /// The text without DDF's placeholders ({partnerName}): DDF puts the name into the subtitle, but a recorded file can't
    /// say a name, so audio, lip sync and file names leave it out, as the official packs do.
    /// </summary>
    public static string WithoutPlaceholders(string text)
    {
        var t = Regex.Replace(text, @"\s*\{[^{}]*\}", "");
        t = Regex.Replace(t, @"\s+([,.!?;:])", "$1");
        t = Regex.Replace(t, @"([,;:])(?=[.!?])", "");
        t = Regex.Replace(t, @"([,;:])\s*[,;:]", "$1");
        t = Regex.Replace(t, @"^[\s,;:]+", "");
        return Regex.Replace(t, @"\s{2,}", " ").Trim();
    }

    /// <summary>Accented letters as plain ones (é → e, ß → ss) so file names keep their words.</summary>
    public static string Ascii(string s)
    {
        var d = s.Replace("ß", "ss").Replace("æ", "ae").Replace("Æ", "AE").Replace("ø", "o").Replace("Ø", "O").Replace("œ", "oe").Replace("Œ", "OE").Replace("þ", "th").Replace("ð", "d").Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var c in d) if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>"0001_You_feel_so_good" from a number and the line's text (its first four words, spaces as _, placeholders left out).</summary>
    public static string FileStem(int number, string text)
    {
        var words = Regex.Replace(Ascii(PlainText(WithoutPlaceholders(text))), @"[^A-Za-z0-9'.,!\- ]", "")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(4);
        var w = string.Join("_", words);
        if (w.Length > 40) w = w[..40];
        w = w.TrimEnd('.', ' ');
        return number.ToString("0000", CultureInfo.InvariantCulture) + (w.Length > 0 ? "_" + w : "");
    }

    /// <summary>The voice field for a part and gender: voiceFemale, questionVoiceMale, answerVoiceTypes…</summary>
    public static string VoiceField(string part, string kind) => part switch
    {
        "question" => "questionVoice" + kind,
        "answer" => "answerVoice" + kind,
        _ => "voice" + kind,
    };

    /// <summary>A voice pack JSON: the pack header and the voice of each entry.</summary>
    public static JsonObject VoicePack(string id, string name, string targetPack, string? voiceProfile, JsonObject overrides)
    {
        var pk = new JsonObject { ["id"] = id, ["name"] = name, ["type"] = "voice" };
        if (!string.IsNullOrEmpty(voiceProfile)) pk["voiceProfile"] = voiceProfile;
        pk["targetPack"] = targetPack;
        return new JsonObject { ["pack"] = pk, ["DISABLED"] = false, ["voiceOverrides"] = overrides };
    }

    /// <summary>A template path of an NPC voice file for one slot (with [VOICE_TYPE] in it), or null.</summary>
    public static string? TemplatePath(DdfPack template, string entryId, string part)
    {
        if (template.Root["voiceOverrides"] is not JsonObject vo || vo[entryId] is not JsonObject o) return null;
        return o[VoiceField(part, "Types")] is JsonObject m ? Str(m["[VOICE_TYPE]"]) is { Length: > 0 } s ? s : null : null;
    }

    /// <summary>The audio path (relative to Data\Sound) a voice pack gives a slot, for a gender (female | male | both) or a voice type.</summary>
    public static string? VoicePath(JsonObject overrides, string entryId, string part, string gender, IReadOnlyList<string> voiceTypes)
    {
        if (overrides[entryId] is not JsonObject o) return null;
        var order = gender == "male" ? new[] { "Male", "", "Female" } : new[] { "Female", "", "Male" };
        foreach (var k in order) if (Str(o[VoiceField(part, k)]) is { Length: > 0 } s) return s;
        if (o[VoiceField(part, "Types")] is JsonObject vt)
        {
            foreach (var t in voiceTypes) if (Str(vt[t]) is { Length: > 0 } s) return s;
            if (voiceTypes.Count > 0 && Str(vt["[VOICE_TYPE]"]) is { Length: > 0 } tpl) return tpl.Replace("[VOICE_TYPE]", voiceTypes[0]);
        }
        return null;
    }
}
