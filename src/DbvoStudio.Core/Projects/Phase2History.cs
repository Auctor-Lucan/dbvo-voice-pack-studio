using System.IO.Compression;
using System.Text.RegularExpressions;
using DbvoStudio.Core.Audio;
using DbvoStudio.Core.ElevenLabs;
using DbvoStudio.Core.Naming;
using DbvoStudio.Core.Text;
using DbvoStudio.Core.Tools;

namespace DbvoStudio.Core.Projects;

/// <summary>What a look through your ElevenLabs history found for the takes whose audio file is gone.</summary>
public sealed record HistoryMatch(int Missing, Dictionary<string, HistoryItem> Found, int Listed, string Details = "");

/// <summary>
/// Takes whose audio file is missing (a deleted patch brought back from a backup, say) get their audio again from your
/// ElevenLabs speech history: the item with the same voice, model and text, made just before the take. No credits are used.
/// The audio then goes through the steps a new take does (loudness, tail trim, .lip, effect, Soften peaks, noise-reduced pauses).
/// </summary>
public sealed partial class Phase2Service
{
    /// <summary>ElevenLabs text-to-speech takes whose WAV is not on disk.</summary>
    public List<(Phase2Line Line, Take Take)> TakesWithoutAudio(DbvoPatch patch)
    {
        var root = _lib.PatchFolder(patch.Id);
        return patch.Lines.SelectMany(l => l.Takes.ToList().Select(t => (Line: l, Take: t)))
            .Where(x => x.Take.Settings is { Engine: "elevenlabs" } && x.Take.Settings.VoiceId.Length > 0
                        && x.Take.WavPath.Length > 0 && !File.Exists(Path.Combine(root, x.Take.WavPath)))
            .ToList();
    }

    private static readonly Regex LeadingTags = new(@"^\s*((?:\[[^\]]*\]\s*)+)");
    private static readonly Regex AnyTag = new(@"\[[^\]]*\]");

    /// <summary>Letters and digits only, lower case, [tags] left out: the same words match even if spacing or punctuation differ.</summary>
    public static string Loose(string s) =>
        new string(AnyTag.Replace(s, " ").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    /// <summary>The text that was sent for a take: pronunciation rules applied, leading [tags] left out when they went as context.</summary>
    public static string SentText(Take t, IReadOnlyList<Pronunciation> pron)
    {
        var text = ApplyPronunciations(t.SpokenText, pron, t.Settings.ModelId);
        if (t.Settings.TagsAsContext)
        {
            var m = LeadingTags.Match(text);
            if (m.Success && text.Length > m.Length) text = text[m.Length..];
        }
        return text.Trim();
    }

    /// <summary>
    /// Pairs each take with a history item: same voice, the same text (exactly, else the same words), the same model where
    /// one is, and of the items left the one made last before the take was saved. Each history item is used once.
    /// </summary>
    public static Dictionary<string, HistoryItem> Pair(IEnumerable<Take> takes, IEnumerable<HistoryItem> history, IReadOnlyList<Pronunciation> pron)
    {
        var items = history.Where(h => !string.IsNullOrEmpty(h.Text)).ToList();
        var exact = items.ToLookup(h => (h.VoiceId ?? "", h.Text!.Trim()));
        var loose = items.ToLookup(h => (h.VoiceId ?? "", Loose(h.Text!)));
        var used = new HashSet<string>();
        var res = new Dictionary<string, HistoryItem>();
        foreach (var t in takes.OrderBy(t => t.CreatedUtc))
        {
            var v = t.Settings.VoiceId;
            var sent = SentText(t, pron);
            long made = new DateTimeOffset(DateTime.SpecifyKind(t.CreatedUtc, DateTimeKind.Utc)).ToUnixTimeSeconds();
            HistoryItem? Pick(IEnumerable<HistoryItem> c, bool sameModel)
            {
                var ok = c.Where(h => !used.Contains(h.Id) && (!sameModel || string.IsNullOrEmpty(h.ModelId) || h.ModelId == t.Settings.ModelId)).ToList();
                // the take is saved a few seconds after its audio came back; a minute's margin for clocks
                return ok.Where(h => h.DateUnix <= made + 60).OrderByDescending(h => h.DateUnix).FirstOrDefault()
                    ?? ok.OrderBy(h => Math.Abs(h.DateUnix - made)).FirstOrDefault();
            }
            // The same model first; ElevenLabs may name a model differently in history than in the request, so after that
            // any model (the voice and the words already match).
            HistoryItem? Find(bool sameModel) => Pick(exact[(v, sent)], sameModel) ?? Pick(loose[(v, Loose(sent))], sameModel)
                ?? Pick(loose[(v, Loose(SpokenText.StripTags(t.SpokenText)))], sameModel);
            var hit = Find(true) ?? Find(false);
            if (hit == null) continue;
            used.Add(hit.Id);
            res[t.Id] = hit;
        }
        return res;
    }

    /// <summary>Reads your history around the days these takes were made (one voice at a time) and pairs it with them.</summary>
    public async Task<HistoryMatch> MatchHistoryAsync(DbvoPatch patch, VoicePack voice, ElevenLabsClient client, CancellationToken ct)
    {
        var lost = TakesWithoutAudio(patch);
        if (lost.Count == 0) return new HistoryMatch(0, new(), 0);
        var takes = lost.Select(x => x.Take).ToList();
        long from = new DateTimeOffset(DateTime.SpecifyKind(takes.Min(t => t.CreatedUtc), DateTimeKind.Utc)).ToUnixTimeSeconds() - 6 * 3600;
        long to = new DateTimeOffset(DateTime.SpecifyKind(takes.Max(t => t.CreatedUtc), DateTimeKind.Utc)).ToUnixTimeSeconds() + 6 * 3600;
        var history = new List<HistoryItem>();
        int pages = 0;
        foreach (var v in takes.Select(t => t.Settings.VoiceId).Distinct())
        {
            string? after = null;
            long before = to;
            for (int page = 0; page < 5000; page++)
            {
                ct.ThrowIfCancellationRequested();
                pages++;
                var (items, more, last, scanned) = await client.GetHistoryAsync(v, from, before, after, 1000, ct);
                foreach (var h in items)
                {
                    // A dialogue-style item keeps its words and voice in "dialogue"; an item without a voice came back for this voice's filter.
                    if (string.IsNullOrWhiteSpace(h.Text) && h.Dialogue is { Count: > 0 } dl) h.Text = string.Join(" ", dl.Select(d => d.Text).Where(x => !string.IsNullOrWhiteSpace(x)));
                    if (string.IsNullOrWhiteSpace(h.VoiceId)) h.VoiceId = h.Dialogue?.Select(d => d.VoiceId).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? v;
                }
                history.AddRange(items);
                if (!more) break;
                // Next page: after the last item it gave; a page with none goes on from where its scan ended.
                var next = last ?? (items.Count > 0 ? items[^1].Id : null);
                if (!string.IsNullOrEmpty(next) && next != after) { after = next; continue; }
                if (scanned is { } s && s < before && s > from) { before = s; after = null; continue; }
                break;
            }
        }
        history = history.GroupBy(h => h.Id).Select(g => g.First()).ToList();
        var pron = MergePronunciations(_settings.Pronunciations, voice.Pronunciations);
        var found = Pair(takes, history, pron);
        return new HistoryMatch(lost.Count, found, history.Count, Describe(takes, history, found, pron, from, to, pages));
    }

    /// <summary>A plain-text account of what was read and how it compared, for when takes don't match (written next to the library's cache).</summary>
    private static string Describe(List<Take> takes, List<HistoryItem> history, Dictionary<string, HistoryItem> found, IReadOnlyList<Pronunciation> pron, long from, long to, int pages)
    {
        static string Utc(long u) => DateTimeOffset.FromUnixTimeSeconds(u).UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss") + " UTC";
        static string Counts<T>(IEnumerable<T> xs) => string.Join(", ", xs.GroupBy(x => x?.ToString() ?? "(none)").OrderByDescending(g => g.Count()).Take(8).Select(g => $"{g.Key} x{g.Count()}"));
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"ElevenLabs history check, {DateTime.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine($"Takes without audio: {takes.Count}. Matched: {found.Count}.");
        sb.AppendLine($"Asked for: {Utc(from)} to {Utc(to)}, voices {string.Join(", ", takes.Select(t => t.Settings.VoiceId).Distinct())}; {pages} request(s).");
        sb.AppendLine($"History items read: {history.Count}" + (history.Count > 0 ? $", made {Utc(history.Min(h => h.DateUnix))} to {Utc(history.Max(h => h.DateUnix))}" : ""));
        sb.AppendLine("Item voices: " + Counts(history.Select(h => h.VoiceId)));
        sb.AppendLine("Item models: " + Counts(history.Select(h => h.ModelId)));
        sb.AppendLine("Item sources: " + Counts(history.Select(h => h.Source)));
        sb.AppendLine($"Items without text: {history.Count(h => string.IsNullOrWhiteSpace(h.Text))}; dialogue-style: {history.Count(h => h.Dialogue is { Count: > 0 })}");
        sb.AppendLine("Take voices: " + Counts(takes.Select(t => t.Settings.VoiceId)));
        sb.AppendLine("Take models: " + Counts(takes.Select(t => t.Settings.ModelId)));
        sb.AppendLine();
        sb.AppendLine("Takes not matched (first 15), and the history items with the same words in any voice or model:");
        var byWords = history.Where(h => !string.IsNullOrWhiteSpace(h.Text)).ToLookup(h => Loose(h.Text!));
        foreach (var t in takes.Where(t => !found.ContainsKey(t.Id)).Take(15))
        {
            var sent = SentText(t, pron);
            sb.AppendLine($"- take {t.CreatedUtc:yyyy-MM-dd HH:mm:ss} UTC | {t.Settings.VoiceId} | {t.Settings.ModelId} | sent: {sent}");
            var same = byWords[Loose(sent)].Concat(byWords[Loose(SpokenText.StripTags(t.SpokenText))]).DistinctBy(h => h.Id).Take(3).ToList();
            if (same.Count == 0) sb.AppendLine("    no item with these words");
            foreach (var h in same) sb.AppendLine($"    item {Utc(h.DateUnix)} | {h.VoiceId} | {h.ModelId} | {h.Text}");
        }
        sb.AppendLine();
        sb.AppendLine("History items (first 15):");
        foreach (var h in history.OrderBy(h => h.DateUnix).Take(15)) sb.AppendLine($"- {Utc(h.DateUnix)} | {h.VoiceId} | {h.ModelId} | {h.Source} | {h.Text}");
        return sb.ToString();
    }

    /// <summary>
    /// Downloads each paired item and writes it where the take's WAV (and .lip) belong, as a new take would be made.
    /// Returns how many takes have their audio again and how many failed.
    /// </summary>
    public async Task<(int Ok, int Failed)> RestoreFromHistoryAsync(DbvoPatch patch, VoicePack voice, ElevenLabsClient client, ExternalTools tools,
        HistoryMatch match, IProgress<GenerationProgress>? progress, CancellationToken ct, SemaphoreSlim? stateGate = null)
    {
        var root = _lib.PatchFolder(patch.Id);
        var todo = TakesWithoutAudio(patch).Where(x => match.Found.ContainsKey(x.Take.Id)).ToList();
        var workRoot = Path.Combine(Path.GetTempPath(), "dbvo");
        Directory.CreateDirectory(workRoot);
        var limiter = new AdaptiveLimiter(Math.Clamp(voice.Eleven.Concurrency, 1, 8));
        var convertGate = new SemaphoreSlim(Math.Max(2, Environment.ProcessorCount / 2));
        var gate = stateGate ?? new SemaphoreSlim(1, 1);
        int done = 0, ok = 0, failed = 0;

        async Task One((Phase2Line Line, Take Take) x)
        {
            var (line, t) = x;
            string? error = null;
            try
            {
                var bytes = await limiter.RunAsync(c => client.DownloadHistoryAudioAsync(match.Found[t.Id].Id, c), ex => ex is ElevenLabsException { Retryable: true }, ct: ct);
                await convertGate.WaitAsync(ct);
                try
                {
                    using var work = new WorkFolder(workRoot);
                    var src = work.File(bytes.Length > 4 && bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F' ? "src.wav" : "src.mp3");
                    if (bytes.Length > 4 && bytes[0] == 'P' && bytes[1] == 'K')
                    {
                        // more than one file comes as a zip; one item should be a single file, but take the zip's audio if not
                        using var zip = new ZipArchive(new MemoryStream(bytes));
                        var entry = zip.Entries.FirstOrDefault(e => e.Length > 0) ?? throw new InvalidOperationException("ElevenLabs sent an empty zip.");
                        src = work.File(entry.Name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) ? "src.wav" : "src.mp3");
                        entry.ExtractToFile(src, true);
                    }
                    else await File.WriteAllBytesAsync(src, bytes, ct);
                    var wav = work.File("a.wav");
                    await tools.ToWavAsync(src, wav, 44100, voice.Loudnorm, voice.GainDb, ct);
                    var w = WavFile.Read(wav);
                    w.TrimTailAndFade(voice.TrimTailMs, voice.FadeOutMs);
                    w.Write(wav);
                    bool makeLip = t.LipPath.Length > 0;
                    var lip = work.File("a.lip");
                    if (makeLip) await tools.MakeLipAsync(wav, work.File("r.wav"), lip, SpokenText.StripTags(t.SpokenText), ct);

                    var dest = Path.Combine(root, t.WavPath);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    File.Copy(wav, dest, true);
                    if (makeLip) File.Copy(lip, Path.Combine(root, t.LipPath), true);
                    // the take's effect, Soften peaks and noise-reduced pauses go on again over the new dry audio
                    string fx = t.Effect, soft = t.Soften; bool nr = t.NoiseReduced;
                    await gate.WaitAsync(CancellationToken.None);
                    try { t.Effect = ""; t.Soften = ""; t.NoiseReduced = false; t.DryOriginalFuz = null; t.DurationSeconds = w.DurationSeconds; t.Rev++; }
                    finally { gate.Release(); }
                    if (fx.Length > 0 || PeakSoftener.IsMode(soft) || nr)
                    {
                        try { await TakeEffects.RenderAsync(root, t, fx, soft, null, tools, CancellationToken.None, nr); }
                        catch (Exception ex) { error = "The audio is back, but its post-processing couldn't be added: " + FriendlyError.From(ex); }
                    }
                    Interlocked.Increment(ref ok);
                }
                finally { convertGate.Release(); }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { Interlocked.Increment(ref failed); error = "Could not get the audio back from ElevenLabs history: " + FriendlyError.From(ex); }
            if (error != null) line.LastError = error;
            int d = Interlocked.Increment(ref done);
            progress?.Report(new GenerationProgress(d, todo.Count, failed, line.FinalLine, null));
            if (d % 250 == 0)
            {
                await gate.WaitAsync(CancellationToken.None);
                try { _lib.Save(patch); } finally { gate.Release(); }
            }
        }

        try { await Task.WhenAll(todo.Select(One)); }
        finally
        {
            await gate.WaitAsync(CancellationToken.None);
            try { _lib.Save(patch); } finally { gate.Release(); }
        }
        return (ok, failed);
    }
}
