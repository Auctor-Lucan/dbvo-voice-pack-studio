using System.Net;
using System.Text;
using DbvoStudio.Core.ElevenLabs;
using DbvoStudio.Core.Projects;
using Xunit;

namespace DbvoStudio.Core.Tests;

public class HistoryRestoreTests
{
    private static Take T(string spoken, DateTime made, bool ctx = true, string voice = "v1", string model = "eleven_v4_turbo") => new()
    {
        SpokenText = spoken, CreatedUtc = made,
        Settings = new TakeSettings { Engine = "elevenlabs", VoiceId = voice, ModelId = model, TagsAsContext = ctx },
    };

    private static HistoryItem H(string id, string text, DateTime made, string voice = "v1", string model = "eleven_v4_turbo") => new()
    {
        Id = id, Text = text, VoiceId = voice, ModelId = model, DateUnix = new DateTimeOffset(made).ToUnixTimeSeconds(),
    };

    private static readonly DateTime D = new(2026, 12, 2, 20, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Tags_sent_as_context_are_left_out_of_the_text_matched()
    {
        var t = T("[British Deep Voice] I'm Aerilan. Now tell me who you are.", D);
        var m = Phase2Service.Pair(new[] { t }, new[] { H("a", "I'm Aerilan. Now tell me who you are.", D.AddSeconds(-2)) }, new List<Pronunciation>());
        Assert.Equal("a", m[t.Id].Id);
    }

    [Fact]
    public void Same_text_twice_each_take_gets_the_item_made_just_before_it()
    {
        var t1 = T("Hello there.", D);
        var t2 = T("Hello there.", D.AddMinutes(10));
        var hist = new[] { H("late", "Hello there.", D.AddMinutes(10).AddSeconds(-3)), H("early", "Hello there.", D.AddSeconds(-3)) };
        var m = Phase2Service.Pair(new[] { t2, t1 }, hist, new List<Pronunciation>());
        Assert.Equal("early", m[t1.Id].Id);
        Assert.Equal("late", m[t2.Id].Id);
    }

    [Fact]
    public void Another_voice_never_matches_and_the_same_model_with_the_same_words_beats_another_model_with_the_exact_text()
    {
        var t = T("Well... my name's Ysolda!", D, ctx: false);
        var hist = new[]
        {
            H("other-voice", "Well... my name's Ysolda!", D, voice: "v2"),
            H("other-model", "Well... my name's Ysolda!", D, model: "eleven_v3"),
            H("loose", "Well, my name's Ysolda.", D.AddSeconds(-1)),
        };
        var m = Phase2Service.Pair(new[] { t }, hist, new List<Pronunciation>());
        Assert.Equal("loose", m[t.Id].Id);
        var none = Phase2Service.Pair(new[] { T("Something else entirely.", D) }, hist, new List<Pronunciation>());
        Assert.Empty(none);
    }

    [Fact]
    public void A_model_named_differently_in_history_still_matches_but_the_same_model_comes_first()
    {
        var t1 = T("Aye.", D);
        var t2 = T("Aye.", D.AddMinutes(1));
        var hist = new[] { H("renamed", "Aye.", D.AddSeconds(-2), model: "eleven_turbo_v4"), H("same", "Aye.", D.AddMinutes(1).AddSeconds(-2)) };
        var m = Phase2Service.Pair(new[] { t1, t2 }, hist, new List<Pronunciation>());
        Assert.Equal("same", m[t1.Id].Id); // the same model wins, even made later
        Assert.Equal("renamed", m[t2.Id].Id);
    }

    [Fact]
    public async Task Dialogue_style_items_without_top_level_text_or_voice_are_read()
    {
        long made = new DateTimeOffset(D).ToUnixTimeSeconds();
        var fake = new Fake
        {
            Answer = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                $"{{\"history\":[{{\"history_item_id\":\"d1\",\"date_unix\":{made - 2},\"voice_id\":\"\",\"model_id\":\"eleven_v4_turbo\",\"text\":\"\",\"dialogue\":[{{\"text\":\"I'm Tarquin, a proud Nord from Skyrim.\",\"voice_id\":\"v1\"}}]}}],\"has_more\":false}}",
                Encoding.UTF8, "application/json") },
        };
        var dir = Path.Combine(Path.GetTempPath(), "dbvo-hist-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var lib = new Library(Path.Combine(dir, "lib"));
            var patch = new DbvoPatch { Name = "P" };
            var l = new Phase2Line { LineId = "l1", FinalLine = "x" };
            var t = T("[British Extremely Taciturn Deep Voice Quick] I'm Tarquin, a proud Nord from Skyrim.", D); t.WavPath = @"takes\l1\01\x.wav";
            l.Takes.Add(t); patch.Lines.Add(l);
            using var c = new ElevenLabsClient("k", new HttpClient(fake) { BaseAddress = new Uri(ElevenLabsClient.DefaultBase) });
            var m = await new Phase2Service(lib, new AppSettings()).MatchHistoryAsync(patch, new VoicePack(), c, CancellationToken.None);
            Assert.Equal("d1", m.Found[t.Id].Id);
            Assert.Contains("dialogue-style: 1", m.Details);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void A_history_item_is_used_once()
    {
        var t1 = T("Aye.", D);
        var t2 = T("Aye.", D.AddSeconds(30));
        var m = Phase2Service.Pair(new[] { t1, t2 }, new[] { H("one", "Aye.", D.AddSeconds(-1)) }, new List<Pronunciation>());
        Assert.Single(m);
    }

    private static string? Ffmpeg()
    {
        var env = Environment.GetEnvironmentVariable("DBVO_TEST_FFMPEG");
        if (!string.IsNullOrEmpty(env) && File.Exists(env)) return env;
        foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var f = Path.Combine(d, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
            if (File.Exists(f)) return f;
        }
        return null;
    }

    [Fact]
    public async Task Takes_without_audio_get_it_back_with_their_soften_and_noise_reduction()
    {
        if (Ffmpeg() is not { } ff) return;
        var dir = Path.Combine(Path.GetTempPath(), "dbvo-hist-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var lib = new Library(Path.Combine(dir, "lib"));
            var patch = new DbvoPatch { Name = "P" };
            var a = new Phase2Line { LineId = "la", FinalLine = "Hello there." };
            var ta = T("[Calm] Hello there.", D); ta.WavPath = @"takes\la\01\Hello_there..wav"; ta.Soften = "strong"; ta.NoiseReduced = true;
            a.Takes.Add(ta); a.SelectedTakeId = ta.Id;
            var b = new Phase2Line { LineId = "lb", FinalLine = "Not in history." };
            var tb = T("Not in history.", D); tb.WavPath = @"takes\lb\01\Not_in_history..wav";
            b.Takes.Add(tb); b.SelectedTakeId = tb.Id;
            var c = new Phase2Line { LineId = "lc", FinalLine = "Still here." };
            var tc = T("Still here.", D); tc.WavPath = @"takes\lc\01\Still_here..wav";
            c.Takes.Add(tc); c.SelectedTakeId = tc.Id;
            patch.Lines.AddRange(new[] { a, b, c });
            var keep = Path.Combine(lib.PatchFolder(patch.Id), tc.WavPath);
            Directory.CreateDirectory(Path.GetDirectoryName(keep)!);
            File.WriteAllBytes(keep, new byte[] { 1, 2, 3 }); // a take with its file is left alone
            lib.Save(patch);

            var tone = new Core.Audio.WavFile { SampleRate = 44100, Channels = 1, Samples = Enumerable.Range(0, 44100).Select(i => (short)(8000 * Math.Sin(i * 2 * Math.PI * 220 / 44100))).ToArray() };
            var wavBytes = tone.ToBytes();
            var fake = new Fake
            {
                Answer = r => r.Method == HttpMethod.Get
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{{\"history\":[{{\"history_item_id\":\"h1\",\"date_unix\":{new DateTimeOffset(D).ToUnixTimeSeconds() - 2},\"voice_id\":\"v1\",\"model_id\":\"eleven_v4_turbo\",\"text\":\"Hello there.\"}}],\"has_more\":false}}", Encoding.UTF8, "application/json") }
                    : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(wavBytes) },
            };
            using var client = new ElevenLabsClient("k", new HttpClient(fake) { BaseAddress = new Uri(ElevenLabsClient.DefaultBase) });
            var svc = new Phase2Service(lib, new AppSettings());
            var voice = new VoicePack();
            Assert.Equal(2, svc.TakesWithoutAudio(patch).Count);
            var m = await svc.MatchHistoryAsync(patch, voice, client, CancellationToken.None);
            Assert.Equal(2, m.Missing);
            Assert.Single(m.Found);
            var tools = new Core.Tools.ExternalTools { FfmpegPath = ff, FaceFxWrapperPath = "" };
            var (ok, failed) = await svc.RestoreFromHistoryAsync(patch, voice, client, tools, m, null, CancellationToken.None);
            Assert.Equal((1, 0), (ok, failed));
            var back = Path.Combine(lib.PatchFolder(patch.Id), ta.WavPath);
            Assert.True(File.Exists(back));
            Assert.Equal("strong", ta.Soften);
            Assert.True(ta.NoiseReduced);
            Assert.True(ta.DurationSeconds > 0.5);
            Assert.False(File.Exists(Path.Combine(lib.PatchFolder(patch.Id), tb.WavPath)));
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(keep));
            var saved = lib.LoadPatch(patch.Id)!;
            Assert.Equal("strong", saved.Lines[0].Takes[0].Soften);
            Assert.Single(svc.TakesWithoutAudio(saved));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public async Task An_empty_page_that_says_has_more_goes_on_from_where_its_scan_ended()
    {
        long made = new DateTimeOffset(D).ToUnixTimeSeconds();
        int calls = 0;
        var fake = new Fake
        {
            Answer = r =>
            {
                calls++;
                var q = r.RequestUri!.Query;
                string body = !q.Contains("date_before_unix=" + (made - 100))
                    ? $"{{\"history\":[],\"has_more\":true,\"last_history_item_id\":null,\"scanned_until\":{made - 100}}}"
                    : $"{{\"history\":[{{\"history_item_id\":\"h9\",\"date_unix\":{made - 200},\"voice_id\":\"v1\",\"model_id\":\"eleven_v4_turbo\",\"text\":\"Aye.\"}}],\"has_more\":false}}";
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            },
        };
        var dir = Path.Combine(Path.GetTempPath(), "dbvo-hist-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var lib = new Library(Path.Combine(dir, "lib"));
            var patch = new DbvoPatch { Name = "P" };
            var l = new Phase2Line { LineId = "l1", FinalLine = "Aye." };
            var t = T("Aye.", D); t.WavPath = @"takes\l1\01\Aye..wav";
            l.Takes.Add(t); patch.Lines.Add(l);
            using var c = new ElevenLabsClient("k", new HttpClient(fake) { BaseAddress = new Uri(ElevenLabsClient.DefaultBase) });
            var m = await new Phase2Service(lib, new AppSettings()).MatchHistoryAsync(patch, new VoicePack(), c, CancellationToken.None);
            Assert.Equal(2, calls);
            Assert.Equal(1, m.Listed);
            Assert.Equal("h9", m.Found[t.Id].Id);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    private sealed class Fake : HttpMessageHandler
    {
        public readonly List<(string Url, string? Body)> Seen = new();
        public Func<HttpRequestMessage, HttpResponseMessage> Answer = _ => new HttpResponseMessage(HttpStatusCode.OK);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Seen.Add((r.RequestUri!.PathAndQuery, r.Content == null ? null : await r.Content.ReadAsStringAsync(ct)));
            return Answer(r);
        }
    }

    [Fact]
    public async Task History_list_and_download_ask_ElevenLabs_the_documented_way()
    {
        var fake = new Fake
        {
            Answer = r => r.Method == HttpMethod.Get
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"history\":[{\"history_item_id\":\"h1\",\"date_unix\":1764705600,\"voice_id\":\"v1\",\"model_id\":\"m\",\"text\":\"Hi.\",\"output_format\":\"pcm_44100\",\"state\":\"created\"}],\"has_more\":true,\"last_history_item_id\":\"h1\"}", Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.ASCII.GetBytes("RIFFxxxx")) },
        };
        using var c = new ElevenLabsClient("k", new HttpClient(fake));
        var (items, more, last, _) = await c.GetHistoryAsync("v1", 100, 200, "h0");
        Assert.True(more);
        Assert.Equal("h1", last);
        Assert.Equal("Hi.", items[0].Text);
        Assert.Equal(1764705600, items[0].DateUnix);
        Assert.Contains("voice_id=v1", fake.Seen[0].Url);
        Assert.Contains("date_after_unix=100", fake.Seen[0].Url);
        Assert.Contains("date_before_unix=200", fake.Seen[0].Url);
        Assert.Contains("start_after_history_item_id=h0", fake.Seen[0].Url);
        var bytes = await c.DownloadHistoryAudioAsync("h1");
        Assert.Equal("RIFF", Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal("/v1/history/download", fake.Seen[1].Url);
        Assert.Contains("\"history_item_ids\":[\"h1\"]", fake.Seen[1].Body);
        Assert.Contains("\"output_format\":\"wav\"", fake.Seen[1].Body);
    }
}
