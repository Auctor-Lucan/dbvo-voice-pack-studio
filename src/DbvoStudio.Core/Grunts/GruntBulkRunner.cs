using DbvoStudio.Core.ElevenLabs;

namespace DbvoStudio.Core.Grunts;

/// <summary>A failure that happened after the engine made the audio (decoding, trimming, writing, saving): not the engine's.</summary>
public sealed class AfterSynthesisException(string message, Exception inner) : Exception(message, inner);

/// <summary>
/// Runs a bulk generation: at most N requests at a time; right before each request the take is checked to still be wanted
/// (nothing is paid for a take that would be thrown away); each finished take is saved at once. Cancel stops the queue only:
/// requests already sent finish and their takes are kept. Three failures in a row after synthesis (disk, decoding, saving)
/// stop the job.
/// </summary>
public static class GruntBulkRunner
{
    public const int StopAfterFailuresInARow = 3;

    public sealed class Progress
    {
        public int Done { get; init; }
        public int Total { get; init; }
        public int Made { get; init; }
        public int Failed { get; init; }
        public int InFlight { get; init; }
        public bool Stopping { get; init; }
        public string Current { get; init; } = "";
    }

    public sealed class Result
    {
        public int Total { get; set; }
        public int Made { get; set; }
        public List<(GruntBulk.PlanItem Item, string Error)> Failed { get; } = new();
        /// <summary>Takes left out without a request: no longer wanted when their turn came.</summary>
        public List<(GruntBulk.PlanItem Item, string Why)> Skipped { get; } = new();
        /// <summary>Takes never sent (cancelled or stopped before their request).</summary>
        public int NotSent => Total - Made - Failed.Count - Skipped.Count;
        public bool Cancelled { get; set; }
        /// <summary>Set when the job stopped itself (failures in a row after synthesis).</summary>
        public string StoppedBecause { get; set; } = "";
    }

    /// <param name="check">Right before the request (the caller takes its lock): null = still wanted, else why not.</param>
    /// <param name="synth">Makes the take. It gets no cancellation: once sent, a request finishes.</param>
    /// <param name="save">Saves the take (the caller takes its lock); an exception is a failure after synthesis.</param>
    public static async Task<Result> RunAsync<T>(IReadOnlyList<GruntBulk.PlanItem> items, int concurrency,
        Func<GruntBulk.PlanItem, Task<string?>> check, Func<GruntBulk.PlanItem, Task<T>> synth, Func<GruntBulk.PlanItem, T, Task> save,
        Func<Exception, bool> isBusy, Action<Progress> progress, CancellationToken cancel)
    {
        var r = new Result { Total = items.Count };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var limiter = new AdaptiveLimiter(Math.Max(1, concurrency));
        int done = 0, inFlight = 0, inARow = 0;
        var gate = new object();
        void Report(string current) => progress(new Progress
        {
            Done = done, Total = items.Count, Made = r.Made, Failed = r.Failed.Count, InFlight = inFlight, Stopping = stop.IsCancellationRequested, Current = current,
        });
        using var onCancel = stop.Token.Register(() => Report(""));
        await Task.WhenAll(items.Select(async it =>
        {
            T made;
            try
            {
                var got = await limiter.RunAsync(async _ =>
                {
                    stop.Token.ThrowIfCancellationRequested(); // the queue stops here; nothing is sent
                    if (await check(it) is { } why) return (Skip: why, Value: default(T));
                    Interlocked.Increment(ref inFlight);
                    try { return (Skip: (string?)null, Value: await synth(it)); }
                    finally { Interlocked.Decrement(ref inFlight); }
                }, isBusy, ct: stop.Token);
                if (got.Skip != null)
                {
                    lock (gate) r.Skipped.Add((it, got.Skip));
                    Interlocked.Increment(ref done);
                    Report(it.Label);
                    return;
                }
                made = got.Value!;
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception e)
            {
                lock (gate) r.Failed.Add((it, FriendlyText(e)));
                if (e is AfterSynthesisException) AfterSynthesisFailed(e);
                Interlocked.Increment(ref done);
                Report(it.Label);
                return;
            }
            // The take is made (and paid for): it is saved even when Cancel was pressed meanwhile.
            try
            {
                await save(it, made);
                lock (gate) { r.Made++; inARow = 0; }
            }
            catch (Exception e)
            {
                lock (gate) r.Failed.Add((it, FriendlyText(e)));
                AfterSynthesisFailed(e);
            }
            Interlocked.Increment(ref done);
            Report(it.Label);
        }));
        r.Cancelled = cancel.IsCancellationRequested;
        return r;

        void AfterSynthesisFailed(Exception e)
        {
            lock (gate)
            {
                if (++inARow < StopAfterFailuresInARow || r.StoppedBecause.Length > 0) return;
                r.StoppedBecause = $"{StopAfterFailuresInARow} takes in a row were made but couldn't be decoded or saved ({FriendlyText(e)}). Check the free disk space and the project folder, then retry the failed ones.";
            }
            try { stop.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    private static string FriendlyText(Exception e) => Text.FriendlyError.From(e is AfterSynthesisException a ? a.InnerException ?? a : e);
}
