namespace Porcelain.Core;

public enum GestureEvent { Begin, End, Abandon, HandsFree }

/// <summary>
/// Reads the voice shortcut: hold to talk, or tap twice for hands-free. Any other key or click in between
/// means the person was using a normal shortcut, and cancels it. Ported from Ceramic's VoiceKeys.swift (MIT).
/// Times are in seconds from any steady clock.
/// </summary>
public sealed class VoiceGesture
{
    public const double HoldDelay = 0.17;
    public const double DoubleInterval = 0.43;
    private double? started, firstTap;
    public bool Holding { get; private set; }
    public bool Down => started is not null;

    public void Press(double at)
    {
        if (started is not null) return;
        started = at;
        if (firstTap is { } tap && at - tap > DoubleInterval) firstTap = null;
    }

    public GestureEvent? Fire(double at)
    {
        if (started is not { } start || at - start < HoldDelay || Holding) return null;
        Holding = true;
        firstTap = null;
        return GestureEvent.Begin;
    }

    public GestureEvent? Release(double at)
    {
        if (started is not { } start) return null;
        started = null;
        if (Holding) { Holding = false; return GestureEvent.End; }
        if (at < start || at - start >= HoldDelay + 0.035) { firstTap = null; return null; }
        if (firstTap is { } previous && start - previous is >= 0 and <= DoubleInterval) { firstTap = null; return GestureEvent.HandsFree; }
        firstTap = at;
        return null;
    }

    public GestureEvent? Invalidate()
    {
        bool active = Holding;
        started = firstTap = null;
        Holding = false;
        return active ? GestureEvent.Abandon : null;
    }
}

/// <summary>One Escape cancels. A second within a second stops everything.</summary>
public sealed class EscapeGesture
{
    private double? last;
    public bool Press(double at)
    {
        bool emergency = last is { } l && at - l is >= 0 and <= 1;
        last = emergency ? null : at;
        return emergency;
    }
}
