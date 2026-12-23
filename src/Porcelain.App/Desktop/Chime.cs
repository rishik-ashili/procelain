using System.IO;
using System.Media;

namespace Porcelain.App;

/// <summary>Two short tones, like a cup being touched: rising when listening starts, falling when it ends.</summary>
internal static class Chime
{
    private static readonly SoundPlayer start = Tone(880, 1175), end = Tone(1175, 784);

    public static void Start() => Play(start);
    public static void End() => Play(end);
    private static void Play(SoundPlayer sound) { try { sound.Play(); } catch (Exception e) when (e is InvalidOperationException or TimeoutException) { } }

    private static SoundPlayer Tone(double first, double second)
    {
        const int rate = 22050, length = rate * 13 / 100;
        var bytes = new MemoryStream();
        using (var w = new BinaryWriter(bytes, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            w.Write("RIFF"u8); w.Write(36 + length * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
            w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(length * 2);
            for (int i = 0; i < length; i++)
            {
                double t = i / (double)rate, half = length / 2.0 / rate, into = t < half ? t : t - half, tone = t < half ? first : second;
                w.Write((short)(Math.Sin(2 * Math.PI * tone * into) * Math.Min(1, into * 300) * Math.Exp(-into * 38) * 3600));
            }
        }
        bytes.Position = 0;
        return new SoundPlayer(bytes);
    }
}
