using DbvoStudio.Core.Projects;

namespace DbvoStudio.Core.Grunts;

/// <summary>The player voice mods the Player Grunts Tool exports for.</summary>
public static class GruntTargets
{
    /// <summary>PC Head Tracking and Voice Type SE (with or without Multi Voice Packs support).</summary>
    public const string Pcht = "pcht";
    /// <summary>Smart Player Voice System.</summary>
    public const string Spvs = "spvs";
    /// <summary>Dynamic Dialogue Framework: voice packs for its dialogue packs (player or NPC voices).</summary>
    public const string Ddf = "ddf";
    /// <summary>Penetration Physics (PPA): voice presets in a .toml with loose WAV files.</summary>
    public const string Ppa = "ppa";
    /// <summary>OStim Standalone voice set: an ESL with sounds and dialogue, and its voice-set JSON.</summary>
    public const string Ostim = "ostim";

    public static readonly string[] All = { Pcht, Spvs, Ddf, Ppa, Ostim };
    public static bool IsKnown(string target) => All.Contains(target);

    public static string Name(string target) => target switch
    {
        Pcht => "PC Head Tracking",
        Spvs => "Smart Player Voice System",
        Ddf => "Dynamic Dialogue Framework",
        Ppa => "Penetration Physics",
        Ostim => "OStim voice",
        _ => target,
    };

    public static string Short(string target) => target switch
    {
        Pcht => "PCHT",
        Spvs => "SPVS",
        Ddf => "DDF",
        Ppa => "PPA",
        Ostim => "OStim",
        _ => target.ToUpperInvariant(),
    };
}

/// <summary>
/// One voiced event of a target mod: a pool of interchangeable lines played at random (most events), or a set of fixed
/// slots that each need their own file (shouts). Definitions are data, not code: the built-in ones come with the app,
/// installed ones are read from the mod itself, custom ones are added by the user.
/// </summary>
public sealed class GruntEventDef
{
    public string Id { get; set; } = "";
    public string Target { get; set; } = GruntTargets.Pcht;
    public string Category { get; set; } = "";
    public string Label { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>pool | slots</summary>
    public string Kind { get; set; } = "pool";
    /// <summary>
    /// Pool folder, relative to the target's root: PCHT "Combat\Attack" (under Sound\FX\PC Head Tracking[\prefix]),
    /// SPVS "Magic\Heal" (under Sound\SPVS_AdditionalVoice\CustomVoiceType\&lt;slot&gt;).
    /// </summary>
    public string Folder { get; set; } = "";
    /// <summary>PCHT: editor ID of the sound descriptor (SNDR) that lists the event's files.</summary>
    public string Sndr { get; set; } = "";
    /// <summary>PCHT: how many files the base plugin lists for the event (the pool can be longer or shorter).</summary>
    public int BaseSlots { get; set; }
    /// <summary>SPVS: the Audio Util category key the scripts ask for, e.g. MagicHeal.</summary>
    public string Key { get; set; } = "";
    /// <summary>
    /// SPVS vanilla-based method: fixed dialogue file names (no extension) under Sound\Voice\SmartPlayerVoiceSystem.esp\SPVS_Replace&lt;slot&gt;.
    /// The pool's lines are cycled into these names, the way SPVS's rename tool does.
    /// </summary>
    public List<string> VanillaNames { get; set; } = new();
    /// <summary>Fixed slots (Kind = slots).</summary>
    public List<GruntSlotDef> Slots { get; set; } = new();
    /// <summary>DDF: slots left out because the project's voice never says them (a line for the other sex).</summary>
    public List<string> HiddenSlots { get; set; } = new();
    /// <summary>The PCHT folders whose lines suit this event (cross import between PCHT and SPVS projects).</summary>
    public List<string> PchtFolders { get; set; } = new();
    /// <summary>Spoken words (greetings, comments) rather than grunts: subtitles and text-to-speech make sense.</summary>
    public bool Spoken { get; set; }
    /// <summary>built-in | installed | custom | project (a PPA group of one project) | copy / library (DDF packs)</summary>
    public string Origin { get; set; } = "built-in";
    public string Notes { get; set; } = "";
    /// <summary>DDF: the dialogue pack and topic this event is.</summary>
    public string PackId { get; set; } = "";
    public string Topic { get; set; } = "";
    /// <summary>PPA: the group's default preset settings (the project keeps its own changes).</summary>
    public PpaPreset? Ppa { get; set; }
}

/// <summary>A fixed file of a slots event: one line goes into every path listed.</summary>
public sealed class GruntSlotDef
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    /// <summary>What the line says (shout words), shown as the line's text.</summary>
    public string Text { get; set; } = "";
    /// <summary>
    /// Data-relative paths without extension. Placeholders: {vt} = the voice type folder (PCHT _FemaleBYO, &lt;prefix&gt;_FemaleBYO),
    /// {slot} = the SPVS voice slot (FemaleCustom01). Example: Sound\Voice\PC Head Tracking - MCM.esp\{vt}\_VP_01a_0000A181_1
    /// </summary>
    public List<string> Files { get; set; } = new();
    /// <summary>Optional: only for packs of this gender (female | male), e.g. PCHT's _FemaleBYO folder.</summary>
    public string Gender { get; set; } = "";
    /// <summary>Cross-import key shared by PCHT and SPVS slots that play the same thing (shout form ID + phase).</summary>
    public string Link { get; set; } = "";
    /// <summary>DDF: who says the line (actor, target, player…) and whether the mouth is free.</summary>
    public string Speaker { get; set; } = "";
    /// <summary>DDF: the sex the speaker must have for the line to play (male | female; empty = either), from its conditions.</summary>
    public string SpeakerSex { get; set; } = "";
    /// <summary>DDF: the player's sex the line needs (playerSex condition; empty = either).</summary>
    public string PlayerSex { get; set; } = "";
    public string Mouth { get; set; } = "";
    /// <summary>DDF: line | question | answer; the line or pair ID in the dialogue pack.</summary>
    public string Part { get; set; } = "";
    public string EntryId { get; set; } = "";
}

public sealed class GruntCatalog
{
    public const int CurrentVersion = 1;
    public int Version { get; set; } = CurrentVersion;
    public string Target { get; set; } = "";
    /// <summary>Where the definitions came from: built-in (shipped snapshot) or the installed mod's files.</summary>
    public string Source { get; set; } = "built-in";
    /// <summary>The mod version or the files the definitions were read from, for the UI.</summary>
    public string SourceInfo { get; set; } = "";
    public List<GruntEventDef> Events { get; set; } = new();
}

/// <summary>A user's custom event definitions, stored in the library and shared by all projects of the target.</summary>
public sealed class GruntCustomEvents
{
    public const string Format = "dbvo-studio-player-grunts-events";
    /// <summary>Marks the file as DBVO Studio custom events (also checked on import).</summary>
    public string Kind { get; set; } = Format;
    public int Version { get; set; } = GruntCatalog.CurrentVersion;
    public List<GruntEventDef> Events { get; set; } = new();
}

/// <summary>A Player Grunts project: the audio assigned to one target mod's events, and how to export it.</summary>
public sealed class GruntProject
{
    public string Id { get; set; } = NewId.Short();
    public string Name { get; set; } = "";
    public string Target { get; set; } = GruntTargets.Pcht;
    /// <summary>The DBVO voice pack whose voice the Voice Changer and text-to-speech use (optional).</summary>
    public string VoicePackId { get; set; } = "";
    /// <summary>female | male | both (PCHT MPCHT packs can serve both menus).</summary>
    public string Gender { get; set; } = "female";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public Dictionary<string, GruntEventState> Events { get; set; } = new();
    public PchtExportSettings Pcht { get; set; } = new();
    public SpvsExportSettings Spvs { get; set; } = new();
    public DdfExportSettings Ddf { get; set; } = new();
    public PpaExportSettings Ppa { get; set; } = new();
    public OStimExportSettings Ostim { get; set; } = new();
    public GruntAudioSettings Audio { get; set; } = new();
    public string OutputFolder { get; set; } = "";
    public DateTime? LastExportUtc { get; set; }
    /// <summary>Data-relative paths the last export wrote (so a new export can clean up only its own old files).</summary>
    public List<string> ExportedFiles { get; set; } = new();
    public string LastReport { get; set; } = "";
    /// <summary>Text-to-speech work in progress, by event|slot|line: the texts and every try until one is saved to the event.</summary>
    public Dictionary<string, GruntDraft> Drafts { get; set; } = new();
    /// <summary>The project's effect presets (reverbs, filters, voices), editable in Setup; empty = the built-in ones.</summary>
    public List<Audio.EffectPreset> Effects { get; set; } = new();
    /// <summary>The preset the line toggle and "all lines of this event" use.</summary>
    public string DefaultEffect { get; set; } = "inner";
    /// <summary>Write time of the subtitles .toml when it was last written or read (a newer file is read back in).</summary>
    public long SubtitlesTomlTicks { get; set; }
}

/// <summary>The text-to-speech workspace of one event (or shout part, or line being redone): kept until saved or discarded.</summary>
public sealed class GruntDraft
{
    public string EventId { get; set; } = "";
    public string Slot { get; set; } = "";
    /// <summary>Set when the workspace makes new tries for an existing line (Save replaces its audio).</summary>
    public string ReplaceLineId { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public string Spoken { get; set; } = "";
    public List<GruntTry> Tries { get; set; } = new();
    public string SelectedId { get; set; } = "";
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}

public sealed class GruntTry
{
    public string Id { get; set; } = NewId.Short();
    /// <summary>Relative to the project folder.</summary>
    public string File { get; set; } = "";
    public string Spoken { get; set; } = "";
    public double Seconds { get; set; }
    /// <summary>Engine, model, stability, speed, seed: shown with the try.</summary>
    public string Settings { get; set; } = "";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public sealed class GruntEventState
{
    public List<GruntLine> Lines { get; set; } = new();
    /// <summary>Left out of the export on purpose (shown as "skipped", not as missing).</summary>
    public bool Skipped { get; set; }
    public string Note { get; set; } = "";
}

/// <summary>One audio file assigned to an event.</summary>
public sealed class GruntLine
{
    public string Id { get; set; } = NewId.Short();
    /// <summary>
    /// The audio: an absolute path to the user's own file (imported files are referenced, not copied), or a path relative to
    /// the project folder for recordings and generated takes ("audio\..."), which the project owns.
    /// </summary>
    public string Source { get; set; } = "";
    /// <summary>import | recording | generated</summary>
    public string Origin { get; set; } = "import";
    /// <summary>Subtitle (SPVS .toml); shout words for slots.</summary>
    public string Text { get; set; } = "";
    /// <summary>Text-to-speech lines: what the voice was given, with [tags] and formatting.</summary>
    public string Spoken { get; set; } = "";
    /// <summary>SPVS script-based events: the file name to export as (no extension). Empty = numbered.</summary>
    public string FileName { get; set; } = "";
    /// <summary>SPVS events (not shouts): the mouth stays still while this line plays (inner thoughts, narration). Exported as .xwm, which SPVS plays without lip sync.</summary>
    public bool LipsOff { get; set; }
    /// <summary>Slots events: the slot this line fills.</summary>
    public string Slot { get; set; } = "";
    public double DurationSeconds { get; set; }
    public int SampleRate { get; set; }
    public int Channels { get; set; }
    public double? Lufs { get; set; }
    public double? PeakDb { get; set; }
    public DateTime AddedUtc { get; set; } = DateTime.UtcNow;
    /// <summary>Reverb is applied to the file itself (inner thoughts, narration); the original is kept in the project to take it off.</summary>
    public bool Reverb { get; set; }
    /// <summary>The effect preset on the file (with <see cref="Reverb"/> on); empty = "inner" (files from 8.2.0).</summary>
    public string EffectId { get; set; } = "";
    /// <summary>Soften peaks on the file (after its effect, if any); the original is kept in the project, as for effects.</summary>
    public bool Soften { get; set; }
    /// <summary>Non-destructive trim and fades, applied when listening and exporting (seconds / milliseconds; 0 = none).</summary>
    public double TrimStart { get; set; }
    public double TrimEnd { get; set; }
    public double FadeInMs { get; set; }
    public double FadeOutMs { get; set; }
    /// <summary>Length and write time of the file the reverb wrote: a file changed since then isn't replaced by the original unasked.</summary>
    public string ReverbStamp { get; set; } = "";
}

public sealed class PchtExportSettings
{
    /// <summary>Multi Voice Packs support (MPCHT): a PCHTV_&lt;prefix&gt;.esp voice set players pick per character.</summary>
    public bool Multi { get; set; }
    /// <summary>MPCHT prefix: letters and digits only (also the sound folder and the voice type names).</summary>
    public string Prefix { get; set; } = "";
    /// <summary>MPCHT: the name shown in the PC Head Tracking MCM.</summary>
    public string FullName { get; set; } = "";
    /// <summary>Standard PCHT: the name of the plugin that lists the extra lines (overrides the base sound descriptors).</summary>
    public string PluginName { get; set; } = "";
    /// <summary>Write the FormList Manipulator .ini an MPCHT voice set needs.</summary>
    public bool WriteFlmIni { get; set; } = true;
    /// <summary>Shouts: also write the Dawnguard and Dragonborn shouts (PC Head Tracking - Patch.esp).</summary>
    public bool PatchShouts { get; set; } = true;
}

public sealed class SpvsExportSettings
{
    /// <summary>FemaleCustom01..05 or MaleCustom01..05.</summary>
    public string Slot { get; set; } = "FemaleCustom01";
    /// <summary>Script-based (Audio Util) folders: every event, any file names and counts, subtitles.</summary>
    public bool ScriptBased { get; set; } = true;
    /// <summary>Vanilla-based (dialogue) fixed file names for attacks, hits, breathing and death.</summary>
    public bool VanillaBased { get; set; } = true;
    /// <summary>Write a .toml subtitle file next to each line that has text.</summary>
    public bool Subtitles { get; set; } = true;
    /// <summary>Subtitle language code: en, ja, zh, fr, de, it, pl, es, ru, or a lowercase language name.</summary>
    public string SubtitleLanguage { get; set; } = "en";
}

public sealed class DdfExportSettings
{
    /// <summary>The dialogue packs (pack.id) the project voices: originals (read only) or your own copies.</summary>
    public List<string> Packs { get; set; } = new();
    /// <summary>player | voicetype | npc</summary>
    public string Mode { get; set; } = "player";
    /// <summary>Player: the voice profile DDF groups the files under (one voice in DDF's menu). Not "auto".</summary>
    public string VoiceProfile { get; set; } = "";
    /// <summary>Player: the name DDF shows for the voice (pack.name).</summary>
    public string DisplayName { get; set; } = "";
    /// <summary>Folder under Sound\TMSDynamicDialogue and TMSDynamicDialogue\Packs that holds this pack's files.</summary>
    public string Root { get; set; } = "";
    /// <summary>Voice type mode: the voice type editor IDs that get this voice (e.g. FemaleSultry).</summary>
    public List<string> VoiceTypes { get; set; } = new();
    /// <summary>NPC mode: each NPC and the new voice type it gets.</summary>
    public List<DdfNpc> Npcs { get; set; } = new();
    /// <summary>NPC modes: put the audio in one BSA with a small plugin that loads it (otherwise loose files).</summary>
    public bool Bsa { get; set; } = true;
    /// <summary>NPC modes: the plugin (and BSA) name without extension; empty = "DDF - &lt;project name&gt;".</summary>
    public string PluginName { get; set; } = "";
    /// <summary>Write the dialogue JSON of each copy the project voices (off when another project ships the copy).</summary>
    public bool WriteDialogueCopies { get; set; } = true;
    /// <summary>
    /// What the voice is given for each line, by "eventId|slotId", where it differs from the default (the subtitle without
    /// {partnerName}). The text-to-speech window, the line's own box and the bulk tools read and write it.
    /// </summary>
    public Dictionary<string, string> Spoken { get; set; } = new();
    /// <summary>The subtitle each own spoken text was written for (a newer subtitle shows the line as saying older words).</summary>
    public Dictionary<string, string> SpokenBase { get; set; } = new();
}

public sealed class DdfNpc
{
    /// <summary>Plugin|FormID, e.g. Skyrim.esm|013BAB (the ID without the load order byte).</summary>
    public string Ref { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>The editor ID of the new voice type this NPC gets.</summary>
    public string VoiceType { get; set; } = "";
}

public sealed class PpaExportSettings
{
    /// <summary>The .toml name and the folder under Sound\Fx that holds the WAV files (letters, digits, _ and -).</summary>
    public string PackName { get; set; } = "";
    /// <summary>player | npc</summary>
    public string Who { get; set; } = "player";
    /// <summary>NPCs: female | male | any (the player's sex comes from the project's voice).</summary>
    public string Sex { get; set; } = "female";
    public List<string> VoiceTypes { get; set; } = new();
    /// <summary>NPC base records as Plugin|FormID.</summary>
    public List<string> NpcIds { get; set; } = new();
    /// <summary>Race records as Plugin|FormID.</summary>
    public List<string> Races { get; set; } = new();
    public double MasterVolume { get; set; } = 1.0;
    /// <summary>Kept from an imported pack and written back as it was.</summary>
    public List<string> Inherits { get; set; } = new();
    /// <summary>Write a .lip next to each WAV that has text (only used with PPA's expression system).</summary>
    public bool WriteLip { get; set; }
    /// <summary>The project's settings for each group, by event ID (missing = the group's defaults).</summary>
    public Dictionary<string, PpaPreset> Presets { get; set; } = new();
    /// <summary>This project's own groups (imported or added here), next to the built-in ones.</summary>
    public List<GruntEventDef> Groups { get; set; } = new();
    /// <summary>Text-to-speech prompts and how many takes bulk generation makes, by event ID (missing = the group's defaults).</summary>
    public Dictionary<string, PpaPrompts> Prompts { get; set; } = new();
    /// <summary>This project's own groups that were removed, with their settings (Restore puts them back).</summary>
    public List<GruntEventDef> RemovedGroups { get; set; } = new();
    public Dictionary<string, PpaPreset> RemovedPresets { get; set; } = new();
}

/// <summary>An OStim Standalone voice set: one ESL (voice type, sounds, conditions, dialogue) and its voice-set JSON.</summary>
public sealed class OStimExportSettings
{
    /// <summary>The name OStim's MCM shows for the voice set (empty = the project's name).</summary>
    public string VoiceName { get; set; } = "";
    /// <summary>The plugin's name without extension (empty = "&lt;project name&gt; OStim Voice").</summary>
    public string PluginName { get; set; } = "";
    /// <summary>The editor ID of the new voice type (the voice set's own voice; dialogue files are under it).</summary>
    public string VoiceType { get; set; } = "";
    /// <summary>The folder under Soundx that holds the sound files (letters, digits, _ and -).</summary>
    public string Root { get; set; } = "";
    /// <summary>mcm (only when picked in OStim's MCM) | player (the player automatically) | npcs (voice types, NPCs, races)</summary>
    public string Who { get; set; } = "mcm";
    /// <summary>who = npcs: voice types, NPC base records and races as Plugin|FormID (the voice set's aliases).</summary>
    public List<string> VoiceTypes { get; set; } = new();
    public List<string> NpcIds { get; set; } = new();
    public List<string> Races { get; set; } = new();
    /// <summary>who = npcs: give the NPCs listed by ID the new voice type with SkyPatcher (their dialogue then plays as normal dialogue).</summary>
    public bool GiveNpcsVoiceType { get; set; }
    /// <summary>This project's own groups (sound: Kind pool; dialogue: Kind slots); Key holds the condition.</summary>
    public List<GruntEventDef> Groups { get; set; } = new();
    /// <summary>Sound groups: text-to-speech prompts and takes to make, by event ID (missing = the group's defaults).</summary>
    public Dictionary<string, PpaPrompts> Prompts { get; set; } = new();
    /// <summary>Dialogue groups: the written lines (subtitles), by event ID.</summary>
    public Dictionary<string, List<OStimLine>> Lines { get; set; } = new();
    /// <summary>Kept from earlier versions (line IDs are random now).</summary>
    public int NextLine { get; set; } = 1;
    /// <summary>
    /// The plugin's form IDs (local, 0x800 and up) by what they are for: vt, quest, perk:&lt;condition&gt;, sndr:/dial:/dlbr:&lt;event&gt;,
    /// info:&lt;event&gt;|&lt;line&gt;. Kept between exports so updates keep their IDs and .fuz names; removed items keep theirs until
    /// Renumber.
    /// </summary>
    public Dictionary<string, uint> Ids { get; set; } = new();
    /// <summary>Written lines removed from a group, by event ID (Restore puts them back with their audio).</summary>
    public Dictionary<string, List<OStimLine>> RemovedLines { get; set; } = new();
    /// <summary>The project's own groups that were removed (Restore puts them back).</summary>
    public List<GruntEventDef> RemovedGroups { get; set; } = new();
}

/// <summary>One written line of an OStim dialogue group: one INFO in the plugin, one .fuz.</summary>
public sealed class OStimLine
{
    public string Id { get; set; } = "";
    /// <summary>The subtitle (the INFO's response text and the .lip text).</summary>
    public string Text { get; set; } = "";
}

/// <summary>A PPA group's text-to-speech prompts: bulk generation makes <see cref="Takes"/> takes, cycling through them.</summary>
public sealed class PpaPrompts
{
    public List<string> Texts { get; set; } = new();
    public int Takes { get; set; } = 5;
}

/// <summary>One [[VoicePreset]] of a PPA voice config, without its Sounds (the export writes those).</summary>
public sealed class PpaPreset
{
    /// <summary>The preset's Name in the .toml (empty = from the group's folder).</summary>
    public string Name { get; set; } = "";
    public int Priority { get; set; }
    /// <summary>Who, on top of the project's setting: Sex values (0 male, 1 female), base IDs, voice types, races.</summary>
    public List<int> Sex { get; set; } = new();
    public List<string> BaseIds { get; set; } = new();
    public List<string> VoiceTypes { get; set; } = new();
    public List<string> Races { get; set; } = new();
    public List<string> PenetratedSites { get; set; } = new();
    public List<string> PenetratingSites { get; set; } = new();
    public List<string> Contexts { get; set; } = new();
    /// <summary>"" (not written) | Auto | Penetrated | Penetrating</summary>
    public string Role { get; set; } = "";
    public double? SpeedMin { get; set; }
    public double? SpeedMax { get; set; }
    public double? DepthMin { get; set; }
    public double? DepthMax { get; set; }
    public double? GirthMin { get; set; }
    public double? GirthMax { get; set; }
    public bool? HasPenis { get; set; }
    /// <summary>Predicate lines this tool doesn't edit, kept as they were ("Key = value").</summary>
    public List<string> ExtraPredicates { get; set; } = new();
    public List<PpaTrigger> Triggers { get; set; } = new();
}

public sealed class PpaTrigger
{
    /// <summary>Interval | Speed | Random | Ejaculate | CumInVagina | CumInAnus | CumInMouth | CumOnBody</summary>
    public string Type { get; set; } = "Interval";
    public double? Interval { get; set; }
    public List<double> SpeedRange { get; set; } = new();
    public List<double> Gap { get; set; } = new();
    public string Site { get; set; } = "";
    public string Role { get; set; } = "";
    public double? RandomChance { get; set; }
    public double? MinDelay { get; set; }
    public double? Delay { get; set; }
    /// <summary>Trigger lines this tool doesn't edit, kept as they were.</summary>
    public List<string> Extra { get; set; } = new();
}

public sealed class GruntAudioSettings
{
    /// <summary>wav | xwm | fuz</summary>
    public string Format { get; set; } = "wav";
    /// <summary>Bring every file to the same loudness (EBU R128 integrated) on export.</summary>
    public bool Normalize { get; set; } = true;
    public double TargetLufs { get; set; } = -18;
    /// <summary>Peak ceiling after the gain (dBTP).</summary>
    public double PeakDb { get; set; } = -1.5;
    /// <summary>Extra gain after normalizing, e.g. to sit grunts under dialogue.</summary>
    public double GainDb { get; set; }
    public int SampleRate { get; set; } = 44100;
    /// <summary>Soften peaks on every file at export, before the loudness: "" (off), "standard" or "strong".</summary>
    public string SoftenPeaks { get; set; } = "";
}
