using System.Text.RegularExpressions;

namespace DbvoStudio.Core.Grunts;

/// <summary>What the export finds about the installed OStim: its plugin, version and the voice sets other mods install.</summary>
public sealed class OStimContext
{
    /// <summary>The installed OStim.esp (null when the OStim folder isn't set or it wasn't found).</summary>
    public string? Plugin { get; set; }
    public string Version { get; set; } = "";
    /// <summary>Whether the OStim folder is set at all (no folder: nothing is checked against installed mods).</summary>
    public bool FolderSet { get; set; }
    /// <summary>Installed voice-set JSONs (outside the output folder): the file and the targets it claims (target and aliases).</summary>
    public List<(string File, List<(string Mod, uint Id)> Targets)> VoiceSets { get; } = new();
    /// <summary>Whether a plugin (by file name) is ESL-flagged, where it can be read (null: not found).</summary>
    public Func<string, bool?>? IsLight { get; set; }
    /// <summary>The kind of record (NPC_, ACHR, VTYP, RACE…) a plugin has at a local form ID, where it can be read (null: not found).</summary>
    public Func<string, uint, string?>? RecordType { get; set; }
}

/// <summary>
/// OStim Standalone voice sets: the built-in groups (sounds and dialogue), the conditions they use and the forms of OStim.esp
/// they refer to. Facts from OStim Standalone 7.5.2a (its voice sets README and source) and the structure of Naughty Voices.
/// </summary>
public static partial class OStimCatalog
{
    public const string OStimPlugin = "OStim.esp";
    /// <summary>OStim.esp: the excitement faction (rank = the actor's excitement, 0 to 100).</summary>
    public const uint ExcitementFaction = 0xD93;
    /// <summary>OStim.esp: the sound category and output model its own actor sounds use (Mad Catter's voices use them too).</summary>
    public const uint SoundCategory = 0xE07;
    public const uint SoundOutputModel = 0xE06;
    public const string VoiceSetsFolder = @"SKSE\Plugins\OStim\voice sets";
    /// <summary>The player's base record (Skyrim.esm) as a voice set target.</summary>
    public const uint PlayerBase = 0x7;

    /// <summary>
    /// Condition functions: the CTDA function index, read from the raw records of NaughtyVoices.esp, OStim.esp and Skyrim.esm (see
    /// research conditions.md), never guessed.
    /// </summary>
    public static class Fn
    {
        public const ushort GetCurrentTime = 18, IsRaining = 62, GetIsRace = 69, GetIsSex = 70, GetInFaction = 71, GetIsID = 72, GetFactionRank = 73,
            IsSnowing = 75, GetIsReference = 136, IsInInterior = 300, IsChild = 365, GetIsVoiceType = 426, GetPlayerTeammate = 453, HasKeyword = 560,
            LocationHasKeyword = 562;
        /// <summary>The functions a condition perk of this tool may hold (checked when the plugin is read back).</summary>
        public static readonly ushort[] InPerks = { GetCurrentTime, IsRaining, GetIsSex, GetInFaction, GetFactionRank, IsSnowing, GetIsReference, IsInInterior, GetPlayerTeammate, HasKeyword, LocationHasKeyword };
    }

    /// <summary>
    /// One test of a condition perk: function, comparison, value and parameter (a form of <see cref="Mod"/>, Skyrim.esm or OStim.esp;
    /// or a plain number when Mod is empty), run on the partner (Target) or on the voiced actor (Subject), ORed with the next test.
    /// OStim checks an entry's perk with the game's own evaluation (Subject = the voiced actor, Target = its partner), so OR works there.
    /// </summary>
    public sealed record Check(ushort Function, string Op, float Value, string Mod = "", uint Param = 0, bool OnPartner = false, bool Or = false);

    /// <summary>
    /// A condition a group can have: none, an excitement step (a perk of the plugin), one of OStim.esp's perks, or a perk of the plugin
    /// with its own tests (<see cref="Checks"/>). <see cref="SoundOnly"/>: it means the mouth is busy (muffled moans, never dialogue).
    /// </summary>
    public sealed record Condition(string Id, string Label, string Description, uint OStimPerk = 0, int Step = 0, bool SoundOnly = false, string Group = "", Check[]? Checks = null)
    {
        /// <summary>The label with its heading where the heading isn't shown (a group's description, the group panel): "The voiced actor: vampire".</summary>
        public string FullLabel => Group.Length == 0 || Label.StartsWith(Group.Split(' ')[^1], StringComparison.OrdinalIgnoreCase) || Label.StartsWith(Group, StringComparison.OrdinalIgnoreCase)
            ? Label : $"{Group}: {char.ToLowerInvariant(Label[0])}{Label[1..]}";
        /// <summary>
        /// A broad condition: it is true for a whole scene or more (who the partner is, who the voiced actor is, the place and the time),
        /// so above a narrower one (what's happening, the scene, an excitement step) in the same list it hides that one.
        /// </summary>
        public bool Broad => Group is GroupPartner or GroupSpeaker or GroupPlace;
    }

    /// <summary>What "no condition" means for a group of the project: it is the list's fallback (the built-in steps cover every excitement).</summary>
    public const string OwnFallbackLabel = "When no other group fits (fallback)";
    public const string OwnFallbackDescription = "No condition: it goes last in its list and plays when none of the groups above it fits (the excitement steps cover every excitement, so mostly when the excitement isn't known). Only one fallback is used per list.";
    /// <summary>The order rule, for the add dialog and the guide.</summary>
    public const string OrderRule = "Your groups with a condition are tried in their order (Move up / Move down in the group's panel), before the excitement steps; the first whose condition passes plays. Put narrow conditions (what's happening, the scene) above broad ones (the partner, the voiced actor, place and time), or the broad one plays every time and hides them.";

    private const string Sky = "Skyrim.esm";
    public const string GroupExcitement = "Excitement", GroupAction = "What's happening", GroupScene = "The scene", GroupPartner = "Partner", GroupSpeaker = "The voiced actor", GroupPlace = "Place and time";
    private static Check Fac(uint ostimFaction, bool partner = false, bool or = false, float v = 1) => new(Fn.GetInFaction, "==", v, OStimPlugin, ostimFaction, partner, or);
    private static Check SkyFac(uint faction) => new(Fn.GetInFaction, "==", 1, Sky, faction);
    private static Check Rank(uint ostimFaction, string op, float v) => new(Fn.GetFactionRank, op, v, OStimPlugin, ostimFaction);
    private static Check Loc(uint keyword, float v = 1, bool or = false) => new(Fn.LocationHasKeyword, "==", v, Sky, keyword, false, or);
    private static Check Kw(uint keyword, bool partner) => new(Fn.HasKeyword, "==", 1, Sky, keyword, partner);
    private static Check IsPlayer(bool partner, float v = 1) => new(Fn.GetIsReference, "==", v, Sky, 0x14, partner); // PlayerRef
    private static Check Plain(ushort fn, string op, float v, bool or = false) => new(fn, op, v, "", 0, false, or);
    private const string Muffled = " Sounds only: it plays among the muffled moans (the mouth is busy); dialogue can't have it, because OStim doesn't talk while the mouth is busy.";
    private const string Partner = " The partner is the actor the current animation pairs the voiced actor with. When the animation pairs them with nobody (masturbating alone or side by side, some poses where they only lie or stand together), OStim uses the voiced actor itself as the partner, so this tests the voiced actor then.";

    public static readonly Condition[] Conditions =
    {
        new("", "Any time", "No condition: plays whenever this kind of sound or line is due."),
        // Excitement (OStim's excitement, 0 to 100, of the voiced actor)
        new("excitement1", "Excitement under 25", "The voiced actor's OStim excitement is under 25.", Step: 1, Group: GroupExcitement),
        new("excitement2", "Excitement 25 to 60", "The voiced actor's OStim excitement is 25 to 60.", Step: 2, Group: GroupExcitement),
        new("excitement3", "Excitement 61 to 78", "The voiced actor's OStim excitement is 61 to 78.", Step: 3, Group: GroupExcitement),
        new("excitement4", "Excitement over 78", "The voiced actor's OStim excitement is over 78.", Step: 4, Group: GroupExcitement),
        // What the voiced actor is doing or having done (OStim's action factions on the voiced actor; research conditions.md)
        new("blowjob", "Giving a blowjob (sounds only)", "The voiced actor gives a blowjob or deepthroats. This is OStim's own condition, the one its default voices use for the muffled sucking sound." + Muffled, OStimPerk: 0xEA6, SoundOnly: true, Group: GroupAction),
        new("givingoral", "Giving oral (sounds only)", "The voiced actor's mouth is on the partner: blowjob, licking, rimming, sucking nipples." + Muffled, SoundOnly: true, Group: GroupAction, Checks: new[] { Fac(0xEA7) }),
        new("kissing", "Kissing (sounds only)", "The voiced actor kisses the partner: on the mouth, cheek, neck, hand or foot." + Muffled, SoundOnly: true, Group: GroupAction, Checks: new[] { Fac(0xEC7) }),
        new("biting", "Biting, as a vampire (sounds only)", "The voiced actor bites the partner as a vampire." + Muffled, SoundOnly: true, Group: GroupAction, Checks: new[] { Fac(0xE93) }),
        new("receivingoral", "Receiving oral", "The partner's mouth is on the voiced actor: blowjob, cunnilingus, licking, rimming.", Group: GroupAction, Checks: new[] { Fac(0xEA8) }),
        new("vaginalreceiving", "Penetrated vaginally", "The voiced actor is penetrated vaginally: sex, a toy, a fist or a tail.", Group: GroupAction, Checks: new[] { Fac(0xF32) }),
        new("vaginalgiving", "Vaginal sex, penetrating", "The voiced actor penetrates the partner vaginally with a penis or a strap-on.", Group: GroupAction, Checks: new[] { Fac(0xE90) }),
        new("analreceiving", "Penetrated anally", "The voiced actor is penetrated anally: sex, a toy, a fist or a tail.", Group: GroupAction, Checks: new[] { Fac(0xF2E) }),
        new("analgiving", "Anal sex, penetrating", "The voiced actor penetrates the partner anally with a penis or a strap-on.", Group: GroupAction, Checks: new[] { Fac(0xE4F) }),
        new("intercourse", "Any intercourse", "Vaginal sex, anal sex, tribbing or tail sex, in either role.", Group: GroupAction, Checks: new[] { Fac(0xEC9) }),
        new("fingered", "Being fingered", "The partner's fingers are in the voiced actor, vaginally or anally.", Group: GroupAction, Checks: new[] { Fac(0xF02) }),
        // OStim also counts the one penetrating in vaginal or anal sex as having the penis pleasured (the inverted tag), so
        // intercourse is left out: this is the rest (mouth, hands, breasts, feet, thighs).
        new("penispleasured", "Penis being pleasured, not during intercourse", "Someone pleasures the voiced actor's penis with a mouth, hands, breasts, feet, thighs and the like, while the voiced actor isn't in vaginal or anal sex or tribbing (OStim counts the one penetrating in sex as having the penis pleasured too; for that, pick \"Vaginal sex, penetrating\" or \"Anal sex, penetrating\").", Group: GroupAction, Checks: new[] { Fac(0xF24), Fac(0xEC9, v: 0) }),
        new("usinghands", "Pleasuring with the hands", "The voiced actor gives a handjob or fingers the partner.", Group: GroupAction, Checks: new[] { Fac(0xE70, or: true), Fac(0xF01) }),
        new("breasts", "Breasts touched, licked or sucked", "The partner gropes the voiced actor's breasts, or licks or sucks the nipples.", Group: GroupAction, Checks: new[] { Fac(0xE6B, or: true), Fac(0x9DA) }),
        new("groped", "Being groped", "The partner gropes the voiced actor: breasts, butt, chest or testicles.", Group: GroupAction, Checks: new[] { Fac(0xA07) }),
        new("masturbating", "Masturbating", "The voiced actor masturbates.", Group: GroupAction, Checks: new[] { Fac(0xE5E, or: true), Fac(0xE7F) }),
        new("watching", "Watching", "The voiced actor watches the others without taking part.", Group: GroupAction, Checks: new[] { Fac(0xE9D) }),
        new("romantic", "Romantic moment", "A romantic action, in either role: holding hands, hips or thighs, stroking a tail, or being kissed on the cheek, neck or hand. While the voiced actor kisses, the mouth is busy and the muffled moans play instead, so a group with this condition doesn't play then.", Group: GroupAction, Checks: new[] { Fac(0xFB7) }),
        // The scene
        new("threesome", "Three or more in the scene", "The scene had three or more actors when it started. Actors who join a scene later aren't counted.", Group: GroupScene, Checks: new[] { Rank(0xECA, ">=", 3) }),
        new("climaxed", "Already climaxed in this scene", "The voiced actor has climaxed at least once in this scene.", Group: GroupScene, Checks: new[] { Rank(0xE49, ">=", 1) }),
        new("nearclimax", "About to climax", "At the current pace the voiced actor will climax in 10 seconds or less.", Group: GroupScene, Checks: new[] { Rank(0xE4A, ">=", 0), Rank(0xE4A, "<=", 10) }),
        new("water", "In water", "The scene is at least knee deep in water. This is OStim's own condition.", OStimPerk: 0xEE0, Group: GroupScene),
        new("bed", "On a bed or bedroll", "The scene uses a bed or a bedroll.", Group: GroupScene, Checks: new[] { Fac(0xEEF, or: true), Fac(0xEF7) }),
        // The partner (run on the partner)
        new("partnerplayer", "Partner is the player", "The partner is the player." + Partner, Group: GroupPartner, Checks: new[] { IsPlayer(true) }),
        new("partnernpc", "Partner is not the player", "The partner is anyone but the player." + Partner, Group: GroupPartner, Checks: new[] { IsPlayer(true, 0) }),
        new("partnerman", "Partner is a man", "The partner's sex in the game is male." + Partner, Group: GroupPartner, Checks: new[] { new Check(Fn.GetIsSex, "==", 1, "", 0, true) }),
        new("partnerwoman", "Partner is a woman", "The partner's sex in the game is female." + Partner, Group: GroupPartner, Checks: new[] { new Check(Fn.GetIsSex, "==", 1, "", 1, true) }),
        new("partnerpenis", "Partner has a penis", "The partner has a penis: a man, or a woman with one, as OStim detects it." + Partner, Group: GroupPartner, Checks: new[] { Fac(0xE9C, partner: true) }),
        new("partnervampire", "Partner is a vampire", "The partner is a vampire." + Partner, Group: GroupPartner, Checks: new[] { Kw(0x0A82BB, true) }),
        new("partnerbeast", "Partner is a Khajiit or Argonian", "The partner is a Khajiit or an Argonian." + Partner, Group: GroupPartner, Checks: new[] { Kw(0x0D61D1, true) }),
        new("spouseplayer", "Partner is the player, their spouse", "The partner is the player, and the voiced actor is married to the player.", Group: GroupPartner, Checks: new[] { SkyFac(0x0C6472), IsPlayer(true) }),
        // The voiced actor
        new("vampire", "Vampire", "The voiced actor is a vampire. This is OStim's own condition.", OStimPerk: 0xEDA, Group: GroupSpeaker),
        new("beast", "Beast race", "The voiced actor is a Khajiit or an Argonian. This is OStim's own condition.", OStimPerk: 0xEDB, Group: GroupSpeaker),
        new("penis", "Has a penis", "The voiced actor has a penis: a man, or a woman with one, as OStim detects it. This is OStim's own condition.", OStimPerk: 0xEDD, Group: GroupSpeaker),
        new("isplayer", "Is the player", "The voiced actor is the player.", Group: GroupSpeaker, Checks: new[] { IsPlayer(false) }),
        new("notplayer", "Is not the player", "The voiced actor is an NPC, not the player.", Group: GroupSpeaker, Checks: new[] { IsPlayer(false, 0) }),
        new("follower", "The player's follower", "The voiced actor is following the player as a follower or teammate.", Group: GroupSpeaker, Checks: new[] { Plain(Fn.GetPlayerTeammate, "==", 1) }),
        new("spouse", "Married to the player", "The voiced actor is married to the player, whoever the partner is.", Group: GroupSpeaker, Checks: new[] { SkyFac(0x0C6472) }),
        new("housecarl", "A housecarl", "The voiced actor is one of the NPCs who serve as a housecarl (Lydia, Iona, Jordis and the others). They count as housecarls from the start of the game, not only once a jarl gives them to the player.", Group: GroupSpeaker, Checks: new[] { SkyFac(0x0A2C8D) }),
        // Place and time (where the voiced actor is, the game's time and weather)
        new("indoors", "Indoors", "The voiced actor is inside: a building, a cave or another interior.", Group: GroupPlace, Checks: new[] { Plain(Fn.IsInInterior, "==", 1) }),
        new("outdoors", "Outdoors", "The voiced actor is outside.", Group: GroupPlace, Checks: new[] { Plain(Fn.IsInInterior, "==", 0) }),
        new("inn", "In an inn", "The voiced actor is in a place the game marks as an inn.", Group: GroupPlace, Checks: new[] { Loc(0x01CB87) }),
        new("playerhome", "In the player's home", "The voiced actor is in a player home: the homes of the base game and Hearthfire, and mod homes whose author marks them as a player home.", Group: GroupPlace, Checks: new[] { Loc(0x0FC1A3) }),
        new("home", "In a home", "The voiced actor is in a house: anyone's house, or a player home as above.", Group: GroupPlace, Checks: new[] { Loc(0x01CB85, or: true), Loc(0x0FC1A3) }),
        new("city", "In a city or town", "The voiced actor is in the streets of a city or town. Inside one of its houses or inns the place is that building instead, so this doesn't pass there.", Group: GroupPlace, Checks: new[] { Loc(0x013168, or: true), Loc(0x013166) }),
        new("temple", "In a temple", "The voiced actor is in a place the game marks as a temple.", Group: GroupPlace, Checks: new[] { Loc(0x01CD56) }),
        new("dungeon", "In a dungeon or fort", "The voiced actor is in a dungeon (caves, ruins, barrows and the like) or a military fort. The game marks only some forts as dungeons, so forts are checked as well.", Group: GroupPlace, Checks: new[] { Loc(0x0130DB, or: true), Loc(0x0130E7) }),
        new("wild", "Outdoors in the wild", "The voiced actor is outside, and not in a city, town, village, farm, mill or other settlement.", Group: GroupPlace, Checks: new[] { Plain(Fn.IsInInterior, "==", 0), Loc(0x039793, 0) }),
        new("night", "At night", "The game's time is 20:00 to 5:00.", Group: GroupPlace, Checks: new[] { Plain(Fn.GetCurrentTime, ">=", 20, or: true), Plain(Fn.GetCurrentTime, "<", 5) }),
        new("day", "By day", "The game's time is 5:00 to 20:00.", Group: GroupPlace, Checks: new[] { Plain(Fn.GetCurrentTime, ">=", 5), Plain(Fn.GetCurrentTime, "<", 20) }),
        new("rain", "Raining, outdoors", "It rains and the voiced actor is outside.", Group: GroupPlace, Checks: new[] { Plain(Fn.IsRaining, "==", 1), Plain(Fn.IsInInterior, "==", 0) }),
        new("snow", "Snowing, outdoors", "It snows and the voiced actor is outside.", Group: GroupPlace, Checks: new[] { Plain(Fn.IsSnowing, "==", 1), Plain(Fn.IsInInterior, "==", 0) }),
    };

    public static Condition? ConditionById(string id) => Conditions.FirstOrDefault(c => c.Id == (id ?? ""));

    /// <summary>The excitement step's range as GetFactionRank tests (all ANDed): (operator, value) pairs.</summary>
    public static (string Op, int Value)[] StepRange(int step) => step switch
    {
        1 => new[] { ("<", 25) },
        2 => new[] { (">=", 25), ("<=", 60) },
        3 => new[] { (">=", 61), ("<=", 78) },
        4 => new[] { (">", 78) },
        _ => Array.Empty<(string, int)>(),
    };

    // ------------------------------------------------------------------ groups

    /// <summary>Where a group's entry goes in the voice set.</summary>
    public static string SlotOf(GruntEventDef ev) => ev.Folder switch
    {
        "moan1" or "moan2" or "moan3" or "moan4" => "moan.sound",
        "muffled" => "moan.soundMuffled",
        "climax" => "climax.sound",
        "climaxmuffled" => "climax.soundMuffled",
        "spank" => "eventTargetReactions.spank.sound",
        "wash" => "eventTargetReactions.wash.sound",
        "talk1" or "talk2" or "talk3" or "talk4" => "moan.dialogue",
        "climaxself" => "climaxCommentSelf.dialogue",
        "climaxother" => "climaxCommentOther.dialogue",
        "after" => "postSceneDialogue",
        // the project's own groups: a sound for a busy mouth goes with the muffled moans
        _ => ev.Kind == "slots" ? "moan.dialogue" : ConditionById(ev.Key)?.SoundOnly == true ? "moan.soundMuffled" : "moan.sound",
    };

    /// <summary>A plain description of a voice-set place (no JSON keys).</summary>
    public static string SlotWords(string slot) => slot switch
    {
        "moan.sound" => "the moans", "moan.soundMuffled" => "the muffled moans (mouth busy)", "climax.sound" => "the climax", "climax.soundMuffled" => "the muffled climax",
        "eventTargetReactions.spank.sound" => "the reaction to a spank", "eventTargetReactions.wash.sound" => "the reaction to being washed",
        "moan.dialogue" => "the lines during sex", "climaxCommentSelf.dialogue" => "the comment after own climax", "climaxCommentOther.dialogue" => "the comment after a partner's climax",
        "postSceneDialogue" => "the line after the scene", _ => slot,
    };

    /// <summary>A group of the project, described from its current settings.</summary>
    public static string OwnDescription(GruntEventDef ev)
    {
        var c = ConditionById(ev.Key) ?? Conditions[0];
        var where = SlotWords(SlotOf(ev));
        return c.Id.Length == 0 ? $"In {where}, as the fallback: plays when no other group of that list fits." : $"In {where}, when: {c.FullLabel}.";
    }

    /// <summary>The condition of a group: the built-in steps, or the one chosen for a group of the project (in Key).</summary>
    public static Condition ConditionOf(GruntEventDef ev)
    {
        var m = Regex.Match(ev.Folder, @"^(moan|talk)([1-4])$");
        if (m.Success && ev.Origin == "built-in") return Conditions.First(c => c.Step == int.Parse(m.Groups[2].Value));
        return ev.Origin == "built-in" ? Conditions[0] : ConditionById(ev.Key) ?? Conditions[0];
    }

    private static GruntEventDef G(string folder, string cat, string label, string desc, bool dialogue) => new()
    {
        Id = "ostim:" + folder, Target = GruntTargets.Ostim, Category = cat, Label = label, Description = desc,
        Kind = dialogue ? "slots" : "pool", Folder = folder, Spoken = dialogue, Origin = "built-in",
    };

    /// <summary>The built-in groups: sounds (pools of takes, one sound descriptor each) and dialogue (written lines, one topic each).</summary>
    public static List<GruntEventDef> BuiltInEvents() => new()
    {
        G("moan1", "Moans", "Moans, calm (excitement under 25)", "OStim plays a moan from this group on its moan interval while the actor's excitement is under 25.", false),
        G("moan2", "Moans", "Moans, 25 to 60", "Moans while the excitement is 25 to 60. Also the fallback when no other moan group fits.", false),
        G("moan3", "Moans", "Moans, 61 to 78", "Moans while the excitement is 61 to 78.", false),
        G("moan4", "Moans", "Moans, over 78", "Moans while the excitement is over 78 (close to climax).", false),
        G("muffled", "Moans", "Muffled moans (mouth busy)", "Played instead of the moans while the actor's mouth is busy (a blowjob, a kiss): OStim's soundMuffled.", false),
        G("climax", "Climax", "Climax", "Once, when the actor climaxes.", false),
        G("climaxmuffled", "Climax", "Climax, muffled", "Once, when the actor climaxes with the mouth busy.", false),
        G("spank", "Reactions", "Spanked", "After the actor is spanked (OStim's spank event, the actor being the target).", false),
        G("wash", "Reactions", "Being washed", "After the actor is washed (OStim's wash events, the actor being the target).", false),
        G("talk1", "Talk during sex", "Talk, calm (excitement under 25)", "Every few moans OStim tries a line instead (when the scene allows talking and the mouth is free). Excitement under 25.", true),
        G("talk2", "Talk during sex", "Talk, 25 to 60", "Lines while the excitement is 25 to 60. Also the fallback when no other talk group fits.", true),
        G("talk3", "Talk during sex", "Talk, 61 to 78", "Lines while the excitement is 61 to 78.", true),
        G("talk4", "Talk during sex", "Talk, over 78", "Lines while the excitement is over 78.", true),
        G("climaxself", "Climax comments", "After own climax (NPCs only)", "About a second after this actor climaxed. OStim plays it for NPCs only, never for the player.", true),
        G("climaxother", "Climax comments", "After a partner's climax", "Shortly after another actor of the scene climaxed.", true),
        G("after", "After the scene", "After the scene (NPCs only)", "Once the scene has ended. OStim plays it for NPCs only, never for the player.", true),
    };

    /// <summary>The project's events: the built-in groups and its own, with each dialogue group's written lines as slots.</summary>
    public static List<GruntEventDef> Events(GruntProject p)
    {
        var list = BuiltInEvents();
        list.AddRange(p.Ostim.Groups.Select(g => { var c = Clone(g); c.Description = OwnDescription(c); return c; }));
        foreach (var ev in list.Where(e => e.Kind == "slots"))
        {
            var lines = p.Ostim.Lines.TryGetValue(ev.Id, out var l) ? l : new List<OStimLine>();
            ev.Slots = lines.Select((x, i) => new GruntSlotDef { Id = x.Id, EntryId = x.Id, Part = "line", Text = x.Text, Label = "Line " + (i + 1) }).ToList();
        }
        return list;
    }

    /// <summary>
    /// A new group of the project. Its folder (and so its ID) is one no group has used in this project: not a current group's,
    /// not a removed one's, not one that still has lines or audio stored, so a new group never takes over old lines.
    /// </summary>
    public static GruntEventDef NewGroup(GruntProject p, string label, Condition cond, bool dialogue)
    {
        if (dialogue && cond.SoundOnly) throw new InvalidOperationException($"\"{cond.Label}\" is for sound groups only: OStim doesn't talk while the mouth is busy, so such lines would never play.");
        var stem = new string(label.Where(char.IsAsciiLetterOrDigit).ToArray()).ToLowerInvariant();
        if (stem.Length == 0) stem = "group";
        const string Pre = "ostim:project:";
        var taken = Events(p).Select(e => e.Folder)
            .Concat(p.Ostim.RemovedGroups.Select(g => g.Folder))
            .Concat(p.Events.Keys.Concat(p.Ostim.Lines.Keys).Concat(p.Ostim.Prompts.Keys).Where(k => k.StartsWith(Pre, StringComparison.Ordinal)).Select(k => k[Pre.Length..]))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var folder = "my" + stem;
        for (int i = 2; taken.Contains(folder); i++) folder = "my" + stem + i;
        return new GruntEventDef
        {
            Id = Pre + folder, Target = GruntTargets.Ostim, Category = dialogue ? "My dialogue" : "My sounds", Label = label,
            Kind = dialogue ? "slots" : "pool", Folder = folder, Origin = "project", Spoken = dialogue, Key = cond.Id,
        };
    }

    /// <summary>
    /// Moves one of the project's groups up (-1) or down (+1) past the next group of the project that goes into the same list of the
    /// voice set (the stored order is the order OStim tries them in). Returns false when it is already first or last there.
    /// </summary>
    public static bool MoveGroup(GruntProject p, string eventId, int dir)
    {
        var list = p.Ostim.Groups;
        int i = list.FindIndex(g => g.Id == eventId);
        if (i < 0) throw new InvalidOperationException("Only this project's own groups can be moved.");
        var slot = SlotOf(list[i]);
        for (int j = i + Math.Sign(dir); j >= 0 && j < list.Count; j += Math.Sign(dir))
            if (SlotOf(list[j]) == slot)
            {
                var g = list[i];
                list.RemoveAt(i);
                list.Insert(j, g);
                return true;
            }
        return false;
    }

    public static GruntEventDef Clone(GruntEventDef e) =>
        System.Text.Json.JsonSerializer.Deserialize<GruntEventDef>(System.Text.Json.JsonSerializer.Serialize(e, Projects.Library.Json), Projects.Library.Json)!;

    // ------------------------------------------------------------------ names

    [GeneratedRegex(@"[^A-Za-z0-9]+")] private static partial Regex NotAlnum();
    [GeneratedRegex(@"[<>:""/\\|?*\x00-\x1F]")] private static partial Regex BadFile();
    [GeneratedRegex(@"^[A-Za-z0-9_-]+$")] private static partial Regex RootChars();
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*$")] private static partial Regex EditorId();

    public static bool ValidRoot(string s) => RootChars().IsMatch(s ?? "");
    public static bool ValidEditorId(string s) => EditorId().IsMatch(s ?? "");

    /// <summary>The project's name in letters and digits (MyVoice when it has none).</summary>
    public static string NameStem(GruntProject p) => NotAlnum().Replace(p.Name, "") is { Length: > 0 } n ? n : "MyVoice";

    public static string VoiceName(GruntProject p) => p.Ostim.VoiceName.Trim().Length > 0 ? p.Ostim.VoiceName.Trim() : p.Name.Trim().Length > 0 ? p.Name.Trim() : "My voice";
    public static string PluginBase(GruntProject p)
    {
        var n = BadFile().Replace(p.Ostim.PluginName ?? "", "").Trim();
        foreach (var ext in new[] { ".esp", ".esl", ".esm" }) if (n.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) n = n[..^4].Trim();
        if (n.Length > 0) return n;
        // The default comes from the project's name in plain ASCII (é → e; other letters left out), as a file name must be.
        var name = Ascii(BadFile().Replace(p.Name, "")).Trim();
        return (name.Length > 0 ? name : "My") + " OStim Voice";
    }
    public static string PluginFile(GruntProject p) => PluginBase(p) + ".esp";

    /// <summary>Plain ASCII: accents taken off (é → e), curly quotes and dashes made plain, other letters left out.</summary>
    public static string Ascii(string s)
    {
        var t = (s ?? "").Replace('‘', '\'').Replace('’', '\'').Replace('“', '"').Replace('”', '"').Replace('–', '-').Replace('—', '-').Replace("…", "...");
        var sb = new System.Text.StringBuilder();
        foreach (var c in t.Normalize(System.Text.NormalizationForm.FormD))
            if (c < 128) sb.Append(c);
        return sb.ToString();
    }
    public static string VoiceTypeId(GruntProject p) => p.Ostim.VoiceType.Trim().Length > 0 ? p.Ostim.VoiceType.Trim() : NameStem(p) + "OStimVoice";
    public static string Root(GruntProject p) => p.Ostim.Root.Trim().Length > 0 ? p.Ostim.Root.Trim() : NameStem(p);
    /// <summary>The editor ID prefix of the plugin's records (letters and digits of the voice type, at most 20).</summary>
    public static string Prefix(GruntProject p)
    {
        var s = NotAlnum().Replace(VoiceTypeId(p), "");
        if (s.EndsWith("OStimVoice", StringComparison.Ordinal) && s.Length > 10) s = s[..^10];
        if (s.Length == 0 || !char.IsLetter(s[0])) s = "V" + s;
        return s.Length > 20 ? s[..20] : s;
    }

    // ------------------------------------------------------------------ the installed OStim

    /// <summary>Where OStim.esp is under the folder (the OStim mod itself, or a mod in MO2's mods folder), or null.</summary>
    public static string? FindPlugin(string folder)
    {
        if (!Directory.Exists(folder)) return null;
        foreach (var dir in new[] { folder }.Concat(Mo2Profile.ModFolders(folder, Mo2Profile.For(folder))))
        {
            var f = Path.Combine(dir, OStimPlugin);
            if (File.Exists(f)) return f;
        }
        return null;
    }

    /// <summary>The installed OStim's version: MO2's meta.ini of its mod, else OStim.dll's file version ("" when unknown).</summary>
    public static string Version(string pluginPath)
    {
        var dir = Path.GetDirectoryName(pluginPath)!;
        try
        {
            var meta = Path.Combine(dir, "meta.ini");
            if (File.Exists(meta))
                foreach (var line in File.ReadLines(meta))
                    if (line.StartsWith("version=", StringComparison.OrdinalIgnoreCase) && line[8..].Trim().Length > 0) return line[8..].Trim();
            var dll = Path.Combine(dir, "SKSE", "Plugins", "OStim.dll");
            if (File.Exists(dll) && System.Diagnostics.FileVersionInfo.GetVersionInfo(dll).FileVersion is { Length: > 0 } v) return v;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return "";
    }

    /// <summary>The voice-set JSONs under the folder (and the mods MO2's profile switches on), outside <paramref name="exclude"/>.</summary>
    public static List<string> FindVoiceSets(string folder, string? exclude)
    {
        var list = new List<string>();
        if (!Directory.Exists(folder)) return list;
        var ex = string.IsNullOrWhiteSpace(exclude) ? null : Path.GetFullPath(exclude).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        foreach (var dir in new[] { folder }.Concat(Mo2Profile.ModFolders(folder, Mo2Profile.For(folder))))
        {
            try
            {
                var d = Path.Combine(dir, VoiceSetsFolder);
                if (!Directory.Exists(d)) continue;
                foreach (var f in Directory.EnumerateFiles(d, "*.json"))
                    if (ex == null || !Path.GetFullPath(f).StartsWith(ex, StringComparison.OrdinalIgnoreCase)) list.Add(f);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return list;
    }

    /// <summary>The sound groups' starting prompts (no words; the user changes them).</summary>
    public static readonly Dictionary<string, string[]> StartingPrompts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["moan1"] = new[] { "[soft moan] Mmm...", "[breathy] Hnn..." },
        ["moan2"] = new[] { "[moaning] Ahh...", "[breathy moan] Mmm, ahh..." },
        ["moan3"] = new[] { "[loud moan] Ahh!", "[breathless] Hah... ahh!" },
        ["moan4"] = new[] { "[moaning loudly] Ah! Ah!", "[breathless, intense] Ahh... AH!" },
        ["muffled"] = new[] { "[muffled moan] Mmph...", "[muffled] Mmm..." },
        ["climax"] = new[] { "[climax moan] Ahh... AHH!", "[trembling] Oh... oh!" },
        ["climaxmuffled"] = new[] { "[muffled climax moan] Mmmph!" },
        ["spank"] = new[] { "[surprised gasp] Ah!", "[yelp] Ow!" },
        ["wash"] = new[] { "[content sigh] Mmm...", "[giggles] Hehe..." },
    };
}
