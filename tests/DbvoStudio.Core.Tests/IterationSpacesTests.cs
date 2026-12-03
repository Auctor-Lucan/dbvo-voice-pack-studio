using DbvoStudio.Core.Naming;
using DbvoStudio.Core.Projects;
using Xunit;

namespace DbvoStudio.Core.Tests;

/// <summary>Iterations replace only the alias: the topic text's spacing stays, so DBVO finds the file by the in-game text.</summary>
public class IterationSpacesTests
{
    [Fact]
    public void A_squeezed_iteration_gets_the_topic_texts_double_spaces_back()
    {
        Assert.Equal("Delighted.  My name is Alex.", IterationSpaces.Rebuild("Delighted.  My name is <Alias=Player>.", "Delighted. My name is Alex."));
        Assert.Equal("Well met.  My name is Rose.  And you are?", IterationSpaces.Rebuild("Well met.  My name is <Alias=Player>.  And you are?", "Well met. My name is Rose. And you are?"));
        Assert.Equal("I am Little Dragon.  I'd like to talk to you.", IterationSpaces.Rebuild("I am <Alias=Player>.  I'd like to talk to you.", "I am Little Dragon. I'd like to talk to you."));
    }

    [Fact]
    public void Right_or_hand_written_iterations_and_lines_without_a_double_space_are_left_alone()
    {
        Assert.Null(IterationSpaces.Rebuild("Delighted.  My name is <Alias=Player>.", "Delighted.  My name is Alex."));
        Assert.Null(IterationSpaces.Rebuild("Delighted.  My name is <Alias=Player>.", "Something I typed myself."));
        Assert.Null(IterationSpaces.Rebuild("I'm <Alias=Player>. Now tell me who you are.", "I'm Alex. Now tell me who you are."));
    }

    [Fact]
    public void Repair_fixes_a_mods_saved_iterations_and_the_patch_keeps_its_takes()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dbvo-iter-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var lib = new Library(Path.Combine(dir, "lib"));
            var line = new Phase1Line { Original = "Delighted.  My name is <Alias=Player>.", Variants = { "Delighted. My name is Alex.", "Delighted. My name is Rose." } };
            var mod = new Mod { Name = "Names" };
            mod.Plugins.Add(new ModPlugin { FileName = "names.txt", Lines = { line } });
            // the patch as it was made from the squeezed iterations: one take per line
            var voice = new VoicePack { Naming = NamingMode.Legacy };
            var patch = new DbvoPatch { ModIds = { mod.Id } };
            new Phase2Service(lib, new AppSettings()).Sync(patch, voice, new[] { mod });
            foreach (var l in patch.Lines)
            {
                var t = new Take { SpokenText = l.Spoken, WavPath = "x.wav" };
                l.Takes.Add(t); l.SelectedTakeId = t.Id; l.Status = Phase2Status.Generated;
            }
            var ids = patch.Lines.ToDictionary(l => l.FinalLine.Replace("  ", " "), l => l.LineId);

            Assert.Equal(2, IterationSpaces.Repair(mod));
            Assert.Equal(new[] { "Delighted.  My name is Alex.", "Delighted.  My name is Rose." }, line.Variants);
            Assert.Equal(0, IterationSpaces.Repair(mod)); // once is enough

            var rep = new Phase2Service(lib, new AppSettings()).Sync(patch, voice, new[] { mod });
            Assert.Equal(2, patch.Lines.Count);
            Assert.All(patch.Lines, l =>
            {
                Assert.Contains("  ", l.FinalLine);
                Assert.Single(l.Takes);
                Assert.Equal(Phase2Status.Generated, l.Status);
                Assert.Equal(LineNaming.Key(l.FinalLine, NamingMode.Legacy), l.Key);
                Assert.Equal(ids[l.FinalLine.Replace("  ", " ")], l.LineId); // the same take folder
            });
            Assert.Equal(2, rep.Carried);
            Assert.Equal("Delighted.__My_name_is_Alex.", LineNaming.Legacy(patch.Lines.First(l => l.FinalLine.Contains("Alex")).FinalLine));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
