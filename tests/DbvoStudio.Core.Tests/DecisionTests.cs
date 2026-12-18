using DbvoStudio.Core.Projects; using DbvoStudio.Core.Rules; using Xunit;
namespace DbvoStudio.Core.Tests;
public class DecisionTests
{
    static Phase1Line N(string t = "<Lie> Nope.", LineKind k = LineKind.Broken) => new() { Original = t, Kind = k };
    [Fact] public void Approve_voices_an_empty_flagged_line_as_written() { var l = N(); Phase1Service.Approve(l); Assert.True(l.Voiced); Assert.False(l.IsFlagged); Assert.True(l.Reviewed); Assert.False(l.NeedsOverride); Assert.Equal(new[] { "<Lie> Nope." }, l.TopicLines()); }
    [Fact] public void Voice_does_the_same() { var l = N(); Phase1Service.SetVoice(l, true); Assert.True(l.Voiced); Assert.False(l.IsFlagged); }
    [Fact] public void Approve_repairs_a_line_the_old_Approve_silenced() { var l = N(); l.VoiceApproved = false; l.FixApproved = false; l.Reviewed = true; Phase1Service.Approve(l); Assert.True(l.Voiced); Assert.False(l.IsFlagged); }
    [Fact] public void Approve_leaves_an_empty_silenced_line_silent_however_often() { var l = N(); Phase1Service.SetVoice(l, false); Phase1Service.Approve(l); Phase1Service.Approve(l); Assert.False(l.Voiced); Assert.Null(l.Final); Assert.False(l.IsFlagged); }
    [Fact] public void Approve_voices_a_flagged_line_that_has_text() { var l = N("<Alias=X>..."); Phase1Service.SetFinal(l, "<Alias=X>...?"); Assert.True(l.IsFlagged); Assert.False(l.Voiced); Phase1Service.Approve(l); Assert.True(l.Voiced); Assert.False(l.IsFlagged); Assert.True(l.NeedsOverride); }
    [Fact] public void A_reworded_line_that_passes_is_approved_as_it_stands() { var l = N("No. *laughs*"); Phase1Service.SetFinal(l, "No. (laughs)"); Phase1Service.Approve(l); Assert.True(l.Voiced); Assert.True(l.NeedsOverride); Assert.False(l.IsFlagged); }
    [Fact] public void Silent_unflags_without_voicing_and_defaults_flag_again() { var l = N(); Phase1Service.SetVoice(l, false); Assert.False(l.Voiced); Assert.False(l.IsFlagged); Phase1Service.SetVoice(l, null); Assert.True(l.IsFlagged); Assert.False(l.Reviewed); }
    [Fact] public void Approve_keeps_a_silenced_line_with_text_silent() { var l = new Phase1Line { Original = "Hi.", Suggested = "Hi.", Final = "Hi.", Kind = LineKind.Valid, VoiceApproved = false }; Phase1Service.Approve(l); Assert.False(l.Voiced); }
    [Fact] public void Use_suggestions_keeps_the_text_when_there_is_none() { var l = N(); Phase1Service.Approve(l); Phase1Service.AcceptSuggestion(l); Assert.True(l.Voiced); }
    [Fact] public void Emptying_an_approved_line_flags_it_again() { var l = N(); Phase1Service.Approve(l); Phase1Service.SetFinal(l, ""); Assert.True(l.IsFlagged); Assert.False(l.Reviewed); }
    [Fact] public void Bracket_line_stays_silent_on_Approve_and_is_voiced_on_Voice() { var l = N("[Remain Silent]"); Phase1Service.Approve(l); Assert.False(l.Voiced); Assert.False(l.IsFlagged); Phase1Service.SetVoice(l, true); Assert.True(l.Voiced); }
    [Fact] public void Iterations_are_untouched_by_Approve() { var l = N("<Alias=X> sent me."); l.Variants.Add("Alvor sent me."); Phase1Service.Approve(l); Assert.Equal(new[] { "Alvor sent me." }, l.TopicLines()); Assert.False(l.IsFlagged); }
    [Fact] public void Old_reviewed_mark_is_kept() { var p = new ModPlugin(); var l = N(); l.Reviewed = true; p.Lines.Add(l); Assert.Empty(Phase1Service.UnreviewedFlags(p)); }
    [Fact] public void A_non_breaking_space_at_the_end_is_trimmed_like_a_space() { var nb = ((char)0xA0).ToString(); var r = ScriptRules.Classify("That's vague." + nb, null); Assert.Equal(LineKind.Fixed, r.Kind); Assert.Equal("That's vague.", r.Final); Assert.False(ScriptRules.IsVoiceReady(nb + "Hi.")); Assert.NotEmpty(ScriptRules.Explain("Hi." + nb)); Assert.Equal(LineKind.Valid, ScriptRules.Classify("Hi" + nb + "there.", null).Kind); }
}
