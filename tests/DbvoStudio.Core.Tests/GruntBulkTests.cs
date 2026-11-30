using DbvoStudio.Core.Grunts;
using DbvoStudio.Core.Projects;
using Xunit;

namespace DbvoStudio.Core.Tests;

/// <summary>Player Grunts Tool bulk tools: spoken texts, tag operations, scopes, generation plans and billing estimates.</summary>
public class GruntBulkTests
{
    private static GruntSlotDef Slot(string id, string text, string speakerSex = "", string playerSex = "") =>
        new() { Id = id, EntryId = id, Part = "line", Text = text, SpeakerSex = speakerSex, PlayerSex = playerSex, Label = id };

    private static (GruntProject Proj, List<GruntEventDef> Events) Ddf()
    {
        var proj = new GruntProject { Target = GruntTargets.Ddf, Gender = "female" };
        proj.Ddf.Mode = "player";
        var a = new GruntEventDef { Id = "ddf:p1:A", Target = GruntTargets.Ddf, Kind = "slots", PackId = "p1", Label = "A",
            Slots = { Slot("a1", "Mmm, {partnerName}."), Slot("a2", "Yes, like that."), Slot("a3", "He says this.", speakerSex: "male") } };
        var b = new GruntEventDef { Id = "ddf:p1:B", Target = GruntTargets.Ddf, Kind = "slots", PackId = "p1", Label = "B",
            Slots = { Slot("b1", "[British Baleful] Again."), Slot("b2", "For a male player.", playerSex: "male") } };
        var c = new GruntEventDef { Id = "ddf:p2:C", Target = GruntTargets.Ddf, Kind = "slots", PackId = "p2", Label = "C", Slots = { Slot("c1", "{partnerName}") } };
        var events = new List<GruntEventDef> { a, b, c };
        DdfPacks.FilterForVoice(events, proj.Gender, playerVoice: true);
        return (proj, events);
    }

    [Fact]
    public void Spoken_defaults_to_the_subtitle_without_partnerName_and_keeps_only_real_changes()
    {
        var (proj, ev) = Ddf();
        var a = ev[0];
        Assert.Equal("Mmm.", GruntBulk.SpokenFor(proj, a, a.Slots[0]));
        Assert.Equal("", GruntBulk.SpokenFor(proj, ev[2], ev[2].Slots[0])); // only the name: nothing to say

        Assert.True(GruntBulk.SetSpoken(proj, a, a.Slots[0], "  [breathy]   Mmm. "));
        Assert.Equal("[breathy] Mmm.", GruntBulk.SpokenFor(proj, a, a.Slots[0]));
        Assert.True(GruntBulk.HasOwnSpoken(proj, a, a.Slots[0]));
        // The default again (or nothing) removes the own text: the line follows its subtitle again.
        Assert.True(GruntBulk.SetSpoken(proj, a, a.Slots[0], "Mmm."));
        Assert.Empty(proj.Ddf.Spoken);
        Assert.False(GruntBulk.SetSpoken(proj, a, a.Slots[0], ""));

        GruntBulk.SetSpoken(proj, a, a.Slots[1], "[soft] Yes, like that.");
        Assert.Equal(1, GruntBulk.MoveSpoken(proj, "ddf:p1:", "ddf:p1.mine:"));
        Assert.True(proj.Ddf.Spoken.ContainsKey("ddf:p1.mine:A|a2"));
    }

    [Theory]
    [InlineData("add-start", "breathy", true, "[British Baleful] Again.", "[British Baleful, breathy] Again.")]
    [InlineData("add-start", "[breathy]", true, "Again.", "[breathy] Again.")]
    [InlineData("add-start", "breathy", true, "[British Baleful, breathy] Again.", "[British Baleful, breathy] Again.")]
    [InlineData("add-start", "breathy", false, "[British Baleful] Again.", "[breathy] [British Baleful] Again.")]
    [InlineData("add-start", "breathy", false, "[breathy] Again.", "[breathy] Again.")]
    [InlineData("add-start", "breathy", false, "[British Baleful, breathy] Again.", "[British Baleful, breathy] Again.")]
    [InlineData("add-end", "laughs", true, "Again.", "Again. [laughs]")]
    [InlineData("add-end", "laughs", true, "Again. [laughs]", "Again. [laughs]")]
    [InlineData("remove", "breathy", true, "[British Baleful, breathy] Again. [breathy]", "[British Baleful] Again.")]
    [InlineData("remove", "breathy", true, "[breathy] Again.", "Again.")]
    [InlineData("remove", "Baleful", true, "[British Baleful] Again.", "[British Baleful] Again.")]
    public void Tag_operations(string kind, string tag, bool merge, string before, string after) =>
        Assert.Equal(after, GruntBulk.Apply(new GruntBulk.TagOp { Kind = kind, Tag = tag, Merge = merge }, before));

    [Fact]
    public void Find_replace_and_reset()
    {
        Assert.Equal("[soft] Yes, like this.", GruntBulk.Apply(new GruntBulk.TagOp { Kind = "replace", Find = "that", Replace = "this" }, "[soft] Yes, like that."));
        Assert.Equal("Yes, like That.", GruntBulk.Apply(new GruntBulk.TagOp { Kind = "replace", Find = "that", Replace = "x" }, "Yes, like That.")); // case matters
        Assert.Equal("Mmm.", GruntBulk.Apply(new GruntBulk.TagOp { Kind = "reset" }, "[x] Mmm!", "Mmm."));
    }

    [Fact]
    public void Bulk_tag_changes_visible_lines_only_and_undo_restores_every_line()
    {
        var (proj, ev) = Ddf();
        GruntBulk.SetSpoken(proj, ev[1], ev[1].Slots[0], "[British Baleful] Again!");
        var before = System.Text.Json.JsonSerializer.Serialize(proj, Library.Json);
        var op = new GruntBulk.TagOp { Kind = "add-start", Tag = "breathy", Merge = true };

        var preview = GruntBulk.ApplyTags(proj, ev, op, write: false);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(proj, Library.Json), before); // a preview changes nothing
        // a1, a2, b1 visible (a3 male speaker and b2 male player hidden); c1 has nothing to say and is left alone.
        Assert.Equal(4, preview.Lines);
        Assert.Equal(3, preview.Changed);
        Assert.Equal(2, preview.Hidden);

        var r = GruntBulk.ApplyTags(proj, ev, op, write: true);
        Assert.Equal(3, r.Changed);
        Assert.Equal("[breathy] Mmm.", GruntBulk.SpokenFor(proj, ev[0], ev[0].Slots[0]));
        Assert.Equal("[British Baleful, breathy] Again!", GruntBulk.SpokenFor(proj, ev[1], ev[1].Slots[0]));
        Assert.DoesNotContain(proj.Ddf.Spoken.Keys, k => k.EndsWith("|a3") || k.EndsWith("|b2"));
        Assert.Equal(0, GruntBulk.ApplyTags(proj, ev, op, write: true).Changed); // a second run finds the tag there

        // One save = one undo step: putting back the file saved before the bulk tag restores every line.
        var undone = System.Text.Json.JsonSerializer.Deserialize<GruntProject>(before, Library.Json)!;
        Assert.Equal("Mmm.", GruntBulk.SpokenFor(undone, ev[0], ev[0].Slots[0]));
        Assert.Equal("[British Baleful] Again!", GruntBulk.SpokenFor(undone, ev[1], ev[1].Slots[0]));

        // Reset goes back to the subtitle (the own texts are removed).
        var reset = GruntBulk.ApplyTags(proj, ev, new GruntBulk.TagOp { Kind = "reset" }, write: true);
        Assert.Equal(3, reset.Changed);
        Assert.Empty(proj.Ddf.Spoken);
    }

    [Fact]
    public void Scope_counts_leave_hidden_lines_out()
    {
        var (proj, ev) = Ddf();
        proj.Events["ddf:p1:A"] = new GruntEventState { Lines = { new GruntLine { Slot = "a2", Source = "x.wav" } } };
        var all = GruntBulk.Count(proj, GruntBulk.EventsIn(ev, new GruntBulk.Scope()));
        Assert.Equal(new GruntBulk.ScopeCount(4, 3, 2, 1), all);
        var pack = GruntBulk.Count(proj, GruntBulk.EventsIn(ev, new GruntBulk.Scope { Kind = "pack", PackId = "P1" }));
        Assert.Equal(new GruntBulk.ScopeCount(3, 2, 2, 1), pack);
        var sel = GruntBulk.Count(proj, GruntBulk.EventsIn(ev, new GruntBulk.Scope { Kind = "events", EventIds = { "ddf:p1:B" } }));
        Assert.Equal(new GruntBulk.ScopeCount(1, 1, 1, 0), sel);
    }

    [Fact]
    public void Plan_skips_lines_with_audio_unless_redo()
    {
        var (proj, ev) = Ddf();
        proj.Events["ddf:p1:A"] = new GruntEventState { Lines = { new GruntLine { Id = "L1", Slot = "a2", Source = "x.wav" } } };
        GruntBulk.SetSpoken(proj, ev[0], ev[0].Slots[0], "[breathy] Mmm.");

        var plan = GruntBulk.MakePlan(proj, ev, redo: false);
        Assert.Equal(new[] { "a1", "b1" }, plan.Items.Select(i => i.Slot));
        Assert.Equal(1, plan.KeptWithAudio);
        Assert.Equal(1, plan.Empty); // c1: only {partnerName}
        Assert.Equal(2, plan.Hidden);
        Assert.Equal("[breathy] Mmm.", plan.Items[0].Spoken);
        Assert.Equal("Mmm, {partnerName}.", plan.Items[0].Text); // the subtitle stays the .lip text

        var redo = GruntBulk.MakePlan(proj, ev, redo: true);
        Assert.Equal(new[] { "a1", "a2", "b1" }, redo.Items.Select(i => i.Slot));
        Assert.Equal("L1", redo.Items[1].ReplaceLineId);
        Assert.Equal(1, redo.Redone);

        proj.Events["ddf:p1:B"] = new GruntEventState { Skipped = true };
        var skipped = GruntBulk.MakePlan(proj, ev, redo: false);
        Assert.Equal(new[] { "a1" }, skipped.Items.Select(i => i.Slot));
        Assert.Equal(1, skipped.SkippedEvents);
    }

    [Fact]
    public void Ppa_plan_cycles_prompts_and_tags_change_the_prompts()
    {
        var proj = new GruntProject { Target = GruntTargets.Ppa };
        var groups = PpaCatalog.BuiltInEvents();
        var moan = groups.First(g => g.Folder == "moan_calm");
        var talk = groups.First(g => g.Folder == "talk");
        Assert.NotEmpty(GruntBulk.PromptsFor(proj, moan).Texts);
        Assert.Empty(GruntBulk.PromptsFor(proj, talk).Texts); // words are the user's to write

        GruntBulk.SetPrompts(proj, moan, new[] { "[soft moan] Mmm...", " ", "[breathy] Ahh..." }, 5);
        var plan = GruntBulk.MakePlan(proj, new List<GruntEventDef> { moan, talk }, redo: false);
        Assert.Equal(5, plan.Items.Count);
        Assert.Equal(new[] { "[soft moan] Mmm...", "[breathy] Ahh...", "[soft moan] Mmm...", "[breathy] Ahh...", "[soft moan] Mmm..." }, plan.Items.Select(i => i.Spoken));
        Assert.Equal("Mmm...", plan.Items[0].Text);
        Assert.Equal(1, plan.Empty); // talk: no prompts

        var r = GruntBulk.ApplyTags(proj, new List<GruntEventDef> { moan, talk }, new GruntBulk.TagOp { Kind = "add-start", Tag = "trembling", Merge = true }, write: true);
        Assert.Equal(2, r.Changed);
        Assert.Equal("[soft moan, trembling] Mmm...", GruntBulk.PromptsFor(proj, moan).Texts[0]);
        Assert.Equal(5, GruntBulk.PromptsFor(proj, moan).Takes);
        Assert.False(proj.Ppa.Prompts.ContainsKey(talk.Id)); // nothing changed there: it keeps following its defaults

        GruntBulk.SetPrompts(proj, moan, new[] { "x" }, 1000);
        Assert.Equal(GruntBulk.MaxTakes, GruntBulk.PromptsFor(proj, moan).Takes);
    }

    [Fact]
    public void Billing_estimate_respects_leading_tags_as_context()
    {
        var texts = new[] { "[British Baleful] Again.", "[soft moan]", "Plain." };
        var prons = new List<Pronunciation>();
        // With context: the leading tags aren't billed, unless they are all the text (then they stay in the text).
        Assert.Equal("Again.".Length + "[soft moan]".Length + "Plain.".Length, GruntBulk.BilledCharacters(texts, prons, "eleven_v4", true));
        Assert.Equal(texts.Sum(t => t.Length), GruntBulk.BilledCharacters(texts, prons, "eleven_v4", false));
        // eleven_v3 takes no context: everything is billed.
        Assert.Equal(texts.Sum(t => t.Length), GruntBulk.BilledCharacters(texts, prons, "eleven_v3", true));
        // Pronunciation rules change what is sent (and billed).
        var rule = new List<Pronunciation> { new() { Word = "Again", Replacement = "Uh-gen", Kind = "alias", WholeWord = true } };
        Assert.Equal("Uh-gen.".Length, GruntBulk.BilledCharacters(new[] { "[x] Again." }, rule, "eleven_v4", true));
    }

    // ---------------------------------------------------------------- fix list (bulk sweeps)

    [Fact]
    public void Still_needed_refuses_takes_that_would_be_thrown_away_and_retry_keeps_only_those_still_wanted()
    {
        var (proj, ev) = Ddf();
        var item = new GruntBulk.PlanItem { EventId = "ddf:p1:A", Slot = "a1", Spoken = "Mmm." };
        Assert.Null(GruntBulk.StillNeeded(proj, ev[0], item));
        Assert.NotNull(GruntBulk.StillNeeded(proj, null, item)); // topic gone (pack taken out, copy made)
        proj.Events["ddf:p1:A"] = new GruntEventState { Lines = { new GruntLine { Id = "X", Slot = "a1", Source = "x.wav" } } };
        Assert.Contains("got audio", GruntBulk.StillNeeded(proj, ev[0], item));
        var redo = new GruntBulk.PlanItem { EventId = "ddf:p1:A", Slot = "a1", ReplaceLineId = "X" };
        Assert.Null(GruntBulk.StillNeeded(proj, ev[0], redo)); // the line being redone
        ev[0].Slots.RemoveAll(x => x.Id == "a1"); // the voice's sex changed, or the line was removed from the copy
        Assert.Contains("isn't in the pack", GruntBulk.StillNeeded(proj, ev[0], redo));

        var (p2, e2) = Ddf();
        var failed = new[] { new GruntBulk.PlanItem { EventId = "ddf:p1:A", Slot = "a1" }, new GruntBulk.PlanItem { EventId = "ddf:p1:A", Slot = "a2" }, new GruntBulk.PlanItem { EventId = "ddf:gone:Z", Slot = "z" } };
        p2.Events["ddf:p1:A"] = new GruntEventState { Lines = { new GruntLine { Slot = "a2", Source = "y.wav" } } }; // a2 got audio since
        var retry = GruntBulk.RetryPlan(p2, e2, failed);
        Assert.Equal(new[] { "a1" }, retry.Items.Select(i => i.Slot));
        Assert.Equal(1, retry.Events);
    }

    [Fact]
    public void Start_is_refused_when_what_the_confirm_showed_changed()
    {
        Assert.Null(GruntBulk.CheckExpected(10, 400, true, 10, 400, true));
        Assert.Null(GruntBulk.CheckExpected(10, 400, true, null, null, null));
        Assert.Contains("10 → 12", GruntBulk.CheckExpected(12, 400, true, 10, 400, true));
        Assert.Contains("characters billed changed", GruntBulk.CheckExpected(10, 520, true, 10, 400, true));
        Assert.Contains("context changed", GruntBulk.CheckExpected(10, 400, false, 10, 400, true));
    }

    private static List<GruntBulk.PlanItem> Items(int n) => Enumerable.Range(1, n).Select(i => new GruntBulk.PlanItem { EventId = "e", Take = i, Label = "take " + i }).ToList();

    [Fact]
    public async Task Cancel_stops_the_queue_but_requests_already_sent_finish_and_are_kept()
    {
        using var cts = new CancellationTokenSource();
        var sent = 0; var saved = new List<int>();
        var progress = new List<GruntBulkRunner.Progress>();
        var release = new TaskCompletionSource();
        var r = await Run();
        async Task<GruntBulkRunner.Result> Run()
        {
            var job = GruntBulkRunner.RunAsync(Items(10), 2, _ => Task.FromResult<string?>(null),
                async it => { Interlocked.Increment(ref sent); if (it.Take <= 2) { if (it.Take == 2) cts.Cancel(); await release.Task; } return it.Take; },
                (it, v) => { lock (saved) saved.Add(v); return Task.CompletedTask; }, _ => false, x => { lock (progress) progress.Add(x); }, cts.Token);
            await Task.Delay(100);
            release.SetResult();
            return await job;
        }
        Assert.Equal(2, sent); // only the two requests that were already out
        Assert.Equal(new[] { 1, 2 }, saved.OrderBy(x => x));
        Assert.Equal(2, r.Made);
        Assert.Equal(8, r.NotSent);
        Assert.True(r.Cancelled);
        Assert.Contains(progress, x => x.Stopping && x.InFlight == 2); // "Stopping: waiting for 2 requests already sent"
    }

    [Fact]
    public async Task Three_failures_in_a_row_after_synthesis_stop_the_job_and_skipped_takes_cost_nothing()
    {
        var sent = 0;
        var r = await GruntBulkRunner.RunAsync(Items(10), 1,
            it => Task.FromResult<string?>(it.Take == 1 ? "the line got audio while the job ran" : null),
            it => { Interlocked.Increment(ref sent); return Task.FromResult(it.Take); },
            (_, _) => throw new IOException("There is not enough space on the disk."), _ => false, _ => { }, CancellationToken.None);
        Assert.Single(r.Skipped);
        Assert.Equal(3, sent); // take 1 was skipped without a request; takes 2-4 failed to save; then it stopped
        Assert.Equal(3, r.Failed.Count);
        Assert.Contains("3 takes in a row", r.StoppedBecause);
        Assert.Equal(6, r.NotSent);
        Assert.False(r.Cancelled);

        // An engine error doesn't count towards the stop; a saved take resets the count.
        var r2 = await GruntBulkRunner.RunAsync(Items(6), 1, _ => Task.FromResult<string?>(null),
            it => it.Take % 2 == 0 ? throw new InvalidOperationException("engine busy") : Task.FromResult(it.Take),
            (it, _) => it.Take == 5 ? Task.CompletedTask : throw new AfterSynthesisException("x", new IOException("disk")), _ => false, _ => { }, CancellationToken.None);
        Assert.Equal("", r2.StoppedBecause);
        Assert.Equal(1, r2.Made);
        Assert.Equal(5, r2.Failed.Count);
    }

    [Fact]
    public void Spoken_text_follows_a_changed_subtitle_or_is_flagged_as_saying_older_words()
    {
        var (proj, ev) = Ddf();
        var a = ev[0]; var s1 = a.Slots[1]; // "Yes, like that."
        GruntBulk.SetSpoken(proj, a, s1, "[breathy] Yes, like that.");
        Assert.False(GruntBulk.IsStale(proj, a, s1));
        // The copy's text changes: the old words are in the spoken text, so they are replaced.
        Assert.True(GruntBulk.FollowSubtitle(proj, a.Id, s1.Id, "Yes, like that.", "Yes, just like that."));
        s1.Text = "Yes, just like that.";
        Assert.Equal("[breathy] Yes, just like that.", GruntBulk.SpokenFor(proj, a, s1));
        Assert.False(GruntBulk.IsStale(proj, a, s1));
        // Words changed by hand: it can't follow, so the line shows as saying older words until its spoken text is set again.
        GruntBulk.SetSpoken(proj, a, s1, "[breathy] Mmm, yes.");
        Assert.False(GruntBulk.FollowSubtitle(proj, a.Id, s1.Id, "Yes, just like that.", "Oh, yes."));
        s1.Text = "Oh, yes.";
        Assert.True(GruntBulk.IsStale(proj, a, s1));
        Assert.Equal(1, GruntBulk.MakePlan(proj, ev, redo: false).Stale);
        GruntBulk.SetSpoken(proj, a, s1, "[breathy] Oh, yes!");
        Assert.False(GruntBulk.IsStale(proj, a, s1));
        // Written before the subtitle was kept with it: the first change keeps the old subtitle, so it shows.
        proj.Ddf.Spoken[GruntBulk.SpokenKey(a.Id, a.Slots[0].Id)] = "[x] Something else.";
        Assert.False(GruntBulk.FollowSubtitle(proj, a.Id, a.Slots[0].Id, a.Slots[0].Text, "New words."));
        a.Slots[0].Text = "New words.";
        Assert.True(GruntBulk.IsStale(proj, a, a.Slots[0]));
    }

    [Fact]
    public void A_redone_take_deletes_the_old_file_only_after_saving_and_keeps_a_skipped_topic_skipped()
    {
        var dir = Path.Combine(Path.GetTempPath(), "gbulk-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(dir, "audio"));
        try
        {
            var (proj, ev) = Ddf();
            File.WriteAllText(Path.Combine(dir, "audio", "old.wav"), "x");
            proj.Events["ddf:p1:A"] = new GruntEventState { Lines = { new GruntLine { Id = "L", Slot = "a1", Source = Path.Combine("audio", "old.wav"), TrimStart = 0.3 } } };
            var it = new GruntBulk.PlanItem { EventId = "ddf:p1:A", Slot = "a1", ReplaceLineId = "L", Spoken = "Mmm.", Text = "Mmm, {partnerName}." };
            var (line, delete, undo) = GruntBulk.ApplyTake(proj, ev[0], it, Path.Combine("audio", "new.wav"), 1.5, 44100, 1, dir);
            Assert.True(File.Exists(Path.Combine(dir, "audio", "old.wav"))); // not yet: the caller deletes it after the save
            Assert.Equal(Path.Combine(dir, "audio", "old.wav"), delete);
            Assert.Equal("L", line.Id);
            Assert.Equal(0, line.TrimStart);
            Assert.Equal("Mmm, {partnerName}.", line.Text); // the subtitle stays the .lip text
            undo(); // the save failed: the line is as it was
            Assert.Equal(Path.Combine("audio", "old.wav"), proj.Events["ddf:p1:A"].Lines.Single().Source);

            // A topic skipped while the job ran stays skipped and its take isn't kept.
            proj.Events["ddf:p1:B"] = new GruntEventState { Skipped = true };
            var b = new GruntBulk.PlanItem { EventId = "ddf:p1:B", Slot = "b1" };
            Assert.Throws<InvalidOperationException>(() => GruntBulk.ApplyTake(proj, ev[1], b, "audio\\b.wav", 1, 44100, 1, dir));
            Assert.True(proj.Events["ddf:p1:B"].Skipped);
            // PPA: appended, and nothing un-skips a group either.
            var pp = new GruntProject { Target = GruntTargets.Ppa };
            var g = PpaCatalog.BuiltInEvents()[0];
            var (pl, pdel, _) = GruntBulk.ApplyTake(pp, g, new GruntBulk.PlanItem { EventId = g.Id, Spoken = "[soft moan] Mmm...", Text = "Mmm..." }, "audio\\p.wav", 1, 44100, 1, dir);
            Assert.Null(pdel);
            Assert.Equal("Mmm...", pl.Text);
            Assert.False(pp.Events[g.Id].Skipped);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_take_never_overwrites_another_file()
    {
        var dir = Path.Combine(Path.GetTempPath(), "gbulk-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var src = Path.Combine(dir, "src.wav"); File.WriteAllText(src, "new");
            var first = GruntBulk.CopyToNewTake(src, dir, "ddf:p:T", name: () => "same");
            File.WriteAllText(Path.Combine(dir, first), "taken");
            var names = new Queue<string>(new[] { "same", "same", "other" });
            var second = GruntBulk.CopyToNewTake(src, dir, "ddf:p:T", name: () => names.Dequeue());
            Assert.EndsWith("other.wav", second);
            Assert.Equal("taken", File.ReadAllText(Path.Combine(dir, first)));
            Assert.Equal("new", File.ReadAllText(Path.Combine(dir, second)));
            var moved = GruntBulk.CopyToNewTake(src, dir, "ddf:p:T", move: true, name: () => "moved");
            Assert.False(File.Exists(src));
            Assert.True(File.Exists(Path.Combine(dir, moved)));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Scope_topics_count_only_topics_with_lines_in_view()
    {
        var (proj, ev) = Ddf();
        ev.Add(new GruntEventDef { Id = "ddf:p1:H", Target = GruntTargets.Ddf, Kind = "slots", PackId = "p1", Slots = { Slot("h1", "Male only.", speakerSex: "male") } });
        DdfPacks.FilterForVoice(ev.GetRange(3, 1), "female", true);
        Assert.Equal(3, GruntBulk.TopicsInView(proj, ev)); // H's only line is hidden
        Assert.Equal(GruntBulk.TopicsInView(proj, ev), GruntBulk.Count(proj, ev).Topics);
        var pp = new GruntProject { Target = GruntTargets.Ppa };
        Assert.Equal(16, GruntBulk.TopicsInView(pp, PpaCatalog.BuiltInEvents()));
    }
}
