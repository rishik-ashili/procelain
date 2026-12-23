using System.Runtime.InteropServices;
using Porcelain.Core;

namespace Porcelain.App;

/// <summary>Sends keys, text, clicks and scrolling to the window in front.</summary>
internal static class Send
{
    private const uint Up = 2, Unicode = 4, Extended = 1;

    private static Native.Input Key(int vk, bool up)
    {
        bool extended = vk is 0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28 or 0x2D or 0x2E or 0x5B or 0x5D or (>= 0xAD and <= 0xB7);
        return new()
        {
            Type = 1,
            Data = { Key = new() { Vk = (ushort)vk, Scan = (ushort)Native.MapVirtualKeyW((uint)vk, 0), Flags = (up ? Up : 0) | (extended ? Extended : 0), Extra = Native.Signature } },
        };
    }

    private static void Post(List<Native.Input> inputs)
    {
        if (inputs.Count == 0) return;
        uint sent = Native.SendInput((uint)inputs.Count, [.. inputs], Marshal.SizeOf<Native.Input>());
        if (sent != inputs.Count) throw new VoiceIssue("Windows blocked the input. The window may belong to an administrator program.");
    }

    public static void Press(KeyChord chord)
    {
        var held = new List<int>();
        if (chord.Modifiers.HasFlag(Modifiers.Control)) held.Add(0x11);
        if (chord.Modifiers.HasFlag(Modifiers.Alt)) held.Add(0x12);
        if (chord.Modifiers.HasFlag(Modifiers.Shift)) held.Add(0x10);
        if (chord.Modifiers.HasFlag(Modifiers.Windows)) held.Add(0x5B);
        var inputs = held.Select(k => Key(k, false)).ToList();
        if (chord.Code != 0) { inputs.Add(Key(chord.Code, false)); inputs.Add(Key(chord.Code, true)); }
        held.Reverse();
        inputs.AddRange(held.Select(k => Key(k, true)));
        Post(inputs);
    }

    public static void Tap(int vk) => Post([Key(vk, false), Key(vk, true)]);

    /// <summary>Types characters directly, whatever the keyboard layout. A line break would press Enter, so it is not accepted here.</summary>
    public static void Characters(string text)
    {
        if (text.Contains('\n') || text.Contains('\r')) throw new ArgumentException("Line breaks are pasted, not typed.");
        var inputs = new List<Native.Input>(text.Length * 2);
        foreach (char c in text)
            foreach (uint flags in (uint[])[Unicode, Unicode | Up])
                inputs.Add(new() { Type = 1, Data = { Key = new() { Scan = c, Flags = flags, Extra = Native.Signature } } });
        foreach (var part in inputs.Chunk(200)) Post([.. part]);
    }

    /// <summary>Waits until the person lets go of modifier keys, which would change the meaning of anything sent.</summary>
    public static async Task ReleasedAsync(CancellationToken stop)
    {
        for (int i = 0; i < 60; i++)
        {
            if (!((int[])[0x10, 0x11, 0x12, 0x5B, 0x5C]).Any(k => (Native.GetAsyncKeyState(k) & 0x8000) != 0)) return;
            await Task.Delay(25, stop);
        }
        throw new VoiceIssue("A Ctrl, Alt, Shift or Windows key is still held down.");
    }

    private static Native.Input Mouse(uint flags, uint data = 0) => new() { Data = { Mouse = new() { Flags = flags, Data = data, Extra = Native.Signature } } };

    public static async Task ClickAsync(double x, double y, ClickKind kind, CancellationToken stop)
    {
        Native.GetCursorPos(out var before);
        Native.SetCursorPos((int)x, (int)y);
        await Task.Delay(30, stop);
        (uint down, uint up) = kind == ClickKind.RightClick ? (8u, 16u) : (2u, 4u);
        Post([Mouse(down), Mouse(up)]);
        if (kind == ClickKind.DoubleClick) { await Task.Delay(60, stop); Post([Mouse(down), Mouse(up)]); }
        await Task.Delay(60, CancellationToken.None);
        // A context menu follows the pointer, so leave it there.
        if (kind != ClickKind.RightClick) Native.SetCursorPos(before.X, before.Y);
    }

    public static async Task WheelAsync(Box window, Direction direction, int notches, CancellationToken stop)
    {
        Native.GetCursorPos(out var before);
        bool inside = window.Contains(before.X, before.Y);
        if (!inside) { var (x, y) = window.Center; Native.SetCursorPos((int)x, (int)y); await Task.Delay(20, stop); }
        bool sideways = direction is Direction.Left or Direction.Right;
        int step = direction is Direction.Up or Direction.Right ? 120 : -120;
        for (int i = 0; i < notches; i++)
        {
            stop.ThrowIfCancellationRequested();
            Post([Mouse(sideways ? 0x1000u : 0x800u, unchecked((uint)step))]);
            await Task.Delay(notches > 20 ? 6 : 18, stop);
        }
        if (!inside) Native.SetCursorPos(before.X, before.Y);
    }
}

internal enum HotKey { CommandBox, Escape, FinishLocked }

/// <summary>
/// Watches the keyboard and mouse for the voice shortcut and for the person taking over. It runs on its own
/// thread and answers at once, because Windows removes a hook that is slow. Nothing typed is stored.
/// </summary>
internal sealed class InputWatcher : IDisposable
{
    private readonly Native.HookProc keyProc, mouseProc;
    private readonly Thread thread;
    private readonly SynchronizationContext home;
    private readonly VoiceGesture gesture = new();
    private readonly Timer hold;
    private readonly Lock gate = new();
    private uint threadId;
    private bool control, alt, windows, rightControl;
    private Gesture kind;
    private static readonly double Frequency = System.Diagnostics.Stopwatch.Frequency;

    public volatile HoldKeys Keys = HoldKeys.ControlAlt;
    /// <summary>When true, Escape goes to this app only.</summary>
    public volatile bool WantsEscape;
    /// <summary>True while a locked dictation runs. The voice keys then finish it and start nothing.</summary>
    public volatile bool Locked;
    public event Action<GestureEvent, Gesture>? Voice;
    public event Action<HotKey>? Pressed;
    /// <summary>A real key or click that is not part of the shortcut. Raised often, so handlers must be quick.</summary>
    public event Action? PersonActed;

    public InputWatcher()
    {
        home = SynchronizationContext.Current ?? new();
        (keyProc, mouseProc) = (OnKey, OnMouse);
        hold = new Timer(_ => Fire());
        thread = new Thread(Run) { IsBackground = true, Name = "Input watcher", Priority = ThreadPriority.Highest };
        thread.Start();
    }

    private static double Now => System.Diagnostics.Stopwatch.GetTimestamp() / Frequency;

    private void Run()
    {
        threadId = Native.GetCurrentThreadId();
        nint module = Native.GetModuleHandleW(null);
        nint keys = Native.SetWindowsHookExW(13, keyProc, module, 0), mouse = Native.SetWindowsHookExW(14, mouseProc, module, 0);
        while (Native.GetMessageW(out _, 0, 0, 0) > 0) { }
        if (keys != 0) Native.UnhookWindowsHookEx(keys);
        if (mouse != 0) Native.UnhookWindowsHookEx(mouse);
    }

    private void Raise(GestureEvent? e) { if (e is { } happened) { var k = kind; home.Post(_ => Voice?.Invoke(happened, k), null); } }

    private void Fire() { lock (gate) Raise(gesture.Fire(Now)); }

    private bool Held => Keys switch
    {
        HoldKeys.ControlAlt => control && alt, HoldKeys.ControlWindows => control && windows, _ => rightControl,
    };

    private nint OnKey(int code, nint w, nint l)
    {
        if (code < 0) return Native.CallNextHookEx(0, code, w, l);
        var key = Marshal.PtrToStructure<Native.KeyboardHook>(l);
        if (key.Extra == Native.Signature) return Native.CallNextHookEx(0, code, w, l);
        bool down = w is 0x100 or 0x104;
        lock (gate) { if (Handle(key, down)) return 1; }
        return Native.CallNextHookEx(0, code, w, l);
    }

    private bool Handle(Native.KeyboardHook key, bool down)
    {
        int vk = (int)key.Vk;
        // AltGr arrives as a left Ctrl with this scan code followed by a right Alt. It types letters, so it is no shortcut.
        if (vk == 0xA2 && key.Scan == 0x21D) return false;
        bool before = Held, repeat = false, part = true;
        switch (vk)
        {
            case 0xA2 or 0x11: repeat = control == down; control = down; break;
            case 0xA3: repeat = (rightControl || control) == down; rightControl = down; if (Keys != HoldKeys.RightControl) control = down; break;
            case 0xA4 or 0x12: repeat = alt == down; alt = down; break;
            case 0x5B or 0x5C: repeat = windows == down; windows = down; break;
            default: part = false; break;
        }
        bool belongs = part && (vk, Keys) switch
        {
            (0xA3, _) => true, (0xA2 or 0x11, HoldKeys.ControlAlt or HoldKeys.ControlWindows) => true,
            (0xA4 or 0x12, HoldKeys.ControlAlt) => true, (0x5B or 0x5C, HoldKeys.ControlWindows) => true, _ => false,
        };
        if (belongs)
        {
            if (repeat) return false;
            if (!before && Held)
            {
                if (Locked) { home.Post(_ => Pressed?.Invoke(HotKey.FinishLocked), null); return false; }
                kind = Gesture.Hold;
                gesture.Press(Now);
                hold.Change(TimeSpan.FromSeconds(VoiceGesture.HoldDelay + 0.01), Timeout.InfiniteTimeSpan);
            }
            else if (before && !Held)
            {
                hold.Change(Timeout.Infinite, Timeout.Infinite);
                var e = gesture.Release(Now);
                if (e == GestureEvent.HandsFree) kind = Gesture.DoubleTap;
                Raise(e);
            }
            return false;
        }

        if (vk == 0x1B)
        {
            if (!down) return WantsEscape;
            hold.Change(Timeout.Infinite, Timeout.Infinite);
            Raise(gesture.Invalidate());
            home.Post(_ => Pressed?.Invoke(HotKey.Escape), null);
            return WantsEscape;
        }
        if (Held && down && Keys != HoldKeys.RightControl)
        {
            // The voice keys with C, D or K. The recording may have begun already, and then only its meaning changes.
            if (vk == 'K')
            {
                hold.Change(Timeout.Infinite, Timeout.Infinite);
                Raise(gesture.Invalidate());
                home.Post(_ => Pressed?.Invoke(HotKey.CommandBox), null);
                return true;
            }
            if (vk is 'C' or 'D' && gesture.Down)
            {
                kind = vk == 'C' ? Gesture.ExplicitCommand : Gesture.LockDictation;
                Raise(gesture.Fire(Now + 1));
                return true;
            }
        }
        if (vk is 'C' or 'D' or 'K' && Held && !down && gesture.Down) return true;
        if (!down) return false;
        hold.Change(Timeout.Infinite, Timeout.Infinite);
        Raise(gesture.Invalidate());
        PersonActed?.Invoke();
        return false;
    }

    private nint OnMouse(int code, nint w, nint l)
    {
        if (code >= 0 && w is 0x201 or 0x204 or 0x207)
        {
            var mouse = Marshal.PtrToStructure<Native.MouseHook>(l);
            if (mouse.Extra != Native.Signature)
            {
                lock (gate)
                {
                    hold.Change(Timeout.Infinite, Timeout.Infinite);
                    Raise(gesture.Invalidate());
                }
                // A click on this app's own card is not the person taking over.
                if (Native.ProcessOf(Native.WindowFromPoint(mouse.At)) != Environment.ProcessId) PersonActed?.Invoke();
            }
        }
        return Native.CallNextHookEx(0, code, w, l);
    }

    public void Dispose()
    {
        Native.PostThreadMessageW(threadId, Native.WmQuit, 0, 0);
        thread.Join(500);
        hold.Dispose();
    }
}
