using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbvoStudio.Core.Plugins;

namespace DbvoStudio.Core.Grunts;

/// <summary>A record reference in an OStim voice-set JSON: the plugin's file name and its own form ID.</summary>
public sealed record OStimFormRef(string Mod, uint Id)
{
    public JsonObject ToJson(string? comment = null)
    {
        var o = new JsonObject { ["mod"] = Mod, ["formid"] = "0x" + Id.ToString("X") };
        if (!string.IsNullOrEmpty(comment)) o["comment"] = comment;
        return o;
    }
    public bool Same(OStimFormRef o) => Mod.Equals(o.Mod, StringComparison.OrdinalIgnoreCase) && Id == o.Id;
    public override string ToString() => $"{Mod}|{Id:X}";
}

/// <summary>What goes into the plugin: the voice type, the sound groups with their files, the dialogue groups with their lines.</summary>
public sealed class OStimBuildSpec
{
    public required string PluginFile { get; init; }
    public required string VoiceTypeEditorId { get; init; }
    public bool Female { get; init; } = true;
    public required string Prefix { get; init; }
    public string QuestName { get; init; } = "";
    public string Description { get; init; } = "";
    /// <summary>The project's form IDs by what they are for (kept and added to; see OStimExportSettings.Ids).</summary>
    public Dictionary<string, uint> Ids { get; init; } = new();
    public List<(GruntEventDef Ev, OStimCatalog.Condition Cond, List<string> Files)> Sounds { get; } = new();
    public List<(GruntEventDef Ev, OStimCatalog.Condition Cond, List<(string LineId, string Text)> Lines)> Dialogue { get; } = new();
}

/// <summary>The written plugin and the form IDs (local, 0x800 and up) the voice-set JSON and the .fuz names need.</summary>
public sealed class OStimBuilt
{
    public byte[] Bytes { get; set; } = Array.Empty<byte>();
    public List<string> Masters { get; } = new();
    public uint VoiceType { get; set; }
    public uint Quest { get; set; }
    public string QuestEditorId { get; set; } = "";
    public Dictionary<string, uint> Sounds { get; } = new();
    public Dictionary<string, (uint Id, string EditorId)> Topics { get; } = new();
    /// <summary>By "eventId|lineId".</summary>
    public Dictionary<string, uint> Infos { get; } = new();
    /// <summary>The condition perks (own excitement perks, or OStim.esp's) by condition ID.</summary>
    public Dictionary<string, OStimFormRef> Perks { get; } = new();
    public int Records { get; set; }
}

/// <summary>
/// Writes the ESL of an OStim voice set (a voice type, sound descriptors, condition perks, a start-game-enabled quest with a
/// topic per dialogue group and an INFO per line), its voice-set JSON and its SEQ file, and names the dialogue .fuz files the
/// way the game and OStim look for them. Records are this tool's own; their layout follows the CK's (as Naughty Voices,
/// NaughtyHulda and Mad Catter's OStim Voices have them).
/// </summary>
public static class OStimPlugin
{
    public const int MaxRecords = 2048; // an ESL's own records: local IDs 0x800 to 0xFFF
    public static readonly string[] MastersList = { "Skyrim.esm", OStimCatalog.OStimPlugin };
    // Condition functions (CTDA function index)
    public const ushort GetFactionRank = OStimCatalog.Fn.GetFactionRank, GetInFaction = OStimCatalog.Fn.GetInFaction, GetIsVoiceType = OStimCatalog.Fn.GetIsVoiceType;
    private const uint SndrStandard = 0x1EEF540A;

    // ------------------------------------------------------------------ plugin

    public static OStimBuilt Build(OStimBuildSpec s)
    {
        var b = new OStimBuilt();
        b.Masters.AddRange(MastersList);
        uint own = (uint)b.Masters.Count << 24, ostim = 1u << 24;
        // Form IDs: the ones the project kept from earlier exports, new ones after the highest ever given (removed items keep
        // theirs until the project is renumbered), so an update keeps every ID and .fuz name.
        var ids = s.Ids;
        uint next = Math.Max(0x800u, ids.Count == 0 ? 0x800u : ids.Values.Max() + 1);
        uint Id(string key)
        {
            if (ids.TryGetValue(key, out var v)) return v;
            ids[key] = next;
            return next++;
        }
        var used = new List<uint>();
        uint Use(string key) { var v = Id(key); used.Add(v); return v; }
        b.VoiceType = Use("vt");
        b.Quest = Use("quest");
        b.QuestEditorId = s.Prefix + "OStimDialogue";
        // Editor IDs and what each is for, to name both sides of a clash in plain words.
        var edids = new List<(string Edid, string What)> { (s.VoiceTypeEditorId, "the voice type"), (b.QuestEditorId, "the quest") };

        // Condition perks: the excitement steps the sound groups use (OStim.esp's perks are used as they are). Dialogue lines
        // carry no step condition of their own: the voice set's entry (its perk) gates the topic, so the fallback topic can play.
        var perks = new List<(uint Id, string Edid, List<byte[]> Ctda)>();
        foreach (var c in s.Sounds.Select(x => x.Cond).Concat(s.Dialogue.Select(x => x.Cond)).DistinctBy(c => c.Id).OrderBy(c => c.Id, StringComparer.Ordinal))
        {
            if (c.OStimPerk != 0) { b.Perks[c.Id] = new OStimFormRef(OStimCatalog.OStimPlugin, c.OStimPerk); continue; }
            if (c.Step == 0 && c.Checks is not { Length: > 0 }) continue;
            var id = Use("perk:" + c.Id);
            var edid = c.Step > 0 ? $"{s.Prefix}Excitement{c.Step}" : $"{s.Prefix}Cond{Edid(c.Id)}";
            perks.Add((id, edid, c.Step > 0
                ? OStimCatalog.StepRange(c.Step).Select(r => Ctda(r.Op, r.Value, GetFactionRank, ostim | OStimCatalog.ExcitementFaction)).ToList()
                : c.Checks!.Select(k => CtdaOf(k, b.Masters)).ToList()));
            edids.Add((edid, $"the condition \"{c.Label}\""));
            b.Perks[c.Id] = new OStimFormRef(s.PluginFile, id);
        }

        var sounds = new List<(uint Id, string Edid, List<string> Files)>();
        foreach (var (ev, _, files) in s.Sounds)
        {
            var id = Use("sndr:" + ev.Id);
            var edid = $"{s.Prefix}{Edid(ev.Folder)}SD";
            sounds.Add((id, edid, files));
            edids.Add((edid, $"the sound group \"{ev.Label}\""));
            b.Sounds[ev.Id] = id;
        }

        var topics = new List<(uint Id, string Edid, uint Branch, string BranchEdid, List<(uint Id, string Edid, string Text, List<byte[]> Ctda)> Infos)>();
        foreach (var (ev, _, lines) in s.Dialogue)
        {
            var tid = Use("dial:" + ev.Id);
            var bid = Use("dlbr:" + ev.Id);
            var tedid = $"{s.Prefix}{Edid(ev.Folder)}";
            b.Topics[ev.Id] = (tid, tedid);
            edids.Add((tedid, $"the dialogue group \"{ev.Label}\""));
            edids.Add((tedid + "Branch", $"the dialogue group \"{ev.Label}\" (its branch)"));
            var infos = new List<(uint, string, string, List<byte[]>)>();
            int n = 1;
            foreach (var (lineId, text) in lines)
            {
                var iid = Use("info:" + ev.Id + "|" + lineId);
                // AND conditions only: OStim 7.5.2a doesn't handle OR groups when it picks a line for the player or a set voice.
                var ctda = new List<byte[]> { Ctda("==", 1, GetIsVoiceType, own | b.VoiceType) };
                var iedid = $"{tedid}_{n++:D3}";
                infos.Add((iid, iedid, text, ctda));
                edids.Add((iedid, $"a line of \"{ev.Label}\""));
                b.Infos[ev.Id + "|" + lineId] = iid;
            }
            topics.Add((tid, tedid, bid, tedid + "Branch", infos));
        }
        foreach (var g in edids.GroupBy(x => x.Edid, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            throw new InvalidOperationException($"Two records would have the editor ID {g.Key}: {string.Join(" and ", g.Select(x => x.What).Distinct())}. Change the voice type's editor ID ({GruntService.SetupOstim}) or rename the group.");
        b.Records = used.Count;
        if (b.Records > MaxRecords) throw new InvalidOperationException($"The plugin would have {b.Records} records; an ESL holds {MaxRecords} at most. Split the voice or use fewer lines.");
        if (used.Max() > 0xFFF) throw new InvalidOperationException($"The plugin's form IDs have run past 0xFFF (an ESL's last), because removed lines and groups keep theirs. Renumber the form IDs ({GruntService.SetupOstim}); the dialogue files get new names then.");
        next = used.Max() + 1;

        // Groups in the game's order: DIAL, QUST, PERK, VTYP, DLBR, SNDR.
        int groups = 0;
        using var body = new MemoryStream();
        if (topics.Count > 0)
        {
            using var g = new MemoryStream();
            foreach (var t in topics)
            {
                WriteRecord(g, "DIAL", own | t.Id, new()
                {
                    Sub("EDID", Z(t.Edid)),
                    Sub("PNAM", BitConverter.GetBytes(50f)),
                    Sub("BNAM", BitConverter.GetBytes(own | t.Branch)), // its branch, as the CK makes one for every custom topic
                    Sub("QNAM", BitConverter.GetBytes(own | b.Quest)),
                    Sub("DATA", new byte[] { 0, 0, 0, 0 }), // topic category 0, subtype Custom
                    Sub("SNAM", "CUST"u8.ToArray()),
                    Sub("TIFC", BitConverter.GetBytes((uint)t.Infos.Count)),
                });
                if (t.Infos.Count == 0) continue;
                using var kids = new MemoryStream();
                uint prev = 0;
                foreach (var i in t.Infos)
                {
                    var subs = new List<Subrecord>
                    {
                        Sub("EDID", Z(i.Edid)),
                        Sub("ENAM", new byte[] { 0x02, 0, 0, 0 }), // Random; no reset hours
                        Sub("PNAM", BitConverter.GetBytes(prev == 0 ? 0 : own | prev)),
                        Sub("CNAM", new byte[] { 0 }),
                        Sub("TRDT", Trdt()),
                        Sub("NAM1", Z(i.Text)),
                        Sub("NAM2", Z("")),
                        Sub("NAM3", Z("")),
                    };
                    subs.AddRange(i.Ctda.Select(c => Sub("CTDA", c)));
                    WriteRecord(kids, "INFO", own | i.Id, subs);
                    prev = i.Id;
                }
                WriteGroup(g, BitConverter.GetBytes(own | t.Id), 7, kids.ToArray());
                groups++;
            }
            WriteGroup(body, "DIAL"u8.ToArray(), 0, g.ToArray());
            groups++;
        }
        {
            using var g = new MemoryStream();
            var dnam = new byte[12];
            dnam[0] = 0x11; // Start Game Enabled (and the flag the CK sets with it)
            dnam[2] = 50;   // priority
            dnam[3] = 0xFF;
            WriteRecord(g, "QUST", own | b.Quest, new()
            {
                Sub("EDID", Z(b.QuestEditorId)),
                Sub("FULL", Z(s.QuestName.Length > 0 ? s.QuestName : b.QuestEditorId)),
                Sub("DNAM", dnam),
                Sub("NEXT", Array.Empty<byte>()),
                Sub("ANAM", new byte[4]),
            });
            WriteGroup(body, "QUST"u8.ToArray(), 0, g.ToArray());
            groups++;
        }
        if (perks.Count > 0)
        {
            using var g = new MemoryStream();
            foreach (var pk in perks)
            {
                var subs = new List<Subrecord> { Sub("EDID", Z(pk.Edid)), Sub("DESC", Z("")) };
                subs.AddRange(pk.Ctda.Select(c => Sub("CTDA", c)));
                subs.Add(Sub("DATA", new byte[] { 0, 0, 1, 1, 0 })); // not a trait, level 0, 1 rank, playable, not hidden (as Naughty Voices' condition perks)
                WriteRecord(g, "PERK", own | pk.Id, subs);
            }
            WriteGroup(body, "PERK"u8.ToArray(), 0, g.ToArray());
            groups++;
        }
        {
            using var g = new MemoryStream();
            WriteRecord(g, "VTYP", own | b.VoiceType, new() { Sub("EDID", Z(s.VoiceTypeEditorId)), Sub("DNAM", new[] { (byte)(s.Female ? 3 : 1) }) });
            WriteGroup(body, "VTYP"u8.ToArray(), 0, g.ToArray());
            groups++;
        }
        if (topics.Count > 0)
        {
            // A branch per topic (QNAM quest, TNAM 0 = normal, DNAM no flags, SNAM its starting topic), as Naughty Voices' are.
            using var g = new MemoryStream();
            foreach (var t in topics)
                WriteRecord(g, "DLBR", own | t.Branch, new()
                {
                    Sub("EDID", Z(t.BranchEdid)),
                    Sub("QNAM", BitConverter.GetBytes(own | b.Quest)),
                    Sub("TNAM", new byte[4]),
                    Sub("DNAM", new byte[4]),
                    Sub("SNAM", BitConverter.GetBytes(own | t.Id)),
                });
            WriteGroup(body, "DLBR"u8.ToArray(), 0, g.ToArray());
            groups++;
        }
        if (sounds.Count > 0)
        {
            using var g = new MemoryStream();
            foreach (var sd in sounds)
            {
                var subs = new List<Subrecord>
                {
                    Sub("EDID", Z(sd.Edid)),
                    Sub("CNAM", BitConverter.GetBytes(SndrStandard)),
                    Sub("GNAM", BitConverter.GetBytes(ostim | OStimCatalog.SoundCategory)),
                };
                subs.AddRange(sd.Files.Select(f => Sub("ANAM", Z(f))));
                subs.Add(Sub("ONAM", BitConverter.GetBytes(ostim | OStimCatalog.SoundOutputModel)));
                subs.Add(Sub("LNAM", new byte[4]));
                subs.Add(Sub("BNAM", new byte[] { 0, 0, 0x80, 0, 0, 0 })); // no frequency shift or variance, priority 128
                WriteRecord(g, "SNDR", own | sd.Id, subs);
            }
            WriteGroup(body, "SNDR"u8.ToArray(), 0, g.ToArray());
            groups++;
        }

        using var outStream = new MemoryStream();
        var hedr = new byte[12];
        BitConverter.GetBytes(1.70f).CopyTo(hedr, 0); // 1.70: loaded by every runtime (1.71 needs a newer game)
        BitConverter.GetBytes((uint)(b.Records + groups)).CopyTo(hedr, 4);
        BitConverter.GetBytes(next).CopyTo(hedr, 8);
        var hsubs = new List<Subrecord> { Sub("HEDR", hedr), Sub("CNAM", Z("DBVO Studio")), Sub("SNAM", Z(s.Description)) };
        foreach (var m in b.Masters) { hsubs.Add(Sub("MAST", Z(m))); hsubs.Add(Sub("DATA", new byte[8])); }
        hsubs.Add(Sub("INTV", BitConverter.GetBytes(1u)));
        WriteRecordRaw(outStream, "TES4", 0, PluginFile.HeaderFlagLight, hsubs);
        body.Position = 0;
        body.CopyTo(outStream);
        b.Bytes = outStream.ToArray();
        return b;
    }

    /// <summary>An editor ID part from a group's folder: letters and digits, first one upper case.</summary>
    public static string Edid(string folder)
    {
        var s = new string((folder ?? "").Where(char.IsAsciiLetterOrDigit).ToArray());
        return s.Length == 0 ? "Group" : char.ToUpperInvariant(s[0]) + s[1..];
    }

    private static byte[] Trdt()
    {
        var t = new byte[24];
        BitConverter.GetBytes(0u).CopyTo(t, 0);   // emotion: neutral
        BitConverter.GetBytes(50u).CopyTo(t, 4);  // emotion value
        t[12] = 1;                                // response number
        t[20] = 1;                                // use emotion animation
        return t;
    }

    /// <summary>A condition's test as a CTDA: its form parameter with the master index of its plugin in this plugin's masters.</summary>
    public static byte[] CtdaOf(OStimCatalog.Check k, IList<string> masters)
    {
        uint param = k.Param;
        if (k.Mod.Length > 0)
        {
            int m = masters.ToList().FindIndex(x => x.Equals(k.Mod, StringComparison.OrdinalIgnoreCase));
            if (m < 0) throw new InvalidOperationException($"A condition names a form of {k.Mod}, which isn't a master of the plugin.");
            param = ((uint)m << 24) | (k.Param & 0xFFFFFF);
        }
        return Ctda(k.Op, k.Value, k.Function, param, k.Or, k.OnPartner ? 1u : 0u);
    }

    /// <summary>One condition (CTDA, 32 bytes): comparison, value, function, first parameter, run on the subject (0) or the target (1).</summary>
    public static byte[] Ctda(string op, double value, ushort function, uint param1, bool or = false, uint runOn = 0)
    {
        int code = op switch { "==" => 0, "!=" => 1, ">" => 2, ">=" => 3, "<" => 4, "<=" => 5, _ => throw new ArgumentException("Unknown operator " + op) };
        var d = new byte[32];
        d[0] = (byte)((code << 5) | (or ? 1 : 0));
        BitConverter.GetBytes((float)value).CopyTo(d, 4);
        BitConverter.GetBytes(function).CopyTo(d, 8);
        BitConverter.GetBytes(param1).CopyTo(d, 12);
        BitConverter.GetBytes(runOn).CopyTo(d, 20);
        BitConverter.GetBytes(-1).CopyTo(d, 28);
        return d;
    }

    /// <summary>A condition read back: (operator, value, function, parameter, OR, run on).</summary>
    public static (string Op, float Value, ushort Function, uint Param, bool Or, uint RunOn) ReadCtda(byte[] d)
    {
        var op = (d[0] >> 5) switch { 0 => "==", 1 => "!=", 2 => ">", 3 => ">=", 4 => "<", 5 => "<=", _ => "?" };
        return (op, BitConverter.ToSingle(d, 4), BitConverter.ToUInt16(d, 8), BitConverter.ToUInt32(d, 12), (d[0] & 1) != 0, BitConverter.ToUInt32(d, 20));
    }

    private static Subrecord Sub(string t, byte[] d) => new(t, d);
    private static byte[] Z(string s) => FixPluginWriter.ZString(s);

    private static void WriteRecord(Stream s, string sig, uint formId, List<Subrecord> subs) => WriteRecordRaw(s, sig, formId, 0, subs);

    private static void WriteRecordRaw(Stream s, string sig, uint formId, uint flags, List<Subrecord> subs)
    {
        using var data = new MemoryStream();
        Subrecord.Write(data, subs);
        var d = data.ToArray();
        foreach (char c in sig) s.WriteByte((byte)c);
        s.Write(BitConverter.GetBytes((uint)d.Length));
        s.Write(BitConverter.GetBytes(flags));
        s.Write(BitConverter.GetBytes(formId));
        s.Write(new byte[4]);
        s.Write(BitConverter.GetBytes((ushort)44)); // form version (SSE)
        s.Write(new byte[2]);
        s.Write(d);
    }

    private static void WriteGroup(Stream s, byte[] label, int type, byte[] contents)
    {
        foreach (char c in "GRUP") s.WriteByte((byte)c);
        s.Write(BitConverter.GetBytes((uint)(24 + contents.Length)));
        s.Write(label);
        s.Write(BitConverter.GetBytes(type));
        s.Write(new byte[8]);
        s.Write(contents);
    }

    // ------------------------------------------------------------------ read back

    public static readonly HashSet<string> Signatures = new() { "VTYP", "PERK", "SNDR", "QUST", "DIAL", "INFO", "DLBR" };

    /// <summary>
    /// Reads the written plugin back with the app's own reader and checks it: ESL flag, masters, local IDs, unique editor IDs,
    /// every reference, every condition, topics and their lines, sound files. Empty = fine.
    /// </summary>
    public static List<string> Validate(byte[] bytes, OStimBuilt built, OStimBuildSpec spec)
    {
        var problems = new List<string>();
        var tmp = Path.Combine(Path.GetTempPath(), "dbvo-ostim-" + Guid.NewGuid().ToString("N")[..8] + ".esp");
        try
        {
            File.WriteAllBytes(tmp, bytes);
            var pf = PluginFile.Read(tmp, Signatures);
            if (!pf.IsLight) problems.Add("The plugin isn't ESL-flagged.");
            if (!pf.Masters.SequenceEqual(MastersList)) problems.Add("Its masters aren't " + string.Join(", ", MastersList) + ".");
            uint own = (uint)pf.Masters.Count;
            var byId = new Dictionary<uint, PluginRecord>();
            foreach (var r in pf.Records)
            {
                if (r.FormId >> 24 != own) problems.Add($"{r.Signature} {r.FormId:X8} isn't one of the plugin's own records.");
                var local = r.FormId & 0xFFFFFF;
                if (local is < 0x800 or > 0xFFF) problems.Add($"{r.Signature} {r.FormId:X8} is outside the ESL range (0x800 to 0xFFF).");
                if (!byId.TryAdd(r.FormId, r)) problems.Add($"Form ID {r.FormId:X8} is used twice.");
            }
            foreach (var g in pf.Records.Where(r => r.EditorId != null).GroupBy(r => r.EditorId!, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
                problems.Add($"The editor ID {g.Key} is used twice.");
            if (pf.Records.Count != built.Records) problems.Add($"{pf.Records.Count} records read back, {built.Records} written.");
            var hedr = pf.HeaderSubrecords.FirstOrDefault(x => x.Type == "HEDR");
            if (hedr == null || BitConverter.ToUInt32(hedr.Data, 8) <= pf.Records.Select(r => r.FormId & 0xFFFFFF).DefaultIfEmpty(0x7FFu).Max()) problems.Add("The header's next form ID isn't above every record.");
            bool Own(uint id, string sig) => byId.TryGetValue(id, out var r) && r.Signature == sig;
            uint ostimMaster = 1;
            foreach (var r in pf.Records)
            {
                var ctdas = r.Subrecords.Where(x => x.Type == "CTDA").ToList();
                bool perk = r.Signature == "PERK";
                for (int ci = 0; ci < ctdas.Count; ci++)
                {
                    var c = ctdas[ci];
                    if (c.Data.Length != 32) { problems.Add($"{r.EditorId}: a condition isn't 32 bytes."); continue; }
                    var (op, _, fn, prm, or, runOn) = ReadCtda(c.Data);
                    // A perk is checked by the game (OR works, Target = the partner); a line by OStim itself (AND only, the speaker).
                    if (or && (!perk || ci == ctdas.Count - 1)) problems.Add($"{r.EditorId}: an OR condition where it can't be (only inside a condition perk, never last).");
                    if (op == "?") problems.Add($"{r.EditorId}: a condition has no valid comparison.");
                    if (runOn != 0 && !(perk && runOn == 1)) problems.Add($"{r.EditorId}: a condition runs on something other than the voiced actor or its partner.");
                    if (fn == GetIsVoiceType && !Own(prm, "VTYP")) problems.Add($"{r.EditorId}: GetIsVoiceType doesn't point at the plugin's voice type.");
                    if (fn == GetFactionRank && prm >> 24 != ostimMaster) problems.Add($"{r.EditorId}: GetFactionRank doesn't point at one of OStim's factions.");
                    if (perk ? !OStimCatalog.Fn.InPerks.Contains(fn) : fn != GetIsVoiceType) problems.Add($"{r.EditorId}: an unexpected condition function ({fn}).");
                    if ((fn is OStimCatalog.Fn.GetInFaction or OStimCatalog.Fn.HasKeyword or OStimCatalog.Fn.LocationHasKeyword or OStimCatalog.Fn.GetIsReference) && prm >> 24 > ostimMaster)
                        problems.Add($"{r.EditorId}: a condition names a form of a plugin that isn't a master.");
                }
                switch (r.Signature)
                {
                    case "SNDR":
                        if (r.Get("CNAM") is not { } cn || BitConverter.ToUInt32(cn.Data) != SndrStandard) problems.Add($"{r.EditorId}: not a standard sound descriptor.");
                        if (r.Get("GNAM") is not { } gn || BitConverter.ToUInt32(gn.Data) != (ostimMaster << 24 | OStimCatalog.SoundCategory)) problems.Add($"{r.EditorId}: its category isn't OStim's actor category.");
                        if (r.Get("ONAM") is not { } on || BitConverter.ToUInt32(on.Data) != (ostimMaster << 24 | OStimCatalog.SoundOutputModel)) problems.Add($"{r.EditorId}: its output model isn't OStim's.");
                        if (!r.Subrecords.Any(x => x.Type == "ANAM")) problems.Add($"{r.EditorId}: no sound files.");
                        break;
                    case "DIAL":
                        if (r.Get("QNAM") is not { } q || !Own(BitConverter.ToUInt32(q.Data), "QUST")) problems.Add($"{r.EditorId}: the topic doesn't belong to the plugin's quest.");
                        if (r.Get("BNAM") is not { } bn || !Own(BitConverter.ToUInt32(bn.Data), "DLBR")) problems.Add($"{r.EditorId}: the topic has no branch of the plugin.");
                        var kids = pf.Records.Count(x => x.Signature == "INFO" && x.ParentTopic == r.FormId);
                        if (r.Get("TIFC") is not { } tc || BitConverter.ToUInt32(tc.Data) != kids) problems.Add($"{r.EditorId}: its line count ({kids}) doesn't match.");
                        break;
                    case "INFO":
                        if (r.ParentTopic is not { } pt || !Own(pt, "DIAL")) problems.Add($"{r.EditorId}: the line isn't inside one of the plugin's topics.");
                        if (r.Get("NAM1") is not { } t || PluginRecord.ZString(t.Data).Trim().Length == 0) problems.Add($"{r.EditorId}: the line has no text.");
                        if (!r.Subrecords.Any(x => x.Type == "CTDA" && BitConverter.ToUInt16(x.Data, 8) == GetIsVoiceType)) problems.Add($"{r.EditorId}: no GetIsVoiceType condition.");
                        if (r.Get("ENAM") is not { } en || (en.Data[0] & 2) == 0) problems.Add($"{r.EditorId}: not flagged Random.");
                        break;
                    case "DLBR":
                        if (r.Get("QNAM") is not { } bq || !Own(BitConverter.ToUInt32(bq.Data), "QUST")) problems.Add($"{r.EditorId}: the branch doesn't belong to the plugin's quest.");
                        if (r.Get("SNAM") is not { } bs || !Own(BitConverter.ToUInt32(bs.Data), "DIAL")) problems.Add($"{r.EditorId}: the branch's starting topic isn't one of the plugin's topics.");
                        break;
                    case "QUST":
                        if (r.Get("DNAM") is not { } dn || (dn.Data[0] & 1) == 0) problems.Add($"{r.EditorId}: the quest isn't start game enabled.");
                        break;
                }
            }
            if (pf.Records.Count(r => r.Signature == "VTYP") != 1) problems.Add("The plugin needs exactly one voice type.");
            if (pf.Records.Count(r => r.Signature == "SNDR") != spec.Sounds.Count) problems.Add("The sound descriptors don't match the sound groups.");
            if (pf.Records.Count(r => r.Signature == "INFO") != spec.Dialogue.Sum(d => d.Lines.Count)) problems.Add("The lines don't match the dialogue groups.");
        }
        catch (Exception e) { problems.Add("The plugin can't be read back: " + e.Message); }
        finally { try { File.Delete(tmp); } catch { } }
        return problems;
    }

    // ------------------------------------------------------------------ SEQ, .fuz names

    /// <summary>The SEQ file: the start-game-enabled quests' form IDs (with the plugin's own index = its master count).</summary>
    public static byte[] Seq(int masters, params uint[] questLocalIds)
    {
        var b = new byte[questLocalIds.Length * 4];
        for (int i = 0; i < questLocalIds.Length; i++) BitConverter.GetBytes(((uint)masters << 24) | (questLocalIds[i] & 0xFFFFFF)).CopyTo(b, i * 4);
        return b;
    }

    /// <summary>
    /// Where the game and OStim look for a line's voice file: Sound\Voice\&lt;plugin&gt;\&lt;voice type&gt;\&lt;quest editor ID, first
    /// 10 letters&gt;_&lt;topic editor ID cut to 25 letters minus that&gt;_&lt;form ID (ESL: the local ID) as 8 hex digits&gt;_1.fuz.
    /// </summary>
    public static string FuzPath(string plugin, string voiceType, string questEditorId, string topicEditorId, uint infoId, bool light = true, int response = 1)
    {
        var q = questEditorId.Length > 10 ? questEditorId[..10] : questEditorId;
        var t = topicEditorId.Length > 25 - q.Length ? topicEditorId[..(25 - q.Length)] : topicEditorId;
        var id = infoId & (light ? 0xFFFu : 0xFFFFFFu);
        return $@"Sound\Voice\{plugin}\{voiceType}\{q}_{t}_{id:X8}_{response}.fuz";
    }

    // ------------------------------------------------------------------ voice-set JSON

    /// <summary>One sound or dialogue entry of a reaction set as the JSON lists it.</summary>
    public sealed class Entry
    {
        public OStimFormRef Form { get; set; } = new("", 0);
        public OStimFormRef? Condition { get; set; }
        public string Expression { get; set; } = "";
        public double? MoanIntervalOverride { get; set; }
        public int? DialogueThreshold { get; set; }
        public string Comment { get; set; } = "";
    }

    public sealed class ReactionSet
    {
        public List<Entry> Sound { get; } = new();
        public List<Entry> SoundMuffled { get; } = new();
        public List<Entry> Dialogue { get; } = new();
        public bool Empty => Sound.Count == 0 && SoundMuffled.Count == 0 && Dialogue.Count == 0;
    }

    public sealed class VoiceSet
    {
        public string Name { get; set; } = "";
        public OStimFormRef? Target { get; set; }
        public List<OStimFormRef> Aliases { get; } = new();
        public OStimFormRef? Voice { get; set; }
        /// <summary>moan, climax, climaxCommentSelf, climaxCommentOther, and eventActorReactions.&lt;event&gt; etc.</summary>
        public Dictionary<string, ReactionSet> Reactions { get; } = new(StringComparer.Ordinal);
        public OStimFormRef? PostSceneDialogue { get; set; }
        public List<string> Problems { get; } = new();
    }

    public static readonly JsonSerializerOptions JsonWrite = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The voice-set JSON (OStim's current syntax: reaction sets with sound, soundMuffled and dialogue lists).</summary>
    public static string ToJson(VoiceSet v)
    {
        var o = new JsonObject();
        if (v.Name.Length > 0) o["name"] = v.Name;
        o["target"] = v.Target?.ToJson() ?? throw new InvalidOperationException("A voice set needs a target.");
        if (v.Aliases.Count > 0) o["aliases"] = new JsonArray(v.Aliases.Select(a => (JsonNode)a.ToJson()).ToArray());
        if (v.Voice != null) o["voice"] = v.Voice.ToJson();
        JsonObject Set(ReactionSet r)
        {
            var s = new JsonObject();
            JsonArray List(List<Entry> es, string key) => new(es.Select(e =>
            {
                var x = new JsonObject();
                if (e.Comment.Length > 0) x["info"] = e.Comment;
                x[key] = e.Form.ToJson();
                if (e.Condition != null) x["condition"] = e.Condition.ToJson();
                if (e.Expression.Length > 0) x["expression"] = e.Expression;
                if (e.MoanIntervalOverride is { } m) x["moanIntervalOverride"] = m;
                if (e.DialogueThreshold is { } t) x["dialogueThreshold"] = t;
                return (JsonNode)x;
            }).ToArray());
            if (r.Sound.Count > 0) s["sound"] = List(r.Sound, "sound");
            if (r.SoundMuffled.Count > 0) s["soundMuffled"] = List(r.SoundMuffled, "sound");
            if (r.Dialogue.Count > 0) s["dialogue"] = List(r.Dialogue, "dialogue");
            return s;
        }
        foreach (var key in new[] { "moan", "climax", "climaxCommentSelf", "climaxCommentOther" })
            if (v.Reactions.TryGetValue(key, out var r) && !r.Empty) o[key] = Set(r);
        foreach (var map in new[] { "eventActorReactions", "eventTargetReactions", "eventPerformerReactions" })
        {
            var m = new JsonObject();
            foreach (var (k, r) in v.Reactions.Where(kv => kv.Key.StartsWith(map + ".", StringComparison.Ordinal) && !kv.Value.Empty).OrderBy(kv => kv.Key, StringComparer.Ordinal))
                m[k[(map.Length + 1)..]] = Set(r);
            if (m.Count > 0) o[map] = m;
        }
        if (v.PostSceneDialogue != null) o["postSceneDialogue"] = v.PostSceneDialogue.ToJson();
        return o.ToJsonString(JsonWrite);
    }

    /// <summary>
    /// Reads a voice-set JSON the way OStim 7.5.2a does (SoundTable::setup): target required, forms as {"mod", "formid"}
    /// strings (hex, "0x" allowed), the legacy syntax (moan with a mod), reaction sets and the event maps. What OStim would
    /// skip or warn about goes to Problems.
    /// </summary>
    public static VoiceSet Parse(string json, string fileName = "")
    {
        var v = new VoiceSet();
        JsonNode? root;
        try { root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }); }
        catch (Exception e) { v.Problems.Add("Not valid JSON: " + e.Message); return v; }
        if (root is not JsonObject o) { v.Problems.Add("The file isn't a JSON object."); return v; }
        OStimFormRef? Form(JsonNode? n, string what)
        {
            if (n is not JsonObject f) { v.Problems.Add($"{what}: not a form ({{\"mod\", \"formid\"}})."); return null; }
            if (f["mod"] is not JsonValue mv || !mv.TryGetValue<string>(out var mod)) { v.Problems.Add($"{what}: missing or non-string \"mod\"."); return null; }
            if (f["formid"] is not JsonValue fv || !fv.TryGetValue<string>(out var fid)) { v.Problems.Add($"{what}: missing or non-string \"formid\"."); return null; }
            var h = fid.Trim();
            if (h.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) h = h[2..];
            if (!uint.TryParse(h, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var id)) { v.Problems.Add($"{what}: \"{fid}\" isn't a hex form ID."); return null; }
            return new OStimFormRef(mod, id);
        }
        if (!o.ContainsKey("target")) { v.Problems.Add("No \"target\": OStim skips this file."); return v; }
        v.Target = Form(o["target"], "target");
        if (v.Target == null) return v;
        v.Name = o["name"] is JsonValue nv && nv.TryGetValue<string>(out var name) ? name : Path.GetFileNameWithoutExtension(fileName);
        if (o.ContainsKey("voice")) v.Voice = Form(o["voice"], "voice");
        if (o["aliases"] is JsonArray al) foreach (var a in al) { if (Form(a, "aliases") is { } r) v.Aliases.Add(r); }
        else if (o.ContainsKey("aliases")) v.Problems.Add("\"aliases\" isn't a list.");
        if (o["moan"] is JsonObject lm && lm.ContainsKey("mod"))
        {
            // Legacy syntax: moan, moanMuffled, climax, climaxMuffled are single sounds.
            void Legacy(string prop, string key, bool muffled)
            {
                if (Form(o[prop], prop) is not { } f) return;
                if (!v.Reactions.TryGetValue(key, out var r)) v.Reactions[key] = r = new ReactionSet();
                (muffled ? r.SoundMuffled : r.Sound).Add(new Entry { Form = f });
            }
            Legacy("moan", "moan", false);
            if (o.ContainsKey("moanMuffled")) Legacy("moanMuffled", "moan", true);
            if (o.ContainsKey("climax")) Legacy("climax", "climax", false);
            if (o.ContainsKey("climaxMuffled")) Legacy("climaxMuffled", "climax", true);
            return v;
        }
        ReactionSet ReadSet(JsonObject s, string where)
        {
            var r = new ReactionSet();
            void Read(string prop, string key, List<Entry> into)
            {
                if (!s.ContainsKey(prop)) return;
                if (s[prop] is JsonObject single) { if (Form(single, $"{where}.{prop}") is { } f) into.Add(new Entry { Form = f }); return; }
                if (s[prop] is not JsonArray arr) { v.Problems.Add($"{where}.{prop} is malformed."); return; }
                int i = 0;
                foreach (var n in arr)
                {
                    var w = $"{where}.{prop}[{i++}]";
                    if (n is not JsonObject e || !e.ContainsKey(key)) { v.Problems.Add($"{w} has no \"{key}\"."); continue; }
                    if (Form(e[key], w) is not { } f) continue;
                    var en = new Entry { Form = f };
                    if (e.ContainsKey("condition")) en.Condition = Form(e["condition"], w + ".condition");
                    if (e["expression"] is JsonValue xv && xv.TryGetValue<string>(out var ex)) en.Expression = ex;
                    else if (e.ContainsKey("expression")) v.Problems.Add($"{w}.expression isn't a string.");
                    if (e["moanIntervalOverride"] is JsonValue mi && mi.TryGetValue<double>(out var m)) en.MoanIntervalOverride = m;
                    if (e["dialogueThreshold"] is JsonValue dt && dt.TryGetValue<int>(out var t)) en.DialogueThreshold = t;
                    if (e["info"] is JsonValue iv && iv.TryGetValue<string>(out var info)) en.Comment = info;
                    into.Add(en);
                }
            }
            Read("sound", "sound", r.Sound);
            Read("soundMuffled", "sound", r.SoundMuffled);
            Read("dialogue", "dialogue", r.Dialogue);
            return r;
        }
        foreach (var key in new[] { "moan", "climax", "climaxCommentSelf", "climaxCommentOther" })
        {
            if (!o.ContainsKey(key)) continue;
            if (o[key] is JsonObject s) v.Reactions[key] = ReadSet(s, key);
            else v.Problems.Add($"\"{key}\" is malformed.");
        }
        foreach (var map in new[] { "eventActorReactions", "eventTargetReactions", "eventPerformerReactions" })
        {
            if (!o.ContainsKey(map)) continue;
            if (o[map] is not JsonObject m) { v.Problems.Add($"\"{map}\" is malformed."); continue; }
            foreach (var (k, n) in m)
            {
                if (n is JsonObject s) v.Reactions[map + "." + k] = ReadSet(s, map + "." + k);
                else v.Problems.Add($"{map}.{k} is malformed.");
            }
        }
        if (o.ContainsKey("postSceneDialogue")) v.PostSceneDialogue = Form(o["postSceneDialogue"], "postSceneDialogue");
        return v;
    }
}
