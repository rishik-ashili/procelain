using Porcelain.Engine;

namespace Porcelain.Tests;

public class SoundTests
{
    private static float[] Tone(double hertz, int rate, double seconds) =>
        Enumerable.Range(0, (int)(rate * seconds)).Select(i => (float)Math.Sin(2 * Math.PI * hertz * i / rate)).ToArray();
    private static double Loudness(float[] sound) => Math.Sqrt(sound.Skip(800).SkipLast(100).Average(v => (double)v * v)) * Math.Sqrt(2);

    [Theory]
    [InlineData(48000), InlineData(44100), InlineData(96000), InlineData(8000)]
    public void Voice_tones_keep_their_loudness_and_length(int rate)
    {
        var result = new Resampler(rate).Feed(Tone(1000, rate, 1));
        Assert.InRange(result.Length, 15900, 16001);
        Assert.InRange(Loudness(result), 0.99, 1.01);
    }

    [Theory]
    [InlineData(10000), InlineData(12000), InlineData(15000)]
    public void Tones_too_high_for_the_new_rate_disappear(double hertz) =>
        Assert.InRange(Loudness(new Resampler(48000).Feed(Tone(hertz, 48000, 1))), 0, 0.002);

    [Fact]
    public void Small_pieces_give_the_same_sound_as_one_large_one()
    {
        float[] sound = Tone(700, 44100, 0.6);
        var whole = new Resampler(44100).Feed(sound);
        var pieces = new Resampler(44100);
        var joined = sound.Chunk(441).SelectMany(c => pieces.Feed(c)).ToArray();
        Assert.Equal(whole.Length, joined.Length);
        Assert.All(whole.Zip(joined), p => Assert.Equal(p.First, p.Second, 4));
    }

    [Fact]
    public void Sound_at_the_right_rate_is_left_alone() => Assert.Equal(new[] { 0.1f, -0.5f }, new Resampler(16000).Feed([0.1f, -0.5f]));
}
