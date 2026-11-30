using DbvoStudio.Core.Audio;
using DbvoStudio.Core.Grunts;
using Xunit;

public class GruntExtrasTests
{
    private static string TempDir() { var d = Path.Combine(Path.GetTempPath(), "gx-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d); return d; }

    private static WavFile Tone(int rate = 44100, double secs = 0.5)
    {
        var s = new short[(int)(rate * secs)];
        for (int i = 0; i < s.Length; i++) s[i] = (short)(Math.Sin(2 * Math.PI * 440 * i / rate) * 12000 * (i < rate / 10 ? 1 : 0.2));
        return new WavFile { SampleRate = rate, Channels = 1, Samples = s };
    }

    [Fact]
    public void Reverb_adds_a_tail_and_keeps_the_dry_signal()
    {
        var w = Tone();
        var o = Reverb.Apply(w.Samples, w.SampleRate, 1, new ReverbSettings());
        Assert.Equal(w.Samples.Length * 2, o.Length); // 0.5 s line: the tail is as long as the line (macro pastes min(1 s, length))
        double tail = o.Skip(w.Samples.Length + 4410).Take(4410).Sum(x => Math.Abs((double)x));
        Assert.True(tail > 0, "the reverb rings into the added tail");
        Assert.True(Math.Abs(o[100] - w.Samples[100]) < 2000, "dry signal kept at 0 dB (before the 99 ms pre-delay only dry)");
        var st = Reverb.Apply(new short[] { 1000, -1000, 500, -500 }, 44100, 2, new ReverbSettings());
        Assert.Equal(8, st.Length);
    }

    [Fact]
    public async Task Reverb_toggle_changes_the_projects_own_file_and_restores_the_original()
    {
        var dir = TempDir();
        var proj = Path.Combine(dir, "proj");
        Directory.CreateDirectory(Path.Combine(proj, "audio"));
        var wav = Path.Combine(proj, "audio", "01.wav"); // a recording or take of the project (inside its folder)
        Tone().Write(wav);
        var orig = File.ReadAllBytes(wav);
        var p = new GruntProject();
        var a = new GruntLine { Source = wav, Origin = "record" };
        var b = new GruntLine { Source = wav, Origin = "record" };
        GruntService.State(p, "e1").Lines.Add(a);
        GruntService.State(p, "e2").Lines.Add(b);
        await GruntService.SetReverbAsync(p, a, proj, true, null);
        Assert.Equal(wav, a.Source); // changed in place
        Assert.True(a.Reverb && b.Reverb);
        Assert.NotEqual(orig, File.ReadAllBytes(wav));
        Assert.Equal(1.0, a.DurationSeconds, 2);
        Assert.True(File.Exists(GruntService.ReverbOriginal(proj, wav)));
        // changed outside since: asks first
        File.SetLastWriteTimeUtc(wav, DateTime.UtcNow.AddMinutes(5));
        await Assert.ThrowsAsync<GruntService.FileChangedException>(() => GruntService.SetReverbAsync(p, a, proj, false, null));
        await GruntService.SetReverbAsync(p, a, proj, false, null, force: true);
        Assert.False(a.Reverb || b.Reverb);
        Assert.Equal(orig, File.ReadAllBytes(wav));
        Assert.False(File.Exists(GruntService.ReverbOriginal(proj, wav)));
        // removing a reverbed line gives the file its original back
        await GruntService.SetReverbAsync(p, a, proj, true, null);
        GruntService.State(p, "e2").Lines.Clear();
        GruntService.ReleaseReverb(p, a, proj);
        Assert.Equal(orig, File.ReadAllBytes(wav));
        Directory.Delete(dir, true);
    }

    [Fact]
    public async Task An_effect_on_a_file_outside_the_project_goes_on_a_copy_and_never_changes_the_original()
    {
        var dir = TempDir();
        var ext = Path.Combine(dir, "Some Mod", "Sound", "fx");
        Directory.CreateDirectory(ext);
        var wav = Path.Combine(ext, "moan 01.wav"); // an imported take: another mod's file
        Tone().Write(wav);
        var orig = File.ReadAllBytes(wav);
        var stamp = File.GetLastWriteTimeUtc(wav);
        var proj = Path.Combine(dir, "proj");
        var p = new GruntProject();
        var a = new GruntLine { Source = wav, Origin = "import" };
        var b = new GruntLine { Source = wav, Origin = "import" };
        GruntService.State(p, "e1").Lines.Add(a);
        GruntService.State(p, "e2").Lines.Add(b);

        await GruntService.SetReverbAsync(p, a, proj, true, null);
        Assert.Equal(orig, File.ReadAllBytes(wav));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(wav));
        Assert.StartsWith(Path.Combine("audio", "copies"), a.Source);
        Assert.Equal(a.Source, b.Source); // every line that used the file follows
        var copy = Path.Combine(proj, a.Source);
        Assert.NotEqual(orig, File.ReadAllBytes(copy));
        Assert.True(GruntService.IsInsideFolder(copy, proj));

        // Another effect, then off: the copy gets its original back; the other mod's file is never written.
        await GruntService.SetEffectAsync(p, a, proj, "inner", null);
        await GruntService.SetEffectAsync(p, a, proj, null, null);
        Assert.Equal(orig, File.ReadAllBytes(copy));
        Assert.Equal(orig, File.ReadAllBytes(wav));

        // Soften peaks alone on another outside file: a copy as well.
        var wav2 = Path.Combine(ext, "moan 02.wav");
        Tone().Write(wav2);
        var orig2 = File.ReadAllBytes(wav2);
        var c = new GruntLine { Source = wav2, Origin = "import" };
        GruntService.State(p, "e3").Lines.Add(c);
        await GruntService.SetEffectAsync(p, c, proj, null, null, soften: true);
        Assert.Equal(orig2, File.ReadAllBytes(wav2));
        Assert.True(c.Soften);
        Assert.NotEqual(wav2, c.Source);
        // Two copies of one file never share a name (a copy may already carry an effect).
        Assert.NotEqual(GruntService.OwnCopy(wav, proj), GruntService.OwnCopy(wav, proj));
        Assert.False(GruntService.IsInsideFolder(wav, proj));
        Assert.False(GruntService.IsInsideFolder(Path.Combine(dir, "proj2", "x.wav"), proj)); // a sibling with the same start
        Directory.Delete(dir, true);
    }

    [Fact]
    public async Task Reverb_refuses_non_wav()
    {
        var dir = TempDir();
        var f = Path.Combine(dir, "a.xwm"); File.WriteAllBytes(f, new byte[10]);
        var p = new GruntProject(); var l = new GruntLine { Source = f }; GruntService.State(p, "e").Lines.Add(l);
        await Assert.ThrowsAsync<InvalidOperationException>(() => GruntService.SetReverbAsync(p, l, dir, true, null));
        Directory.Delete(dir, true);
    }

    [Fact]
    public void Wav_header_probe()
    {
        var dir = TempDir();
        var f = Path.Combine(dir, "a.wav"); Tone(22050, 1.5).Write(f);
        var i = GruntService.ProbeWavHeader(f)!;
        Assert.Equal(22050, i.SampleRate); Assert.Equal(1, i.Channels); Assert.Equal(1.5, i.Seconds, 3);
        File.WriteAllBytes(f, new byte[50]);
        Assert.Null(GruntService.ProbeWavHeader(f));
        Directory.Delete(dir, true);
    }

    [Fact]
    public void Subtitles_toml_round_trip()
    {
        var cat = new GruntCatalog { Events = { new GruntEventDef { Id = "e1", Category = "Combat", Label = "Attack" } } };
        var p = new GruntProject { Name = "T", Target = GruntTargets.Spvs };
        var l = new GruntLine { Source = @"C:\x\attack_01.wav", Text = "Take \"this\"!" };
        GruntService.State(p, "e1").Lines.Add(l);
        var toml = GruntService.BuildSubtitlesToml(p, cat, "proj");
        Assert.Contains("attack_01.wav", toml);
        var edited = toml.Replace("Take \\\"this\\\"!", "Have at you!") + "\nzzz = \"?\"\n";
        var (changed, unknown) = GruntService.ReadSubtitlesToml(p, edited);
        Assert.Equal(1, changed); Assert.Equal("Have at you!", l.Text); Assert.Single(unknown);
        Assert.Equal(0, GruntService.ReadSubtitlesToml(p, toml.Replace("Take \\\"this\\\"!", "Have at you!")).Changed);
    }
}

public class EffectsTests
{
    private static DbvoStudio.Core.Tools.ExternalTools Tools() => new() { FfmpegPath = "/usr/bin/ffmpeg", FaceFxWrapperPath = "" };

    [Fact]
    public async Task Every_built_in_effect_runs()
    {
        if (!File.Exists("/usr/bin/ffmpeg")) return;
        var dir = Path.Combine(Path.GetTempPath(), "fx-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(dir);
        var src = Path.Combine(dir, "a.wav");
        var s = new short[22050]; for (int i = 0; i < s.Length; i++) s[i] = (short)(Math.Sin(2 * Math.PI * 200 * i / 44100) * 9000);
        new WavFile { SampleRate = 44100, Channels = 1, Samples = s }.Write(src);
        foreach (var fx in Effects.BuiltIn().Where(x => !x.IsEmpty))
        {
            var o = Path.Combine(dir, fx.Id + ".wav");
            await Effects.ApplyAsync(src, o, fx, Tools());
            var w = WavFile.Read(o);
            Assert.True(w.Samples.Length >= s.Length * 0.95, fx.Id + " keeps the length");
            Assert.True(w.Samples.Any(x => x != 0), fx.Id + " not silent");
        }
        Directory.Delete(dir, true);
    }

    [Fact]
    public async Task Take_effect_on_and_off()
    {
        if (!File.Exists("/usr/bin/ffmpeg")) return;
        var root = Path.Combine(Path.GetTempPath(), "tk-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(Path.Combine(root, "takes"));
        var s = new short[22050]; for (int i = 0; i < s.Length; i++) s[i] = (short)(Math.Sin(i / 9.0) * 9000);
        new WavFile { SampleRate = 44100, Channels = 1, Samples = s }.Write(Path.Combine(root, "takes", "t.wav"));
        var orig = File.ReadAllBytes(Path.Combine(root, "takes", "t.wav"));
        var line = new DbvoStudio.Core.Projects.Phase2Line();
        var t = new DbvoStudio.Core.Projects.Take { WavPath = Path.Combine("takes", "t.wav"), OriginalFuz = "old.fuz" };
        line.Takes.Add(t);
        Assert.Equal(1, await DbvoStudio.Core.Projects.TakeEffects.SetAsync(root, line, "radio", null, Tools()));
        Assert.Equal("radio", t.Effect); Assert.Null(t.OriginalFuz);
        Assert.NotEqual(orig, File.ReadAllBytes(Path.Combine(root, "takes", "t.wav")));
        await DbvoStudio.Core.Projects.TakeEffects.SetAsync(root, line, "automaton", null, Tools()); // switch: from the dry one
        await DbvoStudio.Core.Projects.TakeEffects.SetAsync(root, line, "", null, Tools()); // "" = off (null leaves it as it is)
        Assert.Equal("", t.Effect); Assert.Equal("old.fuz", t.OriginalFuz);
        Assert.Equal(orig, File.ReadAllBytes(Path.Combine(root, "takes", "t.wav")));
        Directory.Delete(root, true);
    }
}
