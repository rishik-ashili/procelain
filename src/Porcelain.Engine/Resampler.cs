namespace Porcelain.Engine;

/// <summary>
/// Changes the rate of a stream of sound to 16 kHz. Tones above half of that are removed first, or they would
/// fold back into the voice and blur sounds like "s" and "n".
/// </summary>
public sealed class Resampler
{
    private const int Lobes = 14, Steps = 256;
    private readonly double step, scale;
    private readonly int half;
    private readonly float[] kernel;
    private readonly List<float> held = [];
    private double position;

    public Resampler(int from)
    {
        step = from / (double)Transcriber.Rate;
        double cutoff = Math.Min(1, 1 / step) * 0.94;
        half = (int)Math.Ceiling(Lobes / cutoff);
        scale = cutoff;
        kernel = new float[half * Steps + 2];
        for (int i = 0; i < kernel.Length; i++)
        {
            double t = i / (double)Steps, x = t * cutoff * Math.PI, w = Math.Min(1, t / half);
            double window = 0.42 + 0.5 * Math.Cos(Math.PI * w) + 0.08 * Math.Cos(2 * Math.PI * w);
            kernel[i] = (float)((x == 0 ? 1 : Math.Sin(x) / x) * window);
        }
        // Silence before the start, so the first sample has something on its left.
        held.AddRange(new float[half]);
        position = half;
    }

    public float[] Feed(ReadOnlySpan<float> sound)
    {
        if (step == 1) return sound.ToArray();
        held.AddRange(sound);
        var result = new List<float>((int)(sound.Length / step) + 2);
        while (position + half < held.Count)
        {
            int first = (int)position - half + 1, last = (int)position + half;
            double sum = 0;
            for (int i = first; i <= last; i++)
            {
                double at = Math.Abs(i - position) * Steps;
                int k = (int)at;
                if (k + 1 < kernel.Length) sum += held[i] * (kernel[k] + (kernel[k + 1] - kernel[k]) * (at - k));
            }
            result.Add((float)(sum * scale));
            position += step;
        }
        int used = Math.Max(0, (int)position - half);
        held.RemoveRange(0, used);
        position -= used;
        return [.. result];
    }
}
