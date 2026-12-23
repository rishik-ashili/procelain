namespace Porcelain.Core;

public enum ClickKind { Click, DoubleClick, RightClick, Point }
public enum Direction { Up, Down, Left, Right }
public enum ScrollSize { Little, Normal, Lot, End }
public enum WindowCommand
{
    Minimize, Maximize, Restore, Close, SnapLeft, SnapRight, FullScreen, ExitFullScreen,
    ShowDesktop, TaskView, NextDesktop, PreviousDesktop, NewDesktop, SwitchWindow,
}
public enum MediaCommand { Play, Pause, Next, Previous, VolumeUp, VolumeDown, Mute, Unmute }
public enum ReadTarget { Overview, Page, Selection, Field, Clipboard }
public enum Fact { Time, Date, Battery, Help }

/// <summary>
/// The complete set of things the app can do to the PC. There is deliberately no "run a command",
/// "run a script" or "send a message" member, so neither a planner nor another program can ask for one.
/// </summary>
public abstract record DesktopAction
{
    public sealed record Open(string Name, bool FullScreen = false) : DesktopAction;
    public sealed record Quit(string Name) : DesktopAction;
    public sealed record Click(TargetChoice Target, ClickKind Kind = ClickKind.Click) : DesktopAction;
    public sealed record Scroll(Direction Direction, ScrollSize Size = ScrollSize.Normal) : DesktopAction;
    public sealed record Key(KeyChord Chord) : DesktopAction;
    public sealed record Insert(string Text) : DesktopAction;
    public sealed record Window(WindowCommand Command) : DesktopAction;
    public sealed record Media(MediaCommand Command, int Count = 1) : DesktopAction;
    public sealed record Lock : DesktopAction;
    public sealed record Read(ReadTarget Target) : DesktopAction;
    public sealed record Visit(string Url) : DesktopAction;
    public sealed record Search(string Query, string Site = "") : DesktopAction;
    public sealed record Numbers(bool Show) : DesktopAction;
    public sealed record Grid(bool Show) : DesktopAction;

    public string Summary => this switch
    {
        Open o => $"Open {o.Name}" + (o.FullScreen ? " in full screen" : ""),
        Quit q => $"Quit {q.Name}",
        Click c => c.Kind switch
        {
            ClickKind.DoubleClick => $"Double-click {c.Target.Description}",
            ClickKind.RightClick => $"Right-click {c.Target.Description}",
            ClickKind.Point => $"Show {c.Target.Description}",
            _ => $"Click {c.Target.Description}",
        },
        Scroll s => $"Scroll {s.Direction.ToString().ToLowerInvariant()}",
        Key k => $"Press {k.Chord.Display}",
        Insert i => $"Type “{i.Text.Abbreviated(60)}”",
        Window w => w.Command switch
        {
            WindowCommand.SnapLeft => "Snap window left",
            WindowCommand.SnapRight => "Snap window right",
            WindowCommand.FullScreen => "Enter full screen",
            WindowCommand.ExitFullScreen => "Exit full screen",
            WindowCommand.ShowDesktop => "Show the desktop",
            WindowCommand.TaskView => "Open Task View",
            WindowCommand.NextDesktop => "Next desktop",
            WindowCommand.PreviousDesktop => "Previous desktop",
            WindowCommand.NewDesktop => "New desktop",
            WindowCommand.SwitchWindow => "Switch window",
            _ => $"{w.Command} window",
        },
        Media m => m.Command switch
        {
            MediaCommand.VolumeUp => "Volume up",
            MediaCommand.VolumeDown => "Volume down",
            _ => m.Command.ToString(),
        },
        Lock => "Lock the PC",
        Read r => r.Target switch
        {
            ReadTarget.Selection => "Read the selection",
            ReadTarget.Field => "Read this field",
            ReadTarget.Clipboard => "Read the clipboard",
            ReadTarget.Page => "Read this window",
            _ => "Describe the screen",
        },
        Visit v => $"Open {v.Url.Abbreviated(80)}",
        Search s => $"Search {(s.Site.Length > 0 ? s.Site : "the web")} for “{s.Query.Abbreviated(60)}”",
        Numbers n => n.Show ? "Show numbers" : "Hide numbers",
        Grid g => g.Show ? "Show the grid" : "Hide the grid",
        _ => "Do that",
    };
}

/// <summary>What a request turns into, whether it was parsed here or planned by a model.</summary>
public abstract record Step
{
    public sealed record Act(DesktopAction Action) : Step;
    public sealed record Say(string Text) : Step;
    public sealed record Ask(string Question) : Step;
    public sealed record Tell(Fact Fact) : Step;
    public sealed record Wait : Step;
    /// <summary>Asks for a picture of the window with the next question to the model.</summary>
    public sealed record Look : Step;
}

/// <summary>Which control a click is about: a name, a place in a list, a number or grid cell on screen, or the pointer.</summary>
public sealed record TargetChoice
{
    public string Label { get; init; } = "";
    /// <summary>One-based place among controls of the same name. -1 is the last.</summary>
    public int? Index { get; init; }
    public bool Pointer { get; init; }
    /// <summary>A number drawn on screen by "show numbers".</summary>
    public int? Number { get; init; }
    /// <summary>A control id from the latest snapshot. Only a planner uses this, and the label is checked against it.</summary>
    public int? ControlId { get; init; }
    public IReadOnlyList<int>? Grid { get; init; }

    public string Description =>
        Pointer ? "the spot under the pointer"
        : Grid is { Count: > 0 } g ? "grid " + string.Join(' ', g)
        : Index is { } i ? (i == -1 ? "the last " : $"the {Grammar.OrdinalWord(i)} ") + $"“{Label}”"
        : Label.Length > 0 ? $"“{Label}”"
        : $"number {Number}";

    public bool Equals(TargetChoice? other) => other is not null && Label == other.Label && Index == other.Index
        && Pointer == other.Pointer && Number == other.Number && ControlId == other.ControlId && (Grid ?? []).SequenceEqual(other.Grid ?? []);
    public override int GetHashCode() => HashCode.Combine(Label, Index, Pointer, Number, ControlId, Grid?.Count ?? 0);

    public static TargetChoice Parse(string phrase)
    {
        string name = phrase.Utterance().Trim('"', '“', '”', '\'').Sub(@"^(?:the|an?)\s+", "");
        string s = name.Folded();
        if (s is "that" or "it" or "here" or "there" or "this" or "under the pointer" or "under the cursor" or "under the mouse"
            or "mouse" or "pointer") return new() { Pointer = true };
        if (s.Find(@"^(?:grid|square|cell) (.+)$") is { } grid)
        {
            var cells = grid.Groups[1].Value.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Select(Grammar.Number).ToList();
            if (cells.Count is >= 1 and <= 4 && cells.All(n => n is >= 1 and <= 9)) return new() { Grid = cells.Select(n => n!.Value).ToList() };
        }
        if (s.Find(@"^(?:number )?([a-z0-9 -]+)$") is { } number && Grammar.Number(number.Groups[1].Value) is { } n and >= 1
            && !Grammar.IsOrdinal(number.Groups[1].Value)) return new() { Number = n };
        if (name.Find(@"^(first|second|third|fourth|fifth|sixth|seventh|eighth|ninth|tenth|last) (.+)$") is { } ordinal)
            return new() { Label = ordinal.Groups[2].Value.Trim(), Index = Grammar.Number(ordinal.Groups[1].Value) };
        return new() { Label = name.Sub(@"^button (?:named|called|labell?ed) ", "").Trim('"', '“', '”') };
    }

    /// <summary>The centre of a cell in a three by three grid, optionally refined by further cells.</summary>
    public static (double X, double Y)? Center(IReadOnlyList<int> grid, double x, double y, double width, double height)
    {
        if (grid.Count == 0 || width <= 0 || height <= 0) return null;
        foreach (int n in grid)
        {
            if (n is < 1 or > 9) return null;
            width /= 3;
            height /= 3;
            x += (n - 1) % 3 * width;
            y += (n - 1) / 3 * height;
        }
        return (x + width / 2, y + height / 2);
    }
}
