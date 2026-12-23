namespace Porcelain.Core;

/// <summary>
/// Remembers when the app itself was speaking. Sound heard then, or just after, may be the app's own voice from
/// the speakers, so only "stop" and "cancel" are taken from it.
/// </summary>
public sealed class EchoGate
{
    public const double Tail = 0.55, Lookback = 0.256;
    private readonly List<(double Start, double End)> spoken = [];
    private double? started;

    public void Began(double now) => started ??= now;
    public void Ended(double now)
    {
        if (started is not { } start) return;
        started = null;
        spoken.Add((start, now));
        if (spoken.Count > 8) spoken.RemoveAt(0);
    }

    public bool Covers(double began, double ended) =>
        started is { } start && ended > start - Lookback || spoken.Any(s => began < s.End + Tail && ended > s.Start - Lookback);

    public static bool Passes(string words) => Grammar.Stop(words) || Grammar.Cancel(words);
}
