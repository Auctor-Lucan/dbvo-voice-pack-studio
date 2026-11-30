using System.IO;
using System.Net.Http;
using System.Text.Json;
using DbvoStudio.Core.ElevenLabs;
using DbvoStudio.Core.Grunts;
using DbvoStudio.Core.Projects;
using DbvoStudio.Core.Text;

namespace DbvoStudio.App;

/// <summary>
/// Player Grunts Tool bulk tools: each DDF line's spoken text, the PPA groups' prompts, bulk tagging (one undo step) and bulk
/// generation (a Studio job: one take per line without audio, or N takes per PPA group).
/// </summary>
public sealed partial class Backend
{
    /// <summary>The takes of each project's last bulk generation that failed, for "Retry the failed ones" (kept until the app closes).</summary>
    private readonly Dictionary<string, List<GruntBulk.PlanItem>> _grBulkFailed = new();

    private async Task<object?> DispatchGruntBulk(string m, JsonElement p)
    {
        switch (m)
        {
            case "grunts.spoken": return await Locked(() => GrSpoken(p));
            case "grunts.ppaPrompts": return await Locked(() => GrPpaPrompts(p));
            case "grunts.bulkScope": return await Locked(() => GrBulkScope(p));
            case "grunts.bulkTag": return await Locked(() => GrBulkTag(p));
            case "grunts.bulkPlan": return await GrBulkPlan(p);
            case "grunts.bulkGenerate": return await StartGrBulk(p);
            default: return NotHandled;
        }
    }

    /// <summary>
    /// While a bulk generation of this project runs, changes that would throw its paid takes away (packs, voice sex, removing
    /// lines, groups or topics, moving lines) are refused.
    /// </summary>
    private void GrNotWhileBulk(string projectId, string what)
    {
        if (_jobCts != null && _generating == "grunts:" + projectId)
            throw new InvalidOperationException($"Bulk generation is running for this project (the bar at the top), so {what} has to wait: it could throw away takes that are paid for. Wait for it to finish, or press Cancel there (takes already sent are kept), then try again.");
    }

    /// <summary>A dialogue pack the running bulk generation's project voices (its lines would change under the job).</summary>
    private void GrNotWhileBulkVoices(string packId, string what)
    {
        if (_jobCts == null || _generating is not { } g || !g.StartsWith("grunts:", StringComparison.Ordinal)) return;
        GruntProject running;
        try { running = LoadGr(g["grunts:".Length..]); } catch { return; }
        if (running.Ddf.Packs.Any(x => x.Equals(packId, StringComparison.OrdinalIgnoreCase))) GrNotWhileBulk(running.Id, what);
    }

    private static GruntBulk.Scope GrScope(JsonElement p)
    {
        var s = new GruntBulk.Scope();
        if (!p.TryGetProperty("scope", out var sc) || sc.ValueKind != JsonValueKind.Object) return s;
        s.Kind = S(sc, "kind", "project");
        s.PackId = S(sc, "packId");
        if (sc.TryGetProperty("eventIds", out var ids) && ids.ValueKind == JsonValueKind.Array)
            s.EventIds = ids.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList();
        if (s.Kind == "events" && s.EventIds.Count == 0) throw new InvalidOperationException("No topics or groups are selected.");
        return s;
    }

    private (GruntProject Proj, List<GruntEventDef> Events) GrScopeEvents(JsonElement p)
    {
        var proj = LoadGr(S(p, "id"));
        if (proj.Target is not (GruntTargets.Ddf or GruntTargets.Ppa or GruntTargets.Ostim)) throw new InvalidOperationException("Bulk tagging and generation are for DDF, PPA and OStim voice projects.");
        var (cat, _) = GrCatalogFor(proj);
        var scope = GrScope(p);
        if (scope.Kind == "retry")
        {
            var ids = GrFailedFor(proj.Id).Select(i => i.EventId).ToHashSet();
            return (proj, cat.Events.Where(e => ids.Contains(e.Id)).ToList());
        }
        return (proj, GruntBulk.EventsIn(cat.Events, scope));
    }

    private List<GruntBulk.PlanItem> GrFailedFor(string id) { lock (_grBulkFailed) return _grBulkFailed.TryGetValue(id, out var l) ? l.ToList() : new(); }

    /// <summary>One DDF line's spoken text (empty or the subtitle: back to following the subtitle).</summary>
    private object GrSpoken(JsonElement p)
    {
        var proj = LoadGr(S(p, "id"));
        if (!GruntBulk.HasSpokenLines(proj)) throw new InvalidOperationException("Spoken texts per line are for DDF and OStim voice projects.");
        var (cat, _) = GrCatalogFor(proj);
        var ev = cat.Events.FirstOrDefault(e => e.Id == S(p, "eventId")) ?? throw new InvalidOperationException("Topic not found.");
        var slot = ev.Slots.FirstOrDefault(s => s.Id == S(p, "slotId")) ?? throw new InvalidOperationException("That line isn't in the topic any more.");
        if (GruntBulk.SetSpoken(proj, ev, slot, S(p, "text"))) _lib.Save(proj);
        return GrDto(proj);
    }

    /// <summary>A PPA group's prompts and take count; reset = back to the group's defaults.</summary>
    private object GrPpaPrompts(JsonElement p)
    {
        var proj = LoadGr(S(p, "id"));
        var (cat, _) = GrCatalogFor(proj);
        var ev = cat.Events.FirstOrDefault(e => e.Id == S(p, "eventId")) ?? throw new InvalidOperationException("Group not found.");
        if (!GruntBulk.UsesPrompts(proj, ev)) throw new InvalidOperationException("Prompts are for PPA groups and OStim sound groups.");
        if (B(p, "reset")) GruntBulk.ResetPrompts(proj, ev);
        else
        {
            var cur = GruntBulk.PromptsFor(proj, ev);
            var texts = p.TryGetProperty("texts", out var t) && t.ValueKind == JsonValueKind.Array
                ? t.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList() : cur.Texts;
            int takes = p.TryGetProperty("takes", out var k) && k.ValueKind == JsonValueKind.Number ? (int)Math.Round(k.GetDouble()) : cur.Takes;
            GruntBulk.SetPrompts(proj, ev, texts, takes);
        }
        _lib.Save(proj);
        return GrDto(proj);
    }

    /// <summary>The tag chips an engine performs (the same as the text-to-speech window offers).</summary>
    private static List<string> GrEngineTags(VoicePack? v) => (v?.Engine ?? "elevenlabs") switch
    {
        "omnivoice" => new List<string> { "[laughter]", "[sigh]" },
        "inworld" => new List<string> { "[laugh]", "[sigh]", "[breathe]", "[gasp]", "[chuckle]", "[clear throat]" }.Concat(v?.Tags ?? new()).Distinct().ToList(),
        "minimax" => new List<string> { "[laughs]", "[chuckle]", "[sighs]", "[gasps]", "[clears throat]" },
        "cartesia" => new List<string> { "[laughter]" }.Concat(Core.Engines.TtsEngines.CartesiaEmotions.Take(12).Select(e => "[" + e + "]")).ToList(),
        "voxcpm" => new List<string>(), // VoxCPM reads tags aloud
        _ => v?.Tags ?? new List<string>(),
    };

    /// <summary>The words an engine actually gets for a spoken text (tags it doesn't perform are left out), without pronunciation rules.</summary>
    private static string GrEngineWords(VoicePack v, string spoken, bool sendTags)
    {
        var engine = v.Engine ?? "elevenlabs";
        var text = sendTags ? spoken : Core.Naming.SpokenText.StripTags(spoken);
        return engine switch
        {
            "elevenlabs" or "voxcpm" => text,
            "omnivoice" => Core.Engines.TtsEngines.EngineText("omnivoice", text).Text,
            _ => Core.Engines.TtsEngines.EngineText(engine, text, v.MiniMax.Model).Text,
        };
    }

    /// <summary>What a scope covers (before anything runs), and the tags to offer: the project's own and the voice pack's.</summary>
    private object GrBulkScope(JsonElement p)
    {
        var (proj, events) = GrScopeEvents(p);
        var c = GruntBulk.Count(proj, events);
        var (cat, _) = GrCatalogFor(proj);
        var texts = proj.Target == GruntTargets.Ddf
            ? cat.Events.SelectMany(e => e.Slots.Select(s => GruntBulk.SpokenFor(proj, e, s)))
            : cat.Events.SelectMany(e => GruntBulk.PromptsFor(proj, e).Texts);
        var v = _lib.LoadVoicePacks().FirstOrDefault(x => x.Id == proj.VoicePackId);
        return new
        {
            lines = c.Lines, topics = c.Topics, hidden = c.Hidden, withAudio = c.WithAudio, target = proj.Target,
            projectTags = GruntBulk.TagsIn(texts), voiceTags = GrEngineTags(v), engine = v?.Engine ?? "",
        };
    }

    /// <summary>Preview (apply off: nothing changes) or apply a tag operation over a scope; applying is one undo step.</summary>
    private object GrBulkTag(JsonElement p)
    {
        var (proj, events) = GrScopeEvents(p);
        var op = new GruntBulk.TagOp();
        if (p.TryGetProperty("op", out var o) && o.ValueKind == JsonValueKind.Object)
        {
            op.Kind = S(o, "kind", "add-start"); op.Tag = S(o, "tag"); op.Merge = !o.TryGetProperty("merge", out var mg) || mg.ValueKind != JsonValueKind.False;
            op.Find = S(o, "find"); op.Replace = S(o, "replace");
        }
        if (op.Kind is "add-start" or "add-end" or "remove" && GruntBulk.TagWord(op.Tag).Length == 0) throw new InvalidOperationException("Write the tag first.");
        if (op.Kind == "replace" && op.Find.Length == 0) throw new InvalidOperationException("Write the text to find first.");
        if (op.Kind == "reset" && proj.Target == GruntTargets.Ppa) throw new InvalidOperationException("PPA prompts have no subtitle to go back to.");
        bool apply = B(p, "apply");
        var r = GruntBulk.ApplyTags(proj, events, op, apply);
        if (apply && r.Changed > 0) _lib.Save(proj);
        return new
        {
            changed = r.Changed, lines = r.Lines, topics = r.Topics, hidden = r.Hidden, applied = apply && r.Changed > 0,
            samples = r.Samples.Select(x => new { before = x.Before, after = x.After }),
            project = apply && r.Changed > 0 ? GrDto(proj) : null,
        };
    }

    // ------------------------------------------------------------------ bulk generation

    private sealed record GrBulkSetup(GruntProject Proj, VoicePack Voice, GruntBulk.Plan Plan, GrSynthOptions Options, int Concurrency,
        int Chars, int CharsNoCtx, int TagOnly, int Silent, string Problem);

    /// <summary>The plan of a bulk generation, the settings it uses and what it bills (under the page lock).</summary>
    private GrBulkSetup GrBulkPrepare(JsonElement p)
    {
        var (proj, events) = GrScopeEvents(p);
        var v = GrVoice(proj);
        GruntBulk.Plan plan;
        if (GrScope(p).Kind == "retry")
        {
            // Exactly the takes that failed last time, if they are still wanted.
            plan = GruntBulk.RetryPlan(proj, events, GrFailedFor(proj.Id));
        }
        else plan = GruntBulk.MakePlan(proj, events, proj.Target == GruntTargets.Ddf && B(p, "redo"));
        var o = GrSynthOptionsFrom(p, v);
        // PPA: a new seed for every take (the same seed would make the same take for the same prompt).
        if (proj.Target == GruntTargets.Ppa) o = o with { KeepSeed = false };
        var engine = v.Engine ?? "elevenlabs";
        int conc = engine switch
        {
            "voxcpm" => v.VoxCpm.Concurrency, "omnivoice" => v.OmniVoice.Concurrency, "fish" => v.Fish.Concurrency, "inworld" => v.Inworld.Concurrency,
            "cartesia" => v.Cartesia.Concurrency, "minimax" => v.MiniMax.Concurrency, "openai" => v.OpenAi.Concurrency, _ => v.Eleven.Concurrency,
        };
        var prons = Phase2Service.MergePronunciations(_settings.Pronunciations, v.Pronunciations);
        string model = engine == "elevenlabs" ? v.Eleven.ModelId : "local";
        var texts = plan.Items.Select(i => o.SendTags ? i.Spoken : Core.Naming.SpokenText.StripTags(i.Spoken)).ToList();
        int chars = GruntBulk.BilledCharacters(texts, prons, model, engine == "elevenlabs" && o.TagsAsContext);
        int charsNoCtx = GruntBulk.BilledCharacters(texts, prons, model, false);
        // Prompts that are only tags ("[soft moan]"): ElevenLabs gets the tag as its text (billed, no context); an engine that
        // leaves those tags out would get nothing to say, so the job is refused before anything is sent.
        int tagOnly = plan.Items.Count(i => Core.Naming.SpokenText.StripTags(i.Spoken).Trim().Length == 0);
        int silent = plan.Items.Count(i => GrEngineWords(v, i.Spoken, o.SendTags).Trim().Length == 0);
        var problem = GrVoiceProblem(v, engine, GrHasKey(v));
        if (problem.Length == 0 && silent > 0)
            problem = $"{silent} {(proj.Target == GruntTargets.Ppa ? "prompt take(s) are" : "line(s) are")} only tags that {Core.Engines.TtsEngines.Name(engine)} doesn't perform, so it would get nothing to say. Add words after the tag (e.g. [soft moan] Mmm...), or use a voice pack whose engine performs the tag.";
        return new GrBulkSetup(proj, v, plan, o, Math.Clamp(conc, 1, 10), chars, charsNoCtx, tagOnly, silent, problem);
    }

    private static string GrVoiceProblem(VoicePack v, string engine, bool hasKey)
    {
        if (v.CurrentVoice(false).Name.Length == 0 && (engine != "elevenlabs" || v.Eleven.VoiceId.Length == 0)) return $"The voice pack {v.Name} has no {Core.Engines.TtsEngines.Name(engine)} voice yet.";
        if (!hasKey) return engine == "elevenlabs" ? "Text-to-speech needs your ElevenLabs API key (Global Settings → General & tools → ElevenLabs)." : $"{Core.Engines.TtsEngines.Name(engine)} needs its key (Global Settings → General & tools).";
        return "";
    }

    private bool GrHasKey(VoicePack v)
    {
        var engine = v.Engine ?? "elevenlabs";
        return engine == "elevenlabs" ? !string.IsNullOrWhiteSpace(Secrets.Unprotect(_settings.ElevenLabsApiKey))
            : !Core.Engines.TtsEngines.IsCloud(engine) || HasEngineKey(engine) || engine == "openai" && Core.Engines.TtsEngines.IsLocalAddress(v.OpenAi.BaseUrl);
    }

    /// <summary>The model's credit rate and, when it can't be had, why (never blaming the key when there is one).</summary>
    private async Task<(double? Rate, string Why)> GrCreditRate(string modelId, bool hasKey)
    {
        if (!hasKey) return (null, "no ElevenLabs API key is set, so the model's rate can't be read");
        try
        {
            if (_models == null) { using var c = Client(); _models = await c.GetModelsAsync(); }
        }
        catch (Exception e) { return (null, "ElevenLabs' model list couldn't be read (" + FriendlyError.From(e) + ")"); }
        var m = _models.FirstOrDefault(x => x.ModelId == modelId);
        if (m == null) return (null, $"{modelId} isn't in ElevenLabs' model list");
        if (m.Rates == null) return (null, $"ElevenLabs gives no credit rate for {modelId}");
        return (m.Rates.CharacterCostMultiplier * m.Rates.CostDiscountMultiplier, "");
    }

    /// <summary>What a bulk generation would do: lines or takes, characters billed (leading tags as context respected) and credits.</summary>
    private async Task<object?> GrBulkPlan(JsonElement p)
    {
        GrBulkSetup? s = null;
        await Locked(() => { s = GrBulkPrepare(p); return null; });
        var (proj, v, plan, o, conc, chars, charsNoCtx, tagOnly, silent, problem) = s!;
        var engine = v.Engine ?? "elevenlabs";
        string model = engine == "elevenlabs" ? v.Eleven.ModelId : "";
        bool hasKey = GrHasKey(v);
        // Outside the lock: the model's credit rate (ElevenLabs' model list, cached; only with a key).
        (double? Rate, string Why) cr = engine == "elevenlabs" ? await GrCreditRate(model, hasKey) : (null, "");
        var (rate, rateWhy) = cr;
        return new
        {
            target = proj.Target, retry = GrScope(p).Kind == "retry", failedKept = GrFailedFor(proj.Id).Count,
            items = plan.Items.Count, events = plan.Events, poolItems = plan.Items.Count(i => i.Take > 0), lineItems = plan.Items.Count(i => i.Take == 0), emptyGroups = plan.EmptyGroups, keptWithAudio = plan.KeptWithAudio, redone = plan.Redone, hidden = plan.Hidden,
            skippedEvents = plan.SkippedEvents, empty = plan.Empty, stale = plan.Stale, audioStale = plan.AudioStale, tagOnly, silent,
            chars, charsNoCtx, rate, rateWhy, credits = rate == null ? (int?)null : (int)Math.Ceiling(chars * rate.Value),
            engine, engineName = Core.Engines.TtsEngines.Name(engine), cloud = engine == "elevenlabs" || Core.Engines.TtsEngines.IsCloud(engine),
            model, voicePack = v.Name, voiceName = v.CurrentVoice(false).Name, concurrency = conc,
            ctxAvailable = ContextAvailable(v), ctxDefault = DefaultContext(v), ctx = o.TagsAsContext,
            discrete = engine == "elevenlabs" && ModelCapabilities.HasDiscreteStability(model),
            stability = v.Eleven.Stability, speed = o.Speed ?? GrPackSpeed(v), speedMin = GrSpeedRange(engine).Min, speedMax = GrSpeedRange(engine).Max,
            seed = engine == "elevenlabs" ? v.Eleven.Seed : null,
            problem,
            first = plan.Items.Take(5).Select(i => new { i.Label, i.Spoken }),
        };
    }

    private static double GrPackSpeed(VoicePack v) => (v.Engine ?? "elevenlabs") switch
    {
        "omnivoice" => v.OmniVoice.Speed, "fish" => v.Fish.Speed, "inworld" => v.Inworld.SpeakingRate, "cartesia" => v.Cartesia.Speed,
        "minimax" => v.MiniMax.Speed, "openai" => v.OpenAi.Speed, "voxcpm" => 1, _ => v.Eleven.Speed,
    };

    private static bool GrBusy(Exception ex) =>
        ex is ElevenLabsException { Retryable: true } || ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests };

    /// <summary>
    /// Starts the bulk generation job: right before each request the take is checked to still be wanted; every take is saved to
    /// its line (DDF) or appended to its group (PPA) as soon as it is made. Cancel stops the queue; requests already sent finish
    /// and their takes are kept. The failed takes are kept for "Retry the failed ones".
    /// </summary>
    private async Task<object?> StartGrBulk(JsonElement p)
    {
        if (_jobCts != null) throw new InvalidOperationException("Another task is still running (see the bar at the top). Wait for it to finish, or press Cancel there.");
        var id = S(p, "id");
        GrBulkSetup s;
        await _gate.WaitAsync();
        try { s = GrBulkPrepare(p); } finally { _gate.Release(); }
        var (proj, v, plan, o, conc, chars, _, _, _, problem) = s;
        if (problem.Length > 0) throw new InvalidOperationException(problem);
        if (plan.Items.Count == 0)
            throw new InvalidOperationException(GrScope(p).Kind == "retry" ? "Nothing to retry: the failed takes are made, or their lines aren't waiting for one any more."
                : proj.Target == GruntTargets.Ppa ? "Nothing to generate: the groups in this scope have no prompts or 0 takes to make." : "Nothing to generate: every line in this scope has audio (turn on redo to replace it).");
        // What the confirm showed must still be true: the same takes, the same characters billed, the same context choice.
        int? Int(string n) => p.TryGetProperty(n, out var x) && x.ValueKind == JsonValueKind.Number ? x.GetInt32() : null;
        bool? ctxShown = p.TryGetProperty("expectCtx", out var ec) && ec.ValueKind is JsonValueKind.True or JsonValueKind.False ? ec.ValueKind == JsonValueKind.True : null;
        if (GruntBulk.CheckExpected(plan.Items.Count, chars, o.TagsAsContext, Int("expect"), Int("expectChars"), ctxShown) is { } changed)
            throw new InvalidOperationException(changed + " Nothing was sent.");
        var items = plan.Items.ToList();
        bool retry = GrScope(p).Kind == "retry";
        _jobCts = NewJob("grunts:" + id);
        var ct = _jobCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                Emit("progress", new { kind = "grunts-bulk", id, done = 0, total = items.Count, message = $"Generating 0/{items.Count}" });
                var r = await GruntBulkRunner.RunAsync(items, conc,
                    check: async it =>
                    {
                        await _gate.WaitAsync();
                        try
                        {
                            var cur = LoadGr(id);
                            return GruntBulk.StillNeeded(cur, GrCatalogFor(cur).Cat.Events.FirstOrDefault(e => e.Id == it.EventId), it);
                        }
                        finally { _gate.Release(); }
                    },
                    // Takes of a sound group (PPA, OStim) always get a new seed: the same seed would make the same take of a prompt.
                    synth: it => GrSynth(v, it.Spoken, it.Take > 0 ? o with { KeepSeed = false } : o, CancellationToken.None),
                    save: async (it, made) =>
                    {
                        try
                        {
                            await _gate.WaitAsync();
                            try { GrBulkSave(id, it, made.Wav, made.Seconds); }
                            finally { _gate.Release(); }
                        }
                        finally { try { File.Delete(made.Wav); } catch { } }
                    },
                    GrBusy,
                    x => Emit("progress", new
                    {
                        kind = "grunts-bulk", id, done = x.Done, total = x.Total, failed = x.Failed, current = x.Current, stopping = x.Stopping, inFlight = x.InFlight,
                        message = x.Stopping ? (x.InFlight > 0 ? $"Stopping: waiting for {x.InFlight} request(s) already sent" : "Stopping…") : $"Generating {x.Done}/{x.Total}",
                    }),
                    ct);
                lock (_grBulkFailed)
                {
                    // Retry keeps what still failed; a new run replaces the list.
                    _grBulkFailed[id] = r.Failed.Select(f => f.Item).ToList();
                }
                var head = r.StoppedBecause.Length > 0 ? $"Stopped: {r.StoppedBecause} "
                    : r.Cancelled ? "Cancelled. " : "";
                var msg = head + $"{r.Made} take(s) made and kept"
                    + (r.NotSent > 0 ? $", {r.NotSent} not sent" : "")
                    + (r.Skipped.Count > 0 ? $", {r.Skipped.Count} left out because their line changed while the job ran (nothing was sent for them)" : "")
                    + (r.Failed.Count > 0 ? $", {r.Failed.Count} failed. First error: {r.Failed[0].Error}" : ".");
                Emit("jobDone", new
                {
                    kind = "grunts-bulk", id, ok = !r.Cancelled && r.StoppedBecause.Length == 0 && r.Failed.Count == 0, cancelled = r.Cancelled, stopped = r.StoppedBecause,
                    made = r.Made, notSent = r.NotSent, total = r.Total, retry, target = proj.Target, message = msg,
                    failed = r.Failed.Count, failedLines = r.Failed.Take(200).Select(x => new { label = x.Item.Label, error = x.Error }),
                    skippedLines = r.Skipped.Take(200).Select(x => new { label = x.Item.Label, why = x.Why }),
                    firstError = r.Failed.Count > 0 ? r.Failed[0].Error : "",
                });
            }
            catch (Exception e)
            {
                App.Log("Player Grunts bulk generation failed: " + e);
                Emit("jobDone", new { kind = "grunts-bulk", id, ok = false, message = $"Bulk generation stopped: {FriendlyError.From(e)} Takes made before that are kept." });
            }
            finally { _generating = null; _jobCts = null; }
        });
        return new { started = true, total = items.Count };
    }

    /// <summary>
    /// Saves one finished take: onto its DDF line (replacing the line's audio when it was redone) or at the end of its PPA
    /// group. The old file of a redone line is deleted only once the project is saved; if saving fails, nothing changes.
    /// </summary>
    private void GrBulkSave(string projectId, GruntBulk.PlanItem it, string wav, double seconds)
    {
        var proj = LoadGr(projectId);
        var (cat, _) = GrCatalogFor(proj);
        var ev = cat.Events.FirstOrDefault(e => e.Id == it.EventId);
        if (GruntBulk.StillNeeded(proj, ev, it) is { } why) throw new InvalidOperationException($"The take was made but not kept: {why}.");
        var folder = GrFolder(proj);
        var rel = GruntBulk.CopyToNewTake(wav, folder, ev!.Id);
        var dest = Path.Combine(folder, rel);
        Core.Audio.WavFile w;
        try { w = Core.Audio.WavFile.Read(dest); }
        catch (Exception e) { try { File.Delete(dest); } catch { } throw new AfterSynthesisException("The take couldn't be read.", e); }
        var (_, deleteAfter, undo) = GruntBulk.ApplyTake(proj, ev, it, rel, w.DurationSeconds, w.SampleRate, w.Channels, folder);
        try { _lib.Save(proj); }
        catch
        {
            undo();
            try { File.Delete(dest); } catch { }
            throw;
        }
        if (deleteAfter != null) try { File.Delete(deleteAfter); } catch { }
    }
}
