namespace Porcelain.Core;

[Flags]
public enum Modifiers { None = 0, Control = 1, Shift = 2, Alt = 4, Windows = 8 }

/// <summary>A key with modifiers. <see cref="Code"/> is a Windows virtual-key code.</summary>
public readonly record struct KeyChord(Modifiers Modifiers, int Code, string Display)
{
    private static readonly Dictionary<string, (Modifiers, int)> Commands = new()
    {
        ["new tab"] = (Modifiers.Control, 'T'), ["close tab"] = (Modifiers.Control, 'W'),
        ["reopen tab"] = (Modifiers.Control | Modifiers.Shift, 'T'),
        ["next tab"] = (Modifiers.Control, 0x09), ["previous tab"] = (Modifiers.Control | Modifiers.Shift, 0x09),
        ["new window"] = (Modifiers.Control, 'N'), ["find"] = (Modifiers.Control, 'F'),
        ["zoom in"] = (Modifiers.Control, 0xBB), ["zoom out"] = (Modifiers.Control, 0xBD), ["reset zoom"] = (Modifiers.Control, '0'),
        ["back"] = (Modifiers.Alt, 0x25), ["forward"] = (Modifiers.Alt, 0x27), ["refresh"] = (Modifiers.None, 0x74),
        ["address bar"] = (Modifiers.Alt, 'D'), ["top"] = (Modifiers.Control, 0x24), ["bottom"] = (Modifiers.Control, 0x23),
        ["copy"] = (Modifiers.Control, 'C'), ["cut"] = (Modifiers.Control, 'X'), ["paste"] = (Modifiers.Control, 'V'),
        ["undo"] = (Modifiers.Control, 'Z'), ["redo"] = (Modifiers.Control, 'Y'), ["select all"] = (Modifiers.Control, 'A'),
        ["save"] = (Modifiers.Control, 'S'), ["print"] = (Modifiers.Control, 'P'),
        ["bold"] = (Modifiers.Control, 'B'), ["italic"] = (Modifiers.Control, 'I'), ["underline"] = (Modifiers.Control, 'U'),
        ["start menu"] = (Modifiers.Windows, 0), ["notifications"] = (Modifiers.Windows, 'N'),
        ["quick settings"] = (Modifiers.Windows, 'A'), ["clipboard history"] = (Modifiers.Windows, 'V'),
        ["emoji"] = (Modifiers.Windows, 0xBE), ["screenshot"] = (Modifiers.Windows | Modifiers.Shift, 'S'),
    };

    private static readonly Dictionary<string, int> Named = new()
    {
        ["enter"] = 0x0D, ["return"] = 0x0D, ["tab"] = 0x09, ["escape"] = 0x1B, ["space"] = 0x20, ["space bar"] = 0x20,
        ["backspace"] = 0x08, ["delete"] = 0x2E, ["insert"] = 0x2D, ["home"] = 0x24, ["end"] = 0x23,
        ["page up"] = 0x21, ["page down"] = 0x22, ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28,
        ["left arrow"] = 0x25, ["up arrow"] = 0x26, ["right arrow"] = 0x27, ["down arrow"] = 0x28,
        ["plus"] = 0xBB, ["minus"] = 0xBD, ["comma"] = 0xBC, ["period"] = 0xBE, ["slash"] = 0xBF, ["menu"] = 0x5D,
    };

    public static IEnumerable<string> CommandNames => Commands.Keys;

    /// <summary>An editing or navigation command by name, such as "new tab".</summary>
    public static KeyChord? Command(string name) =>
        Commands.TryGetValue(name.Folded(), out var c) ? new(c.Item1, c.Item2, name.Folded()) : null;

    /// <summary>A key by its spoken or written name: "enter", "control shift t", "ctrl+s", "f5".</summary>
    public static KeyChord? Parse(string text)
    {
        string rest = text.Utterance().Folded().Sub(@"\s*\+\s*", " ").Sub(@"\bplus (?=\S)", "")
            .Sub(@"^the ", "").Sub(@"\b(?:key|button)$", "").Trim();
        var modifiers = Modifiers.None;
        while (rest.Find(@"^(control|ctrl|shift|alt|windows|win)(?: |$)(.*)$") is { } m)
        {
            modifiers |= m.Groups[1].Value switch
            {
                "control" or "ctrl" => Modifiers.Control,
                "shift" => Modifiers.Shift,
                "alt" => Modifiers.Alt,
                _ => Modifiers.Windows,
            };
            rest = m.Groups[2].Value;
        }
        int code;
        if (rest.Length == 0) { if (modifiers != Modifiers.Windows) return null; code = 0; }
        else if (Named.TryGetValue(rest, out int named)) code = named;
        else if (rest is "+") code = 0xBB;
        else if (rest is "-") code = 0xBD;
        else if (rest.Find(@"^f ?(\d{1,2})$") is { } f && int.Parse(f.Groups[1].Value) is >= 1 and <= 12 and var n) code = 0x6F + n;
        else if (rest.Length == 1 && char.IsAsciiLetterOrDigit(rest[0]) && modifiers != Modifiers.None) code = char.ToUpperInvariant(rest[0]);
        else return null;
        return new(modifiers, code, Describe(modifiers, code, rest));
    }

    private static string Describe(Modifiers m, int code, string name)
    {
        var parts = new List<string>();
        if (m.HasFlag(Modifiers.Control)) parts.Add("Ctrl");
        if (m.HasFlag(Modifiers.Alt)) parts.Add("Alt");
        if (m.HasFlag(Modifiers.Shift)) parts.Add("Shift");
        if (m.HasFlag(Modifiers.Windows)) parts.Add("Windows");
        if (code != 0) parts.Add(char.ToUpperInvariant(name[0]) + name[1..]);
        return string.Join('+', parts);
    }

    /// <summary>Keys that can send, submit, delete or close something. A planner needs approval for these.</summary>
    public bool Consequential => Code is 0x0D or 0x2E or 0x20 or 0x5D
        || (Code == 0x73 && Modifiers.HasFlag(Modifiers.Alt))
        || (Code is 'D' or 'W' or 'Q' && Modifiers.HasFlag(Modifiers.Control))
        || (Code == 'X' && Modifiers == Modifiers.Control);

    /// <summary>Shortcuts a planner may never use: the Run box and the administrator menu can start any program.</summary>
    public bool Reserved => Modifiers.HasFlag(Modifiers.Windows) && Code is 'R' or 'X';
}
