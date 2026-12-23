using Porcelain.Core;

namespace Porcelain.Engine;

/// <summary>Sound from a microphone as 16 kHz mono samples between -1 and 1.</summary>
public interface IMicrophone : IDisposable
{
    event Action<float[]>? Heard;
    /// <summary>Raised when the device fails or is unplugged. Nothing recorded across a gap is used.</summary>
    event Action<string>? Failed;
    void Start(string device);
    void Stop();
}

/// <summary>One finished piece of speech. Times are in seconds on the clock the assistant uses.</summary>
public sealed record Utterance(string Words, double Began, double Ended);

/// <summary>
/// Turns microphone sound into utterances. The microphone is open only between Start and Stop. Results are
/// raised on the context that called Start, in the order they were spoken.
/// </summary>
public sealed class VoiceInput(IMicrophone microphone, ITranscriber transcriber, string detectorModel, Func<double> clock)
{
    private const int Rate = Transcriber.Rate;
    private const int QuietSplit = 50 * Rate, ForcedSplit = 155 * Rate, Longest = 45 * 60 * Rate;

    private sealed class Session
    {
        public required bool HandsFree;
        public required SynchronizationContext? Home;
        public SpeechDetector? Detector;
        public readonly List<float> Sound = [];
        /// <summary>How many samples were dropped from the front of <see cref="Sound"/>.</summary>
        public int Dropped;
        public int Total;
        public double Started;
        public Task Work = Task.CompletedTask;
        public readonly List<string> Pieces = [];
        public readonly CancellationTokenSource Stop = new();
        public bool Previewing, Broken;
        public int PreviewedAt;
    }

    private readonly Lock gate = new();
    private Session? session;

    public bool Listening { get { lock (gate) return session is not null; } }
    public event Action<double>? Level;
    /// <summary>The words so far. They may still change and are only for display.</summary>
    public event Action<string>? Preview;
    public event Action<Utterance>? Finished;
    public event Action? SpeechBegan;
    public event Action<string>? Failed;

    public void StartHold(string device) => Start(device, handsFree: false);
    public void StartHandsFree(string device) => Start(device, handsFree: true);

    private void Start(string device, bool handsFree)
    {
        lock (gate)
        {
            if (session is not null) throw new VoiceIssue("The microphone is already in use.");
            session = new()
            {
                HandsFree = handsFree, Home = SynchronizationContext.Current, Started = clock(),
                Detector = handsFree ? new SpeechDetector(detectorModel) : null,
            };
        }
        microphone.Heard += Take;
        microphone.Failed += Break;
        try { microphone.Start(device); }
        catch { Close(); throw; }
    }

    private Session? Close()
    {
        microphone.Heard -= Take;
        microphone.Failed -= Break;
        microphone.Stop();
        lock (gate)
        {
            var ended = session;
            session = null;
            ended?.Detector?.Dispose();
            return ended;
        }
    }

    public void Abandon() => Close()?.Stop.Cancel();

    /// <summary>Ends a held recording and returns everything that was said, or an empty string.</summary>
    public async Task<Utterance> FinishHoldAsync()
    {
        var s = Close() ?? throw new VoiceIssue("I wasn’t listening.");
        if (s.Broken) throw new VoiceIssue("The microphone stopped while you were speaking, so I didn’t use that recording.");
        double ended = clock();
        await s.Work;
        float[] rest = [.. s.Sound];
        if (s.Pieces.Count == 0 && (rest.Length < 1920 || rest.Max(Math.Abs) < 0.002f || !await Task.Run(() => SpeechDetector.HasSpeech(detectorModel, rest)))) return new("", s.Started, ended);
        string last = await transcriber.TranscribeAsync(rest, s.Stop.Token);
        return new(string.Join(' ', s.Pieces.Append(last).Where(p => p.Length > 0)), s.Started, ended);
    }

    public void StopHandsFree() => Abandon();

    private void Break(string why)
    {
        lock (gate) { if (session is null) return; session.Broken = true; }
        Post(session, () => Failed?.Invoke(why));
    }

    private static void Post(Session? s, Action action)
    {
        if (s?.Home is { } home) home.Post(_ => { if (!s.Stop.IsCancellationRequested) action(); }, null); else action();
    }

    private void Take(float[] samples)
    {
        lock (gate)
        {
            if (session is not { } s || s.Broken || samples.Length == 0) return;
            if (s.Total == 0) s.Started = clock() - samples.Length / (double)Rate;
            bool before = s.Detector?.Speaking ?? false;
            s.Sound.AddRange(samples);
            s.Total += samples.Length;
            double sum = 0;
            foreach (float v in samples) sum += v * v;
            double level = Math.Sqrt(sum / samples.Length);
            Post(s, () => Level?.Invoke(level));

            if (s.HandsFree) TakeHandsFree(s, samples, before);
            else TakeHeld(s, level);
        }
    }

    private void TakeHandsFree(Session s, float[] samples, bool before)
    {
        foreach (var (start, length) in s.Detector!.Feed(samples))
        {
            // A quarter second before and an eighth after, so soft first and last sounds are kept.
            int from = Math.Max(s.Dropped, start - Rate / 4), to = Math.Min(s.Total, start + length + Rate / 8);
            if (to <= from) continue;
            float[] clip = s.Sound.GetRange(from - s.Dropped, to - from).ToArray();
            double began = s.Started + start / (double)Rate, ended = s.Started + (start + length) / (double)Rate;
            s.Work = Follow(s, s.Work, clip, words => { if (words.Length > 0) Post(s, () => Finished?.Invoke(new(words, began, ended))); });
        }
        bool speaking = s.Detector.Speaking;
        if (speaking && !before) Post(s, () => SpeechBegan?.Invoke());
        if (speaking) Show(s, Math.Min(s.Sound.Count, 12 * Rate));
        // Keep the longest turn plus its lead-in, and only a few seconds while nobody speaks.
        int keep = speaking ? 95 * Rate : 4 * Rate;
        if (s.Sound.Count > keep + 5 * Rate) { int drop = s.Sound.Count - keep; s.Sound.RemoveRange(0, drop); s.Dropped += drop; }
    }

    private void TakeHeld(Session s, double level)
    {
        if (s.Total > Longest) { s.Broken = true; Post(s, () => Failed?.Invoke("That recording reached 45 minutes.")); return; }
        // Long dictation is read in parts while the person speaks, so the end does not have to wait for all of it.
        if (s.Sound.Count > QuietSplit && level < 0.004 || s.Sound.Count > ForcedSplit)
        {
            float[] clip = [.. s.Sound];
            s.Dropped += s.Sound.Count;
            s.Sound.Clear();
            s.PreviewedAt = s.Total;
            s.Work = Follow(s, s.Work, clip, words => { if (words.Length > 0) lock (gate) s.Pieces.Add(words); });
            return;
        }
        Show(s, s.Sound.Count);
    }

    private async Task Follow(Session s, Task before, float[] clip, Action<string> then)
    {
        try { await before; then(await transcriber.TranscribeAsync(clip, s.Stop.Token)); }
        catch (OperationCanceledException) { }
        catch (Exception e) { Post(s, () => Failed?.Invoke("Speech recognition failed: " + e.Message)); }
    }

    /// <summary>Reads the sound so far when the recogniser is free, about once a second.</summary>
    private void Show(Session s, int samples)
    {
        if (s.Previewing || transcriber.Busy || s.Total - s.PreviewedAt < 0.8 * Rate || samples < Rate / 2 || Preview is null) return;
        s.Previewing = true;
        s.PreviewedAt = s.Total;
        float[] clip = s.Sound.GetRange(s.Sound.Count - samples, samples).ToArray();
        _ = Run();
        async Task Run()
        {
            try
            {
                string words = await transcriber.TranscribeAsync(clip, s.Stop.Token);
                if (words.Length > 0) Post(s, () => Preview?.Invoke(words));
            }
            catch (Exception) { }
            finally { lock (gate) s.Previewing = false; }
        }
    }
}
