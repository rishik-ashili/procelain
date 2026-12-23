using System.IO;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Porcelain.Core;
using Porcelain.Engine;
using Windows.Media.SpeechSynthesis;

namespace Porcelain.App;

/// <summary>Records from a microphone and gives 16 kHz mono sound.</summary>
internal sealed class Microphone : IMicrophone
{
    private readonly Lock gate = new();
    private WasapiRecorder? recorder;
    private WaveIn? simple;
    private object? current;
    private Resampler? rate;

    public event Action<float[]>? Heard;
    public event Action<string>? Failed;

    public static IReadOnlyList<(string Id, string Name)> Devices()
    {
        try
        {
            using var all = new MMDeviceEnumerator();
            return all.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).Select(d => (d.ID, d.FriendlyName)).ToList();
        }
        catch (Exception) { return []; }
    }

    public void Start(string device)
    {
        lock (gate)
        {
            if (current is not null) return;
            rate = null;
            try { Open(device); }
            catch (Exception e)
            {
                current = null;
                Close();
                throw new VoiceIssue(e is UnauthorizedAccessException || e.HResult == unchecked((int)0x80070005)
                    ? "Windows is blocking the microphone. Turn on Settings › Privacy & security › Microphone › Let desktop apps access your microphone."
                    : "I can’t open the microphone. Check that one is connected, or choose another in Settings.");
            }
        }
    }

    private void Open(string device)
    {
        try
        {
            using var all = new MMDeviceEnumerator();
            MMDevice? chosen = null;
            if (device.Length > 0) try { chosen = all.GetDevice(device); if (chosen.State != DeviceState.Active) chosen = null; } catch (Exception) { }
            chosen ??= all.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
            // Sound still arrives every few milliseconds. The long buffer only keeps it safe while the PC is busy.
            // The communications mode asks Windows to remove the app's own voice and room noise where the PC can.
            var opened = new WasapiRecorderBuilder().WithDevice(chosen).WithSharedMode().WithEventSync().WithBufferLength(400).WithCommunicationsMode().Build();
            recorder = opened;
            current = opened;
            opened.DataAvailable += (buffer, flags, _, _) => Take(opened, flags.HasFlag(AudioClientBufferFlags.Silent) ? new byte[buffer.Length] : buffer, opened.WaveFormat);
            opened.RecordingStopped += (_, _) => Stopped(opened);
            opened.StartRecording();
        }
        catch (Exception e) when (e is not UnauthorizedAccessException && e.HResult != unchecked((int)0x80070005) && WaveIn.DeviceCount > 0)
        {
            Close();
            var opened = new WaveIn { WaveFormat = new WaveFormat(16000, 16, 1), BufferMilliseconds = 40, NumberOfBuffers = 10 };
            simple = opened;
            current = opened;
            opened.DataAvailable += (_, data) => Take(opened, data.BufferSpan, opened.WaveFormat);
            opened.RecordingStopped += (_, _) => Stopped(opened);
            opened.StartRecording();
        }
    }

    private void Take(object from, ReadOnlySpan<byte> bytes, WaveFormat format)
    {
        float[] ready;
        lock (gate)
        {
            if (!ReferenceEquals(from, current) || bytes.Length == 0) return;
            rate ??= new Resampler(format.SampleRate);
            ready = rate.Feed(Mono(bytes, format));
        }
        if (ready.Length > 0) Heard?.Invoke(ready);
    }

    internal static float[] Mono(ReadOnlySpan<byte> bytes, WaveFormat format)
    {
        int width = format.BitsPerSample / 8, channels = format.Channels, frames = bytes.Length / (width * channels);
        bool real = format.Encoding == WaveFormatEncoding.IeeeFloat || format is WaveFormatExtensible x && x.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71");
        var mono = new float[frames];
        for (int f = 0; f < frames; f++)
        {
            float sum = 0;
            for (int c = 0; c < channels; c++)
            {
                var at = bytes.Slice((f * channels + c) * width, width);
                sum += width switch
                {
                    4 when real => BitConverter.ToSingle(at), 4 => BitConverter.ToInt32(at) / 2147483648f,
                    3 => ((at[0] << 8 | at[1] << 16 | at[2] << 24) >> 8) / 8388608f, _ => BitConverter.ToInt16(at) / 32768f,
                };
            }
            mono[f] = Math.Clamp(sum / channels, -1, 1);
        }
        return mono;
    }

    private void Stopped(object from)
    {
        bool unexpected;
        lock (gate) unexpected = ReferenceEquals(from, current);
        if (unexpected) Failed?.Invoke("The microphone was disconnected.");
    }

    public void Stop()
    {
        lock (gate) { current = null; Close(); }
    }

    private void Close()
    {
        var (a, b) = (recorder, simple);
        (recorder, simple, rate) = (null, null, null);
        if (a is null && b is null) return;
        // Closing a device can block for a moment, and this may run on the interface thread.
        Task.Run(() =>
        {
            try { a?.StopRecording(); a?.Dispose(); } catch (Exception) { }
            try { b?.StopRecording(); b?.Dispose(); } catch (Exception) { }
        });
    }

    public void Dispose() => Stop();
}

/// <summary>Speaks with the voices installed in Windows. Nothing is sent online.</summary>
internal sealed class Speaker(Func<Settings> settings, EchoGate echo, Func<double> clock) : IVoice
{
    private CancellationTokenSource? current;
    private int speaking;

    public bool Speaking => Volatile.Read(ref speaking) > 0;

    public static IReadOnlyList<string> Voices()
    {
        try { return SpeechSynthesizer.AllVoices.Select(v => v.DisplayName).Distinct().ToList(); }
        catch (Exception) { return []; }
    }

    public async Task SpeakAsync(string text, CancellationToken stop)
    {
        text = text.DisplaySafe().Trim();
        if (text.Length == 0) return;
        Stop();
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(stop);
        current = ended;
        try
        {
            using var synthesizer = new SpeechSynthesizer();
            var s = settings();
            if (SpeechSynthesizer.AllVoices.FirstOrDefault(v => v.DisplayName == s.Voice) is { } voice) synthesizer.Voice = voice;
            synthesizer.Options.SpeakingRate = Math.Clamp(s.VoiceRate, 0.5, 3);
            using var spoken = await synthesizer.SynthesizeTextToStreamAsync(text).AsTask(ended.Token);
            var bytes = new MemoryStream();
            await spoken.AsStreamForRead().CopyToAsync(bytes, ended.Token);
            bytes.Position = 0;
            using var reader = new WaveFileReader(bytes);
            using var output = new WaveOut { BufferMilliseconds = 60 };
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            output.PlaybackStopped += (_, _) => finished.TrySetResult();
            output.Init(reader);
            Interlocked.Increment(ref speaking);
            echo.Began(clock());
            try
            {
                output.Play();
                using var _ = ended.Token.Register(() => finished.TrySetCanceled());
                await finished.Task;
            }
            finally
            {
                output.Stop();
                Interlocked.Decrement(ref speaking);
                echo.Ended(clock());
            }
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
        finally { if (current == ended) current = null; }
    }

    public void Stop() { try { current?.Cancel(); } catch (ObjectDisposedException) { } }
}
