using Porcelain.Core;
using SherpaOnnx;

namespace Porcelain.Engine;

public interface ITranscriber
{
    bool Busy { get; }
    Task<string> TranscribeAsync(float[] samples, CancellationToken stop);
}

/// <summary>Speech to text on this PC. One recording is read at a time, and the model leaves memory after five idle minutes.</summary>
public sealed class Transcriber(string folder) : ITranscriber, IDisposable
{
    public const int Rate = 16000;
    private static readonly TimeSpan Idle = TimeSpan.FromMinutes(5);
    private readonly SemaphoreSlim gate = new(1, 1);
    private OfflineRecognizer? recognizer;
    private Timer? unload;

    public bool Busy => gate.CurrentCount == 0;
    public Task WarmUpAsync() => TranscribeAsync(new float[Rate / 2], CancellationToken.None);

    public async Task<string> TranscribeAsync(float[] samples, CancellationToken stop)
    {
        if (samples.Length < 1920) return "";
        await gate.WaitAsync(stop);
        try
        {
            return await Task.Run(() =>
            {
                recognizer ??= Load();
                // Very short clips lose their last word unless some silence follows.
                var padded = new float[samples.Length + Rate / 2];
                samples.CopyTo(padded, 0);
                using var stream = recognizer.CreateStream();
                stream.AcceptWaveform(Rate, padded);
                recognizer.Decode(stream);
                return stream.Result.Text.Trim();
            }, stop);
        }
        finally
        {
            unload?.Dispose();
            unload = new Timer(_ => Unload(), null, Idle, Timeout.InfiniteTimeSpan);
            gate.Release();
        }
    }

    private OfflineRecognizer Load()
    {
        var config = new OfflineRecognizerConfig();
        config.ModelConfig.Transducer.Encoder = Path.Combine(folder, "encoder.int8.onnx");
        config.ModelConfig.Transducer.Decoder = Path.Combine(folder, "decoder.int8.onnx");
        config.ModelConfig.Transducer.Joiner = Path.Combine(folder, "joiner.int8.onnx");
        config.ModelConfig.Tokens = Path.Combine(folder, "tokens.txt");
        config.ModelConfig.ModelType = "nemo_transducer";
        config.ModelConfig.NumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
        config.DecodingMethod = "greedy_search";
        return new OfflineRecognizer(config);
    }

    private void Unload()
    {
        if (!gate.Wait(0)) return;
        try { recognizer?.Dispose(); recognizer = null; } finally { gate.Release(); }
    }

    public void Dispose() { unload?.Dispose(); gate.Wait(); recognizer?.Dispose(); recognizer = null; gate.Release(); }
}

/// <summary>Finds where speech starts and ends. Not safe to call from two threads at once.</summary>
public sealed class SpeechDetector : IDisposable
{
    private const int Window = 512;
    private readonly VoiceActivityDetector detector;
    private readonly List<float> waiting = [];

    public SpeechDetector(string model, float threshold = 0.6f, float silence = 0.6f, float longest = 90)
    {
        var config = new VadModelConfig { SampleRate = Transcriber.Rate, NumThreads = 1 };
        config.SileroVad.Model = model;
        config.SileroVad.Threshold = threshold;
        config.SileroVad.MinSilenceDuration = silence;
        config.SileroVad.MinSpeechDuration = 0.12f;
        config.SileroVad.MaxSpeechDuration = longest;
        config.SileroVad.WindowSize = Window;
        detector = new VoiceActivityDetector(config, longest + 10);
    }

    public bool Speaking => detector.IsSpeechDetected();

    /// <summary>Takes any amount of sound and returns the stretches of speech that ended in it, as sample positions.</summary>
    public IEnumerable<(int Start, int Length)> Feed(ReadOnlySpan<float> samples)
    {
        waiting.AddRange(samples);
        var found = new List<(int, int)>();
        int at = 0;
        for (; at + Window <= waiting.Count; at += Window)
        {
            detector.AcceptWaveform(waiting.GetRange(at, Window).ToArray());
            Take(found);
        }
        waiting.RemoveRange(0, at);
        return found;
    }

    public IEnumerable<(int Start, int Length)> Finish()
    {
        var found = new List<(int, int)>();
        detector.Flush();
        Take(found);
        return found;
    }

    private void Take(List<(int, int)> found)
    {
        while (!detector.IsEmpty())
        {
            var part = detector.Front();
            found.Add(((int)part.Start, part.Samples.Length));
            detector.Pop();
        }
    }

    public static bool HasSpeech(string model, float[] samples)
    {
        // A low threshold, because this only has to tell a quiet voice from an empty room.
        using var detector = new SpeechDetector(model, threshold: 0.3f, silence: 0.2f);
        bool heard = detector.Feed(samples).Any() || detector.Speaking;
        return heard || detector.Finish().Any();
    }

    public void Dispose() => detector.Dispose();
}
