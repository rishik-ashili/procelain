using System.Runtime.InteropServices;
using Interop.UIAutomationClient;
using NAudio.CoreAudioApi;
using Porcelain.Core;
using Porcelain.Engine;
using Windows.Media.Control;

namespace Porcelain.App;

/// <summary>Drawings over the screen. They take no clicks and never appear in pictures the app takes.</summary>
internal interface IOverlay
{
    void Marks(IReadOnlyList<(int Number, Box Bounds)> marks);
    void Grid(Box area);
    void Highlight(Box? spot);
    void Hide();
}

/// <summary>Carries out actions on Windows. Preparing an action finds and checks its target, and changes nothing.</summary>
internal sealed class WindowsDesktop(Accessibility ui, Programs programs, Writer writer, IOverlay overlay, Func<Pointer?> pointer) : IDesktop
{
    private sealed record Mark(ControlInfo Control, IUIAutomationElement? Element, nint Window);

    private WindowRead? latest;
    private IReadOnlyDictionary<int, Mark> marks = new Dictionary<int, Mark>();
    private Box? grid;

    public bool NumbersVisible => marks.Count > 0;
    public bool KnowsApp(string name) => programs.Find(name) is AppMatch.Found;
    public void Highlight(Box? spot) => overlay.Highlight(spot);
    public void HideOverlays() { marks = new Dictionary<int, Mark>(); grid = null; overlay.Hide(); }

    public void ShowChoices(IReadOnlyList<ControlInfo> choices)
    {
        // The choices were stored when the click was prepared. They are numbered in the order given.
        overlay.Marks(choices.Select((c, i) => (i + 1, c.Bounds)).ToList());
    }

    // MARK: Looking

    public Task<ScreenSnapshot> ObserveAsync(bool readText, CancellationToken stop) => Task.Run(async () =>
    {
        nint window = Front.Window;
        if (window == 0) return new ScreenSnapshot { Title = "The desktop. No window is open." };
        var read = ui.ReadWindow(window, readText, stop);
        latest = read;
        var screen = read.Screen;
        if (!readText || screen.Restricted || screen.Text.Trim().Length > 40 || screen.Controls.Count(c => c.Name.Length > 0) > 12) return screen;
        // Games, remote desktops and some older programs draw everything themselves, so read the picture instead.
        string words = string.Join('\n', (await Picture.WordsAsync(screen.Window, stop)).Select(l => string.Join(' ', l.Select(w => w.Word))));
        return words.Length > screen.Text.Length ? screen with { Text = words, FromPicture = true } : screen;
    }, stop);

    public Task<byte[]?> PictureAsync(CancellationToken stop) => Task.Run(() =>
    {
        nint window = Front.Window;
        return window == 0 || Programs.Private(Programs.Name(window)) ? null : Picture.Take(Native.Bounds(window), 1024).Png;
    }, stop);

    // MARK: Preparing

    public Task<Proposal> PrepareAsync(DesktopAction action, Settings settings, CancellationToken stop) => Task.Run(async () =>
    {
        switch (action)
        {
            case DesktopAction.Open open: return Open(open, settings);
            case DesktopAction.Quit quit: return Quit(quit, settings);
            case DesktopAction.Click click: return await ClickAsync(click, settings, stop);
            case DesktopAction.Read read: return Read(read);
            case DesktopAction.Numbers numbers: return Numbers(numbers.Show, settings);
            case DesktopAction.Grid lines: return Lines(lines.Show);
            case DesktopAction.Insert insert: return Insert(insert.Text, settings);
            case DesktopAction.Media media: return Does(_ => MediaAsync(media));
            case DesktopAction.Lock:
                return Does(_ => Native.LockWorkStation() ? Task.FromResult(new Outcome("Locking.")) : throw new VoiceIssue("Windows didn’t lock the screen."));
            case DesktopAction.Visit visit:
                Outside(settings);
                return Does(_ => { Programs.Browse(visit.Url); return Task.FromResult(new Outcome($"Opened {new Uri(visit.Url).Host}.")); });
            case DesktopAction.Search search:
                Outside(settings);
                return Does(_ => { Programs.Browse(Sites.SearchUrl(search.Query, search.Site, settings.SearchEngine)); return Task.FromResult(new Outcome($"Searching for “{search.Query.Abbreviated(60)}”.")); });
            case DesktopAction.Key key:
            {
                nint window = Front.Allowed(settings);
                return Does(async t =>
                {
                    await Send.ReleasedAsync(t);
                    await FrontAsync(window, t);
                    Send.Press(key.Chord);
                    await Task.Delay(120, t);
                    return new(action.Summary.Replace("Press ", "Pressed ") + ".");
                });
            }
            case DesktopAction.Scroll scroll:
            {
                nint window = Front.Allowed(settings);
                return Does(async t =>
                {
                    if (scroll.Size == ScrollSize.End && scroll.Direction is Direction.Up or Direction.Down && ui.ScrollToEnd(window, scroll.Direction)) return new("Scrolled.");
                    await Send.WheelAsync(Native.Bounds(window), scroll.Direction, scroll.Size switch { ScrollSize.Little => 2, ScrollSize.Lot => 12, ScrollSize.End => 100, _ => 5 }, t);
                    return new("Scrolled.");
                });
            }
            case DesktopAction.Window w: return WindowCommands(w.Command, settings);
            default: throw new VoiceIssue("I can’t do that on Windows.");
        }
    }, stop);

    private static Proposal Does(Func<CancellationToken, Task<Outcome>> perform, Review? review = null, Box? spot = null) =>
        new() { Review = review, Spot = spot, Perform = t => Task.Run(() => perform(t), t) };

    private static void Outside(Settings settings)
    {
        if (settings.OnlyApp.Length > 0) throw new VoiceIssue($"Settings limit me to {settings.OnlyApp}.");
    }

    /// <summary>Checks that the window that was in front when the action was prepared still is, or brings it back after a review.</summary>
    private static async Task FrontAsync(nint window, CancellationToken stop)
    {
        if (Native.GetForegroundWindow() == window) return;
        if (!await Programs.ActivateAsync(window, stop)) throw new VoiceIssue("The window is no longer in front, so I stopped.");
        await Task.Delay(120, stop);
    }

    private Proposal Open(DesktopAction.Open open, Settings settings)
    {
        switch (programs.Find(open.Name))
        {
            case AppMatch.Several several:
                throw new VoiceIssue($"Which one: {string.Join(", ", several.Names.SkipLast(1))} or {several.Names[^1]}? Say “open” and its full name.");
            case AppMatch.Found found:
                if (settings.OnlyApp.Length > 0 && !found.App.Name.ContainsWords(settings.OnlyApp)) Outside(settings);
                return Does(async t =>
                {
                    var window = programs.WindowOf(found.App);
                    if (window is null)
                    {
                        nint before = Native.GetForegroundWindow();
                        Programs.Start(found.App);
                        for (int i = 0; i < 50 && window is null; i++)
                        {
                            await Task.Delay(200, t);
                            window = programs.WindowOf(found.App);
                            // Some apps show a window under another name. A new window in front right after starting is that app.
                            if (window is null && i > 8 && Native.GetForegroundWindow() is var now && now != before && now != 0 && Native.ProcessOf(now) != Environment.ProcessId && Native.Title(now).Length > 0) window = now;
                        }
                        if (window is null) return new($"I started {found.App.Name}, but I don’t see its window yet.", false);
                        await Task.Delay(400, t);
                    }
                    if (!await Programs.ActivateAsync(window.Value, t)) return new($"{found.App.Name} is open, but Windows kept it in the background.", false);
                    if (open.FullScreen) return await FullScreenAsync(window.Value, true, t);
                    return new($"{found.App.Name} is open.");
                });
            default:
                if (Sites.Home(open.Name) is not { } site) throw new NotFoundIssue($"I can’t find an app called “{open.Name}”.");
                Outside(settings);
                return Does(_ => { Programs.Browse(site); return Task.FromResult(new Outcome($"Opened {Sites.Canonical(open.Name)}.")); });
        }
    }

    private Proposal Quit(DesktopAction.Quit quit, Settings settings)
    {
        var running = programs.Running();
        switch (AppNames.Match(quit.Name, running.Select(r => new AppEntry(r.Name, "")).DistinctBy(a => a.Name).ToList()))
        {
            case AppMatch.Several several: throw new VoiceIssue($"Which one: {string.Join(" or ", several.Names)}?");
            case AppMatch.None: throw new NotFoundIssue($"{quit.Name} isn’t open.");
            case AppMatch.Found found:
                if (settings.OnlyApp.Length > 0 && !found.App.Name.ContainsWords(settings.OnlyApp)) Outside(settings);
                var windows = running.Where(r => r.Name == found.App.Name).Select(r => r.Window).ToList();
                string what = windows.Count == 1 ? "Its window will close." : $"Its {windows.Count} windows will close.";
                return Does(async t =>
                {
                    foreach (nint w in windows) Native.PostMessageW(w, Native.WmClose, 0, 0);
                    for (int i = 0; i < 40; i++)
                    {
                        await Task.Delay(100, t);
                        if (!windows.Any(w => Native.IsWindow(w) && Native.IsWindowVisible(w))) return new($"{found.App.Name} is closed.");
                    }
                    return new($"{found.App.Name} is still open. It may be asking about unsaved work.", false);
                }, new(ReviewKind.Quit, $"Quit {found.App.Name}?", what + " It may ask you about unsaved work."));
        }
        throw new InvalidOperationException();
    }

    // MARK: Clicking

    private async Task<Proposal> ClickAsync(DesktopAction.Click click, Settings settings, CancellationToken stop)
    {
        var target = click.Target;
        // While only the grid is up, a plain "click five" can only mean its fifth square.
        if (target.Number is { } square && marks.Count == 0 && grid is not null)
            target = target with { Number = null, Grid = [.. square.ToString().Select(c => c - '0')] };
        if (target.Number is { } number)
        {
            if (!marks.TryGetValue(number, out var mark)) throw new VoiceIssue(marks.Count == 0 ? "No numbers are shown. Say “show numbers” first." : $"There is no number {number}.");
            return Hit(mark, click.Kind, settings);
        }
        if (target.Pointer || target.Grid is not null)
        {
            nint window = Front.Allowed(settings);
            Native.GetCursorPos(out var at);
            (double X, double Y) spot = (at.X, at.Y);
            if (target.Grid is { } cells)
            {
                var area = grid ?? Native.MonitorOf(window).Monitor;
                spot = TargetChoice.Center(cells, area.X, area.Y, area.Width, area.Height) ?? throw new VoiceIssue("Use the numbers one to nine for the grid.");
            }
            return Spot(spot, click.Kind, window);
        }

        nint front = Front.Allowed(settings);
        if (target.ControlId is { } id)
        {
            if (latest is null || latest.Window != front || !latest.Elements.TryGetValue(id, out var element)) throw new VoiceIssue("The window changed. Let me look again.");
            return Hit(new(latest.Screen.Controls.First(c => c.Id == id), element, front), click.Kind, settings);
        }

        var read = ui.ReadWindow(front, false, stop);
        var match = ControlLabel.Match(target.Label, read.Screen.Controls, target.Index);
        if (match is ControlMatch.None && ui.Reveal(front, target.Label))
        {
            await Task.Delay(350, stop);
            read = ui.ReadWindow(front, false, stop);
            match = ControlLabel.Match(target.Label, read.Screen.Controls, target.Index);
        }
        if (match is ControlMatch.None && Native.FindWindowW("Shell_TrayWnd", null) is not 0 and var taskbar)
        {
            var bar = ui.ReadWindow(taskbar, false, stop);
            if (ControlLabel.Match(target.Label, bar.Screen.Controls) is ControlMatch.Found { Exact: true } found) return Hit(new(found.Control, bar.Elements[found.Control.Id], taskbar), click.Kind, settings);
        }
        switch (match)
        {
            case ControlMatch.Found found: return Hit(new(found.Control, read.Elements[found.Control.Id], front), click.Kind, settings);
            case ControlMatch.Disabled disabled: throw new VoiceIssue($"“{disabled.Control.Name.Abbreviated(60)}” is there, but it’s switched off right now.");
            case ControlMatch.Several several: return Choose(several.Controls.Select(c => new Mark(c, read.Elements[c.Id], front)));
        }

        // The window did not name it, so look for the words in its picture.
        var seen = Picture.Find(await Picture.WordsAsync(read.Screen.Window, stop), target.Label);
        if (target.Index is { } n && seen.Count > 0) seen = n == -1 ? [seen[^1]] : n <= seen.Count ? [seen[n - 1]] : [];
        if (seen.Count == 1) return Hit(new(seen[0], null, front), click.Kind, settings);
        if (seen.Count > 1) return Choose(seen.Select(c => new Mark(c, null, front)));

        if (settings.UsePointingModel && pointer() is { } finder)
        {
            var area = read.Screen.Window;
            if (await finder.FindAsync(target.Label, Picture.Take(area, 1280).Png, stop) is { } place)
            {
                var guess = new ControlInfo(0, target.Label, "image", new(area.X + place.X * area.Width - 18, area.Y + place.Y * area.Height - 18, 36, 36));
                var proposal = Hit(new(guess, null, front), click.Kind, settings);
                return click.Kind == ClickKind.Point ? proposal
                    : proposal with { Review = new(ReviewKind.Click, $"Click here for “{target.Label.Abbreviated(60)}”?", "I found this by looking at the picture, so please check the marked spot first.") };
            }
        }
        throw new NotFoundIssue($"I can’t see “{target.Label.Abbreviated(60)}” in this window. Say “show numbers” to choose from what I can see.");
    }

    private Proposal Choose(IEnumerable<Mark> found)
    {
        var list = found.OrderBy(m => Math.Round(m.Control.Bounds.Y / 8)).ThenBy(m => m.Control.Bounds.X).Take(60).ToList();
        marks = list.Select((m, i) => (i + 1, m)).ToDictionary(p => p.Item1, p => p.m);
        return new() { Choices = list.Select(m => m.Control).ToList(), Perform = _ => throw new VoiceIssue("Choose one of the numbers first.") };
    }

    private Proposal Hit(Mark mark, ClickKind kind, Settings settings)
    {
        var (control, element, window) = mark;
        string name = control.Name.Length > 0 ? control.Name.Abbreviated(60) : "the " + control.Role;
        if (kind == ClickKind.Point)
            return Does(_ => { HideOverlays(); overlay.Highlight(control.Bounds); return Task.FromResult(new Outcome($"Here is {name}.")); }, spot: control.Bounds);
        Review? review = ControlLabel.NeedsReview(control) || element is null && ControlLabel.HighImpact(control.Name)
            ? new(ReviewKind.Click, $"Click “{name}”?", $"In {Programs.FriendlyName(Native.ImagePath(Native.ProcessOf(window)), Programs.Name(window))}: {Native.Title(window).Abbreviated(90)}") : null;
        return Does(async t =>
        {
            HideOverlays();
            await Send.ReleasedAsync(t);
            if (Native.Class(window) != "Shell_TrayWnd") { await FrontAsync(window, t); Front.Allowed(settings); }
            if (element is not null && !Accessibility.Unchanged(element, control)) throw new VoiceIssue($"The window changed before I could click “{name}”. Please say it again.");
            if (kind == ClickKind.Click && element is not null && Accessibility.Activate(element, control.Role)) { await Task.Delay(200, t); return new($"Clicked {name}."); }
            var (x, y) = control.Bounds.Center;
            if (element is not null && !ui.Reachable(element, x, y)) throw new VoiceIssue($"Something is covering “{name}”.");
            if (element is not null && control.Role is "edit" or "document") Accessibility.Focus(element!);
            await Send.ClickAsync(x, y, kind, t);
            await Task.Delay(200, t);
            return new((kind == ClickKind.DoubleClick ? "Double-clicked " : kind == ClickKind.RightClick ? "Right-clicked " : "Clicked ") + name + ".");
        }, review, control.Bounds);
    }

    /// <summary>A click at a place on the screen. What lies there still decides whether it needs approval.</summary>
    private Proposal Spot((double X, double Y) at, ClickKind kind, nint window)
    {
        var read = ui.ReadWindow(window, false, CancellationToken.None);
        var under = read.Screen.Controls.Where(c => c.Bounds.Contains(at.X, at.Y) && c.Name.Length > 0).MinBy(c => c.Bounds.Width * c.Bounds.Height);
        Review? review = under is not null && ControlLabel.NeedsReview(under) ? new(ReviewKind.Click, $"Click “{under.Name.Abbreviated(60)}”?") : null;
        var box = new Box(at.X - 16, at.Y - 16, 32, 32);
        return Does(async t =>
        {
            HideOverlays();
            await Send.ReleasedAsync(t);
            await FrontAsync(window, t);
            await Send.ClickAsync(at.X, at.Y, kind, t);
            return new("Clicked.");
        }, review, box);
    }

    private Proposal Numbers(bool show, Settings settings)
    {
        if (!show) return Does(_ => { HideOverlays(); return Task.FromResult(new Outcome("Numbers hidden.")); });
        nint window = Front.Allowed(settings);
        return Does(t =>
        {
            var read = ui.ReadWindow(window, false, t);
            var list = read.Screen.Controls.Where(c => c.Enabled && c.Role is not ("text" or "heading" or "group" or "document" or "image") && c.Bounds is { Width: < 1600, Height: < 900 })
                .GroupBy(c => ((int)c.Bounds.Center.X / 6, (int)c.Bounds.Center.Y / 6)).Select(g => g.First())
                .OrderBy(c => Math.Round(c.Bounds.Y / 12)).ThenBy(c => c.Bounds.X).Take(250).ToList();
            if (list.Count == 0) throw new VoiceIssue("This window doesn’t tell me about its controls. Say “show grid” and click by square instead.");
            HideOverlays();
            marks = list.Select((c, i) => (i + 1, new Mark(c, read.Elements[c.Id], window))).ToDictionary(p => p.Item1, p => p.Item2);
            overlay.Marks(marks.Select(m => (m.Key, m.Value.Control.Bounds)).ToList());
            return Task.FromResult(new Outcome("Say “click” and a number."));
        });
    }

    private Proposal Lines(bool show) => Does(_ =>
    {
        HideOverlays();
        if (!show) return Task.FromResult(new Outcome("Grid hidden."));
        var area = Native.MonitorOf(Front.Window).Monitor;
        grid = area;
        overlay.Grid(area);
        return Task.FromResult(new Outcome("Say “click” and a number. Add more numbers for a smaller square, like “click grid five nine”."));
    });

    // MARK: Text

    private Proposal Insert(string text, Settings settings)
    {
        Front.Allowed(settings);
        return Does(async t =>
        {
            var field = await writer.CaptureTextAsync(t);
            if (field.Kind == FieldKind.Protected) throw new VoiceIssue("I never type in password fields.");
            return await writer.WriteAsync(field, text, t) switch
            {
                WriteResult.Verified => new("Typed."),
                WriteResult.Unverified => new("I sent the text, but this app doesn’t show me whether it arrived.", false),
                WriteResult.Refused => throw new VoiceIssue("Typing in terminals is off. You can allow it in Settings."),
                WriteResult.Moved => throw new VoiceIssue("The text field changed, so I didn’t type."),
                _ => throw new VoiceIssue("Click a text field first."),
            };
        });
    }

    private Proposal Read(DesktopAction.Read read)
    {
        if (read.Target == ReadTarget.Clipboard)
            return Does(_ => Task.FromResult(writer.ClipboardText() is { Length: > 0 } copied ? new Outcome("Your clipboard") { ReadAloud = Aloud(copied) } : throw new VoiceIssue("There is no text on the clipboard.")));
        nint window = Front.Window;
        if (window == 0) return Does(_ => Task.FromResult(new Outcome("You’re on the desktop, and no window is open.") { ReadAloud = "You’re on the desktop, and no window is open." }));
        if (Programs.Private(Programs.Name(window))) throw new VoiceIssue("This is a protected window, so I don’t read it.");
        return Does(async t =>
        {
            if (read.Target is ReadTarget.Selection or ReadTarget.Field)
            {
                var element = ui.Focused();
                if (element is null || Accessibility.Kind(element, window) == FieldKind.Protected) throw new VoiceIssue("I can’t read that field.");
                string part = read.Target == ReadTarget.Selection ? ui.Selection(element) : ui.FieldText(element) ?? ClassicEdit.Text(Accessibility.KeyboardFocus(window)) ?? "";
                if (part.Trim().Length == 0) throw new VoiceIssue(read.Target == ReadTarget.Selection ? "I can’t find any selected text here. You can copy it and say “read my clipboard”." : "This field is empty.");
                return new(read.Target == ReadTarget.Selection ? "Your selection" : "This field") { ReadAloud = Aloud(part) };
            }
            var screen = await ObserveAsync(true, t);
            if (read.Target == ReadTarget.Overview) return new(screen.App.Length > 0 ? screen.App : "Your screen") { ReadAloud = screen.Describe() };
            string text = latest is { } known && known.Window == window && !screen.FromPicture ? ui.PageText(known) : screen.Text;
            string aloud = Aloud(text);
            return aloud.Length > 0 ? new(screen.Title.Abbreviated(80)) { ReadAloud = aloud } : throw new VoiceIssue("I can’t find any text to read in this window.");
        });
    }

    private static string Aloud(string text) =>
        string.Join('\n', text.DisplaySafe().Split('\n').Select(l => l.Trim()).Where(l => l.Length > 1 && l.Any(char.IsLetterOrDigit) && !ScreenText.Sensitive(l))).Abbreviated(20000);

    // MARK: Windows

    private static Proposal WindowCommands(WindowCommand command, Settings settings)
    {
        static Proposal Chord(Modifiers m, int code, string said) => Does(async t => { await Send.ReleasedAsync(t); Send.Press(new(m, code, "")); await Task.Delay(250, t); return new(said); });
        switch (command)
        {
            case WindowCommand.ShowDesktop: return Chord(Modifiers.Windows, 'D', "Showing the desktop.");
            case WindowCommand.TaskView: return Chord(Modifiers.Windows, 0x09, "Showing your windows.");
            case WindowCommand.NextDesktop: return Chord(Modifiers.Windows | Modifiers.Control, 0x27, "Next desktop.");
            case WindowCommand.PreviousDesktop: return Chord(Modifiers.Windows | Modifiers.Control, 0x25, "Previous desktop.");
            case WindowCommand.NewDesktop: return Chord(Modifiers.Windows | Modifiers.Control, 'D', "New desktop.");
            case WindowCommand.SwitchWindow:
                Outside(settings);
                return Does(async t =>
                {
                    nint now = Front.Window, next = Native.AppWindows().FirstOrDefault(w => w != now && !Native.IsIconic(w));
                    if (next == 0) throw new VoiceIssue("There is no other open window.");
                    return await Programs.ActivateAsync(next, t) ? new($"{Native.Title(next).Abbreviated(60)}.") : new("Windows kept that window in the background.", false);
                });
        }
        nint window = Front.Allowed(settings);
        string name = Native.Title(window).Abbreviated(60);
        async Task<Outcome> Show(int how, Func<bool> done, string said, CancellationToken stop)
        {
            Native.ShowWindow(window, how);
            // The window belongs to another program, which changes it when it gets round to it.
            for (int i = 0; i < 15; i++) { if (done()) return new(said); await Task.Delay(100, stop); }
            return new("I asked, but this window didn’t change.", false);
        }
        return command switch
        {
            WindowCommand.Minimize => Does(t => Show(6, () => Native.IsIconic(window), "Minimized.", t)),
            WindowCommand.Maximize => Does(t => Show(3, () => Native.IsZoomed(window), "Maximized.", t)),
            WindowCommand.Restore => Does(t => Show(9, () => !Native.IsIconic(window) && !Native.IsZoomed(window), "Restored.", t)),
            WindowCommand.Close => Does(async t =>
            {
                Native.PostMessageW(window, Native.WmClose, 0, 0);
                for (int i = 0; i < 20; i++) { await Task.Delay(100, t); if (!Native.IsWindow(window) || !Native.IsWindowVisible(window)) return new($"Closed {name}."); }
                return new("The window is still open. It may be asking about unsaved work.", false);
            }),
            WindowCommand.SnapLeft or WindowCommand.SnapRight => Does(_ =>
            {
                bool left = command == WindowCommand.SnapLeft;
                var work = Native.MonitorOf(window).Work;
                Native.ShowWindow(window, 9);
                // Windows draws an invisible border around a window. Allow for it, or a gap shows between two halves.
                Native.GetWindowRect(window, out var outer);
                var seen = Native.Bounds(window);
                double l = seen.X - outer.Left, r = outer.Right - seen.Right, b = outer.Bottom - seen.Bottom, half = work.Width / 2;
                Native.SetWindowPos(window, 0, (int)((left ? work.X : work.X + half) - l), (int)work.Y, (int)(half + l + r), (int)(work.Height + b), 0x14);
                return Task.FromResult(new Outcome(left ? "On the left." : "On the right."));
            }),
            WindowCommand.FullScreen => Does(t => FullScreenAsync(window, true, t)),
            WindowCommand.ExitFullScreen => Does(t => FullScreenAsync(window, false, t)),
            _ => throw new VoiceIssue("I can’t do that with this window."),
        };
    }

    private static async Task<Outcome> FullScreenAsync(nint window, bool on, CancellationToken stop)
    {
        bool Covers() => Native.Bounds(window).Contains(Native.MonitorOf(window).Monitor) && !Native.IsZoomed(window);
        if (Covers() == on) return new(on ? "It’s already full screen." : "It isn’t full screen.");
        await Send.ReleasedAsync(stop);
        Send.Press(new(Modifiers.None, 0x7A, "F11"));
        for (int i = 0; i < 12; i++) { await Task.Delay(100, stop); if (Covers() == on) return new(on ? "Full screen." : "Left full screen."); }
        return new("I pressed F11, but this app didn’t change.", false);
    }

    // MARK: Sound

    private static async Task<Outcome> MediaAsync(DesktopAction.Media media)
    {
        if (media.Command is MediaCommand.VolumeUp or MediaCommand.VolumeDown or MediaCommand.Mute or MediaCommand.Unmute)
        {
            try
            {
                using var all = new MMDeviceEnumerator();
                using var output = all.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                var volume = output.AudioEndpointVolume;
                if (media.Command is MediaCommand.Mute or MediaCommand.Unmute) { volume.Mute = media.Command == MediaCommand.Mute; return new(volume.Mute ? "Muted." : "Sound is on."); }
                float change = media.Count * 0.02f * (media.Command == MediaCommand.VolumeUp ? 1 : -1);
                volume.MasterVolumeLevelScalar = Math.Clamp(volume.MasterVolumeLevelScalar + change, 0, 1);
                if (change > 0) volume.Mute = false;
                return new($"Volume {Math.Round(volume.MasterVolumeLevelScalar * 100)} percent.");
            }
            catch (COMException) { throw new VoiceIssue("I can’t find a sound output."); }
        }
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            if (manager.GetCurrentSession() is { } session)
            {
                bool done = media.Command switch
                {
                    MediaCommand.Play => await session.TryPlayAsync(), MediaCommand.Pause => await session.TryPauseAsync(),
                    MediaCommand.Next => await session.TrySkipNextAsync(), _ => await session.TrySkipPreviousAsync(),
                };
                if (done) return new(media.Command switch { MediaCommand.Play => "Playing.", MediaCommand.Pause => "Paused.", MediaCommand.Next => "Next.", _ => "Previous." });
            }
            else if (media.Command == MediaCommand.Pause) throw new VoiceIssue("Nothing is playing.");
        }
        catch (Exception e) when (e is COMException or TypeLoadException or UnauthorizedAccessException) { }
        Send.Tap(media.Command switch { MediaCommand.Next => 0xB0, MediaCommand.Previous => 0xB1, _ => 0xB3 });
        return new("I pressed the media key.", false);
    }

    // MARK: Facts

    public string Tell(Fact fact)
    {
        switch (fact)
        {
            case Fact.Time: return $"It’s {DateTime.Now:t}.";
            case Fact.Date: return $"It’s {DateTime.Now:D}.";
            case Fact.Battery:
                var power = System.Windows.Forms.SystemInformation.PowerStatus;
                if (power.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery) || power.BatteryLifePercent > 1) return "This PC has no battery.";
                return $"The battery is at {power.BatteryLifePercent * 100:0} percent{(power.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online ? " and plugged in" : "")}.";
            default: return Help;
        }
    }

    public const string Help = """
        Apps: “open Word”, “switch to Chrome”, “quit Spotify”
        Pointing: “click Save”, “double-click Report”, “right-click that”, “show me where Settings is”
        Numbers: “show numbers”, then “click 12”, or “show grid”, then “click 5”
        Typing: “type hello and press enter”, “new paragraph”, “undo”, “select all”
        Reading: “what’s on my screen”, “read this page”, “read the selection”
        Windows: “maximize this window”, “snap it to the left”, “next desktop”, “show desktop”
        Moving: “scroll down”, “go back”, “new tab”, “scroll to the bottom”
        Web: “search for pasta recipes”, “search YouTube for jazz”, “go to bbc.com”
        Sound: “pause the music”, “turn it up”, “mute”
        Together: “open Notepad and type hello”
        Anytime: “stop”, “cancel”, or press Esc twice
        """;
}
