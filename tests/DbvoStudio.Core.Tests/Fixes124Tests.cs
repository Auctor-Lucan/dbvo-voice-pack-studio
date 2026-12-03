using DbvoStudio.Core.Projects;

namespace DbvoStudio.Core.Tests;

/// <summary>12.4.0: what "Edited since take" and "Failed" mean (Phase 2 and NPC Revoice; Voiced Books keeps failed parts with edited ones).</summary>
public class Fixes124Tests
{
    private static Phase2Line Line(string spoken, string? takeText, Phase2Status status)
    {
        var l = new Phase2Line { LineId = NewId.Short(), Spoken = spoken, Status = status };
        if (takeText != null) { var t = new Take { SpokenText = takeText }; l.Takes.Add(t); l.SelectedTakeId = t.Id; }
        return l;
    }

    [Fact]
    public void Edited_since_take_means_the_text_changed_after_the_take_and_nothing_else()
    {
        // "Edited since take": the line has a take, and its spoken text is no longer what the take says.
        Assert.True(Line("[Curious] Why?", "Why?", Phase2Status.Stale).IsTextEdited);
        Assert.True(Line("[Curious] Why?", "Why?", Phase2Status.Generated).IsTextEdited); // status not refreshed yet: the text decides
        Assert.False(Line("Why?", "Why?", Phase2Status.Generated).IsTextEdited);
        Assert.False(Line("Why?", null, Phase2Status.Pending).IsTextEdited);              // no take: not generated
        // A line whose last attempt failed is only Failed, whatever its text.
        Assert.False(Line("Why?", "Why?", Phase2Status.Failed).IsTextEdited);
        Assert.False(Line("[Curious] Why?", "Why?", Phase2Status.Failed).IsTextEdited);
        // Voiced Books still counts a failed part with an older take as edited.
        Assert.True(Line("Why?", "Why?", Phase2Status.Failed).IsEdited);
    }

    [Fact]
    public void Generate_edited_leaves_failed_lines_out()
    {
        var patch = new DbvoPatch();
        var tagged = Line("[Curious] Why?", "Why?", Phase2Status.Stale);
        var failed = Line("[Curious] How?", "How?", Phase2Status.Failed);
        var current = Line("Yes.", "Yes.", Phase2Status.Generated);
        patch.Lines.AddRange(new[] { tagged, failed, current });
        var edited = Phase2Service.Eligible(patch, false, null, edited: true);
        Assert.Equal(new[] { tagged.LineId }, edited.Select(l => l.LineId));
        // The Failed choice sends the failed lines by id, and those are picked whatever their status.
        Assert.Equal(new[] { failed.LineId }, Phase2Service.Eligible(patch, false, new[] { failed.LineId }).Select(l => l.LineId));
    }
}

/// <summary>12.4.2: a player-name line written out once per player name goes into the topic file name by name; the line with the alias stays out.</summary>
[Collection("PlayerNameSetting")] // changes a setting other tests read: never at the same time as them
public class PlayerNameIterationTests
{
    [Fact]
    public void Player_name_iterations_are_voiced_and_the_alias_line_is_not()
    {
        var before = Phase1Line.PlayerNamesVoicedByDefault;
        try
        {
            Phase1Line.PlayerNamesVoicedByDefault = false; // the default: <Alias=Player> lines aren't voiced themselves
            var l = new Phase1Line { Original = "I'm <Alias=Player>. Now tell me who you are.", Final = "I'm <Alias=Player>. Now tell me who you are." };
            l.Variants = new List<string> { "I'm Alessandra. Now tell me who you are.", "I'm Alex. Now tell me who you are." };
            Assert.Equal(new[] { "I'm Alessandra. Now tell me who you are.", "I'm Alex. Now tell me who you are." }, l.TopicLines().ToArray());
        }
        finally { Phase1Line.PlayerNamesVoicedByDefault = before; }
    }
}
