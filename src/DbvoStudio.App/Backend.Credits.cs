using System.IO;
using System.Text.Json;
using DbvoStudio.Core.Books;
using DbvoStudio.Core.Projects;
using DbvoStudio.Core.Revoice;

namespace DbvoStudio.App;

// What a project still needs in ElevenLabs credits, worked out the way the confirmation before generating does:
// the characters actually sent (pronunciation rules applied; leading [tags] left out where they go as context)
// times the credit rate. The rate is what your own recent takes with that model were charged (ElevenLabs reports the
// charge with every request, and self-serve plans deduct credits at a plan-specific rate it doesn't publish); only
// without such takes does the rate in ElevenLabs' model list stand in.
public partial class Backend
{
    /// <summary>Credits per character: what recent takes with the model were charged, else ElevenLabs' listed rate (null: neither known).</summary>
    private async Task<(double? Rate, bool Measured)> RateFor(string modelId, IEnumerable<Phase2Line> history)
    {
        var measured = MeasuredRate(modelId, history) ?? LibraryRate(modelId) ?? MeasuredRate(modelId, CachedPatchLines());
        if (measured != null) return (measured, true);
        return (string.IsNullOrWhiteSpace(Secrets.Unprotect(_settings.ElevenLabsApiKey)) ? null : await CreditRate(modelId), false);
    }

    // What each model was charged per character across the whole library: <library>\cache\credit-rates.json.
    // Kept up to date after every generation; made once, in the background, from every DBVO Patch when it is missing.
    private sealed class ModelCharge { public long Billed { get; set; } public long Sent { get; set; } public DateTime Utc { get; set; } }
    private Dictionary<string, ModelCharge>? _charges;
    private Task? _chargesScan;
    private string ChargesPath => Path.Combine(_lib.Root, "cache", "credit-rates.json");

    private double? LibraryRate(string modelId)
    {
        lock (_liveLock)
        {
            if (_charges == null)
            {
                try { if (File.Exists(ChargesPath)) _charges = JsonSerializer.Deserialize<Dictionary<string, ModelCharge>>(File.ReadAllText(ChargesPath)); } catch { }
                if (_charges == null && _chargesScan == null) _chargesScan = Task.Run(ScanCharges); // first time: read every patch once
            }
            return _charges != null && _charges.TryGetValue(modelId, out var c) && c.Sent > 0 ? (double)c.Billed / c.Sent : null;
        }
    }

    /// <summary>The newest takes (up to 300) per model across every DBVO Patch, written to the library's cache.</summary>
    private void ScanCharges()
    {
        var all = new Dictionary<string, List<Take>>();
        foreach (var dir in Directory.EnumerateDirectories(Path.Combine(_lib.Root, "patches")))
        {
            try
            {
                var patch = _lib.LoadPatch(Path.GetFileName(dir));
                if (patch == null) continue;
                foreach (var t in patch.Lines.SelectMany(l => l.Takes))
                    if (t.Settings is { BilledCharacters: > 0, SentCharacters: > 0 } st && st.ModelId.Length > 0)
                        (all.TryGetValue(st.ModelId, out var list) ? list : all[st.ModelId] = new List<Take>()).Add(t);
            }
            catch { /* one unreadable patch doesn't stop the rest */ }
        }
        var res = all.ToDictionary(kv => kv.Key, kv => { var newest = kv.Value.OrderByDescending(t => t.CreatedUtc).Take(300).ToList(); return new ModelCharge { Billed = newest.Sum(t => (long)t.Settings!.BilledCharacters!.Value), Sent = newest.Sum(t => (long)t.Settings!.SentCharacters!.Value), Utc = newest[0].CreatedUtc }; });
        lock (_liveLock) { foreach (var kv in _charges ?? new()) if (!res.ContainsKey(kv.Key) || res[kv.Key].Utc < kv.Value.Utc) res[kv.Key] = kv.Value; _charges = res; SaveCharges(); }
    }

    /// <summary>After a generation: what its takes were charged, per model, becomes that model's rate (5 takes or more).</summary>
    private void NoteCharges(IEnumerable<Phase2Line> lines, DateTime since)
    {
        try
        {
            var groups = lines.SelectMany(l => l.Takes.ToList()).Where(t => t.CreatedUtc >= since && t.Settings is { BilledCharacters: > 0, SentCharacters: > 0 })
                .GroupBy(t => t.Settings!.ModelId).Where(g => g.Key.Length > 0 && g.Count() >= 5).ToList();
            if (groups.Count == 0) return;
            lock (_liveLock)
            {
                _charges ??= new();
                foreach (var g in groups)
                    _charges[g.Key] = new ModelCharge { Billed = g.Sum(t => (long)t.Settings!.BilledCharacters!.Value), Sent = g.Sum(t => (long)t.Settings!.SentCharacters!.Value), Utc = DateTime.UtcNow };
                SaveCharges();
            }
        }
        catch (Exception ex) { App.Log("Noting credit rates failed: " + ex.Message); }
    }

    private void SaveCharges()
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(ChargesPath)!); File.WriteAllText(ChargesPath, JsonSerializer.Serialize(_charges)); } catch { }
    }

    /// <summary>The lines of every DBVO Patch the app has open in memory (more takes to measure a rate from).</summary>
    private List<Phase2Line> CachedPatchLines()
    {
        lock (_patches) return _patches.Values.SelectMany(x => x.Lines).ToList();
    }

    /// <summary>Credits per character the newest takes with this model were charged (at least 5 of them); null otherwise.</summary>
    private static double? MeasuredRate(string modelId, IEnumerable<Phase2Line> history)
    {
        long billed = 0, sent = 0; int n = 0;
        try
        {
            foreach (var t in history.SelectMany(l => l.Takes.ToList()).Where(t => t.Settings != null && t.Settings.ModelId == modelId
                         && t.Settings.BilledCharacters is > 0 && t.Settings.SentCharacters is > 0)
                         .OrderByDescending(t => t.CreatedUtc).Take(300))
            {
                billed += t.Settings!.BilledCharacters!.Value; sent += t.Settings.SentCharacters!.Value; n++;
            }
        }
        catch (InvalidOperationException) { /* a take was added while reading: go with what was read */ }
        return n >= 5 && sent > 0 ? (double)billed / sent : null;
    }

    private async Task<object> CreditNeeds(JsonElement p)
    {
        var kind = S(p, "kind", "patch");
        var id = S(p, "id");
        // Read without waiting for the save lock (a bulk generation may hold it); lines only gain takes meanwhile.
        var groups = new List<(string Model, int Sent, IEnumerable<Phase2Line> History)>();
        // NPC Revoice and Voiced Books: what each speaker / voice still needs (speaker key or voice key, model, characters sent).
        var perLine = new List<(string Key, string Model, int Sent)>();
        string? note = null;
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                groups.Clear();
                perLine.Clear();
                if (kind == "revoice")
                {
                    var proj = LoadRv(id);
                    if (proj.VoiceChanger) note = "Voice Changer: billed by audio length, not characters";
                    else
                    {
                        var packs = _lib.LoadVoicePacks().ToDictionary(v => v.Id);
                        var todo = proj.Lines.Where(l => !l.Excluded && !l.Gone && l.IsMissing).ToList();
                        foreach (var g in todo.Select(l => (Line: l, Voice: RvVoiceFor(proj, l, packs))).Where(x => x.Voice is { Engine: "elevenlabs" }).GroupBy(x => x.Voice!.Eleven.ModelId))
                        {
                            var v = g.First().Voice!;
                            var pron = Phase2Service.MergePronunciations(_settings.Pronunciations, v.Pronunciations);
                            groups.Add((g.Key, Phase2Service.SentCharacters(g.Select(x => (Phase2Line)x.Line), pron, g.Key), proj.Lines));
                            foreach (var x in g) perLine.Add((x.Line.SpeakerKey, g.Key, Phase2Service.SentCharacters(new[] { (Phase2Line)x.Line }, Phase2Service.MergePronunciations(_settings.Pronunciations, x.Voice!.Pronunciations), g.Key)));
                        }
                    }
                }
                else if (kind == "books")
                {
                    var proj = LoadBk(id);
                    var todo = proj.Lines.Where(l => !l.Excluded && l.IsMissing).ToList();
                    foreach (var g in todo.Select(l => (Line: l, Voice: BooksService.VoicePackFor(proj, l.Voice))).Where(x => x.Voice is { Engine: "elevenlabs" }).GroupBy(x => x.Voice!.Eleven.ModelId))
                    {
                        var v = g.First().Voice!;
                        var pron = Phase2Service.MergePronunciations(_settings.Pronunciations, v.Pronunciations);
                        groups.Add((g.Key, Phase2Service.SentCharacters(g.Select(x => (Phase2Line)x.Line), pron, g.Key), proj.Lines));
                        foreach (var x in g) perLine.Add((x.Line.Voice, g.Key, Phase2Service.SentCharacters(new[] { (Phase2Line)x.Line }, pron, g.Key)));
                    }
                }
                else
                {
                    var patch = LoadPatch(id);
                    var voice = LoadVoice(patch.VoicePackId);
                    if (voice.Engine == "elevenlabs")
                    {
                        var lines = Phase2Service.Eligible(patch, false);
                        if (patch.Kind == "vc") { note = lines.Any(l => l.SourceWav != null) ? "Lines converted from a source file are billed by audio length; this counts the text-to-speech ones" : null; lines = lines.Where(l => l.SourceWav == null).ToList(); }
                        var model = S(p, "model") is { Length: > 0 } shown ? shown : voice.Eleven.ModelId; // the page's model: the saved voice pack can lag behind a change
                        groups.Add((model, Phase2Service.SentCharacters(lines, Phase2Service.MergePronunciations(_settings.Pronunciations, voice.Pronunciations), model, patch.TagsAsContext && patch.Kind != "vc"), patch.Lines));
                    }
                }
                break;
            }
            catch (InvalidOperationException) when (attempt < 3) { await Task.Delay(100); }
        }
        int characters = groups.Sum(g => g.Sent);
        double credits = 0; bool unknown = false, measured = false;
        var rates = new Dictionary<string, double?>();
        foreach (var g in groups)
        {
            var (rate, m) = await RateFor(g.Model, g.History);
            rates[g.Model] = rate;
            if (rate == null) { unknown = true; continue; }
            measured |= m;
            credits += g.Sent * rate.Value;
        }
        // Per speaker (NPC Revoice) or per narrator / voice type (Voiced Books): characters sent and their credits (null: rate unknown).
        var perKey = perLine.GroupBy(x => x.Key).ToDictionary(g => g.Key, g =>
        {
            int ch = g.Sum(x => x.Sent);
            bool known = g.All(x => rates.GetValueOrDefault(x.Model) != null);
            return new { characters = ch, credits = known ? (int?)(int)Math.Ceiling(g.Sum(x => x.Sent * rates[x.Model]!.Value)) : null };
        });
        // The page also uses the rate for its Generate options counts (Phase 2: one model per patch).
        double? pageRate = null; bool pageMeasured = false;
        if (groups.Count == 1) (pageRate, pageMeasured) = await RateFor(groups[0].Model, groups[0].History);
        return new { characters, credits = groups.Count == 0 ? (int?)null : characters == 0 ? 0 : unknown ? null : (int)Math.Ceiling(credits), measured, note, rate = pageRate, rateMeasured = pageMeasured, perKey };
    }
}
