namespace Porcelain.Core;

public readonly record struct Box(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public (double X, double Y) Center => (X + Width / 2, Y + Height / 2);
    public bool Empty => Width <= 0 || Height <= 0;
    public bool Contains(double x, double y) => x >= X && x < Right && y >= Y && y < Bottom;
    public bool Contains(Box b) => b.X >= X - 1 && b.Y >= Y - 1 && b.Right <= Right + 1 && b.Bottom <= Bottom + 1;
}

/// <summary>
/// One control read from the accessibility tree. <see cref="Id"/> is valid only for the snapshot it came from.
/// The value of a protected field is never read, so it can never appear here.
/// </summary>
public sealed record ControlInfo(int Id, string Name, string Role, Box Bounds, bool Enabled = true, string Value = "",
    bool Protected = false, bool Focused = false, string State = "");

public abstract record ControlMatch
{
    public sealed record Found(ControlInfo Control, bool Exact) : ControlMatch;
    public sealed record Several(IReadOnlyList<ControlInfo> Controls) : ControlMatch;
    public sealed record Disabled(ControlInfo Control) : ControlMatch;
    public sealed record None : ControlMatch;
}

public static class ControlLabel
{
    /// <summary>Labels that can send, spend, publish, delete or grant something. These always need approval.</summary>
    public static bool HighImpact(string label) => label.Folded().Has(
        @"\b(send|submit|publish|pay|buy|purchase|post|tweet|order|check ?out|place order|delete|erase|remove|discard|empty|format|share|invite|commit|push|merge|sign|subscribe|unsubscribe|run|execute|confirm|approve|accept|agree|allow|transfer|wire|donate|install|uninstall|grant|authori[sz]e|reply|forward|shut ?down|restart|reset|factory|log ?out|sign ?out|deactivate|disable|book|bid|withdraw|deposit|enter|return)\b");

    // Search boxes and similar fields contain risky words without being risky: "Send feedback" is not among them.
    private static bool Harmless(ControlInfo c) => c.Role is "edit" or "combo box" or "tab" or "heading" or "text";

    public static bool NeedsReview(ControlInfo control) => HighImpact(control.Name) && !Harmless(control);

    private static readonly (string Words, string[] Roles)[] RoleWords =
    [
        ("button", ["button", "split button", "toggle"]), ("link", ["link"]), ("tab", ["tab"]), ("menu", ["menu item", "button", "menu"]),
        ("menu item", ["menu item"]), ("check box", ["check box", "toggle"]), ("checkbox", ["check box", "toggle"]), ("switch", ["toggle", "check box", "button"]),
        ("toggle", ["toggle", "check box", "button"]), ("radio button", ["radio button"]), ("option", ["radio button", "list item", "menu item"]),
        ("field", ["edit", "combo box"]), ("box", ["edit", "combo box", "check box"]), ("text box", ["edit"]), ("text field", ["edit"]), ("bar", ["edit", "combo box"]),
        ("input", ["edit"]), ("icon", ["button", "image", "list item", "link"]), ("item", ["list item", "tree item", "menu item"]), ("folder", ["list item", "tree item"]),
        ("file", ["list item"]), ("image", ["image"]), ("picture", ["image"]), ("drop down", ["combo box"]), ("dropdown", ["combo box"]),
    ];

    private static readonly HashSet<string> Actionable =
        ["button", "split button", "link", "tab", "menu item", "check box", "radio button", "toggle", "edit", "combo box", "list item", "tree item", "slider", "document"];

    /// <summary>
    /// Finds the control a person named. A better kind of match always wins over a weaker one, and two equally
    /// good matches are returned as a choice. This never guesses between them.
    /// </summary>
    public static ControlMatch Match(string phrase, IReadOnlyList<ControlInfo> controls, int? index = null)
    {
        string wanted = phrase.WordsOnly();
        if (wanted.Length == 0) return new ControlMatch.None();
        string? bare = null;
        string[] roles = [];
        foreach (var (words, kinds) in RoleWords)
            if (wanted.EndsWith(" " + words, StringComparison.Ordinal) && (bare is null || words.Length > wanted.Length - bare.Length - 1))
                (bare, roles) = (wanted[..^(words.Length + 1)], kinds);

        int Tier(ControlInfo c)
        {
            string name = c.Name.WordsOnly();
            if (name.Length == 0) return 0;
            // Menus and tooltips append shortcuts: "Save Ctrl+S".
            string plain = c.Name.Sub(@"[\s(]*\b(?:ctrl|alt|shift|win)\s?\+.*$", "").WordsOnly();
            if (name == wanted || plain == wanted) return 6;
            if (bare is { Length: > 0 } && (name == bare || plain == bare)) return roles.Contains(c.Role) ? 6 : 5;
            if (name.StartsWith(wanted + " ", StringComparison.Ordinal)) return 4;
            if (bare is { Length: > 0 } && roles.Contains(c.Role) && name.ContainsWords(bare)) return 4;
            if (name.ContainsWords(wanted)) return 3;
            var tokens = (bare is { Length: > 0 } ? bare : wanted).Split(' ');
            if (tokens.Length > 1 && tokens.All(t => name.ContainsWords(t))) return 2;
            string joined = name.Replace(" ", ""), spoken = wanted.Replace(" ", "");
            if (joined == spoken) return 5;
            return spoken.Length >= 6 && Text.Distance(joined, spoken, 1) <= 1 ? 1 : 0;
        }

        var ranked = controls.Where(c => !c.Bounds.Empty).Select(c => (Control: c, Tier: Tier(c))).Where(c => c.Tier > 0).ToList();
        if (ranked.Count == 0) return new ControlMatch.None();
        int top = ranked.Max(c => c.Tier);
        var best = Distinct(ranked.Where(c => c.Tier == top).Select(c => c.Control).ToList());

        if (index is { } n)
        {
            var ordered = best.OrderBy(c => Math.Round(c.Bounds.Y / 8)).ThenBy(c => c.Bounds.X).ToList();
            int at = n == -1 ? ordered.Count - 1 : n - 1;
            return at < 0 || at >= ordered.Count ? new ControlMatch.None()
                : ordered[at].Enabled ? new ControlMatch.Found(ordered[at], top >= 5) : new ControlMatch.Disabled(ordered[at]);
        }
        var enabled = best.Where(c => c.Enabled).ToList();
        if (enabled.Count == 0) return new ControlMatch.Disabled(best[0]);
        var actionable = enabled.Where(c => Actionable.Contains(c.Role)).ToList();
        if (actionable.Count > 0) enabled = actionable;
        return enabled.Count == 1 ? new ControlMatch.Found(enabled[0], top >= 5) : new ControlMatch.Several(enabled);
    }

    /// <summary>A button and the text inside it are one target, so keep the outer control of each such pair.</summary>
    private static List<ControlInfo> Distinct(List<ControlInfo> found)
    {
        var kept = new List<ControlInfo>();
        foreach (var c in found.OrderByDescending(c => Actionable.Contains(c.Role)).ThenByDescending(c => c.Bounds.Width * c.Bounds.Height))
        {
            bool covered = kept.Any(k => k.Bounds.Contains(c.Bounds) && (Actionable.Contains(k.Role) && !Actionable.Contains(c.Role)
                || k.Name.WordsOnly() == c.Name.WordsOnly() && k.Bounds.Width * k.Bounds.Height <= 12 * Math.Max(1, c.Bounds.Width * c.Bounds.Height)));
            if (!covered) kept.Add(c);
        }
        return kept;
    }
}

/// <summary>What the app can currently see of the window in front.</summary>
public sealed record ScreenSnapshot
{
    public string App { get; init; } = "";
    public string Title { get; init; } = "";
    public string Process { get; init; } = "";
    public Box Window { get; init; }
    public IReadOnlyList<ControlInfo> Controls { get; init; } = [];
    public string Text { get; init; } = "";
    /// <summary>False when the tree was too large or slow to read in full.</summary>
    public bool Complete { get; init; } = true;
    /// <summary>True when the text came from reading the picture instead of the accessibility tree.</summary>
    public bool FromPicture { get; init; }
    public bool Restricted { get; init; }
    /// <summary>True when a window says nothing useful in words, so only a picture can show what is in it. Its own title bar buttons don't count.</summary>
    public bool Bare => !Restricted && Window.Width > 0 && Text.Trim().Length == 0 && Controls.Count(c => c.Name.Trim().Length > 0) <= 4;

    private static readonly HashSet<string> Listed =
        ["button", "split button", "link", "tab", "menu item", "check box", "radio button", "toggle", "edit", "combo box", "list item", "tree item", "slider"];

    /// <summary>A short numbered list for a planner. Text from the window is data, and the prompt says so.</summary>
    public string Outline(int maxControls = 90, int maxText = 1500)
    {
        var b = new System.Text.StringBuilder();
        b.Append("app: ").AppendLine(App.Length > 0 ? App : Process);
        b.Append("window: ").AppendLine(Title.Abbreviated(120));
        if (Restricted) return b.AppendLine("This window is protected and was not read.").ToString();
        int listed = 0;
        foreach (var c in Controls)
        {
            if (!Listed.Contains(c.Role) || c.Bounds.Empty) continue;
            string name = c.Name.Replace('\n', ' ').Abbreviated(70);
            if (name.Length == 0 && c.Role != "edit") continue;
            if (++listed > maxControls) { b.AppendLine("(more controls not listed)"); break; }
            b.Append('[').Append(c.Id).Append("] ").Append(c.Role).Append(" \"").Append(name).Append('"');
            if (c.Protected) b.Append(" (protected)");
            else if (c.Value.Length > 0 && c.Role is "edit" or "combo box" or "slider") b.Append(" value=\"").Append(c.Value.Replace('\n', ' ').Abbreviated(80)).Append('"');
            if (c.State.Length > 0) b.Append(" (").Append(c.State).Append(')');
            if (c.Focused) b.Append(" (focused)");
            if (!c.Enabled) b.Append(" (disabled)");
            b.AppendLine();
        }
        if (Text.Length > 0 && maxText > 0) b.AppendLine("text:").AppendLine(Text.Abbreviated(maxText));
        return b.ToString();
    }

    /// <summary>A spoken description made here, without a model.</summary>
    public string Describe()
    {
        if (Restricted) return "This is a protected window, so I don’t read it.";
        string app = App.Length > 0 ? App : Process;
        var parts = new List<string> { Title.Length > 0 && !Title.Folded().Contains(app.Folded()) ? $"You’re in {app}, on “{Title.Abbreviated(90)}”." : $"You’re in {(Title.Length > 0 ? Title.Abbreviated(90) : app)}." };
        var focused = Controls.FirstOrDefault(c => c.Focused && c.Name.Length > 0);
        if (focused is not null) parts.Add($"The {focused.Name.Abbreviated(50)} {focused.Role} has the focus.");
        var buttons = Controls.Where(c => c.Role is "button" or "split button" && c.Enabled && c.Name.Length is > 1 and < 40
            && !c.Name.Has("^(?:minimi[sz]e|maximi[sz]e|restore|close|system)")).Select(c => c.Name.Trim()).Distinct().Take(6).ToList();
        string text = ScreenText.Presentable(Text).Abbreviated(420);
        if (text.Length > 0) parts.Add("It says: " + text);
        if (buttons.Count > 0) parts.Add("Buttons include " + string.Join(", ", buttons) + ".");
        if (parts.Count == 1) parts.Add("I can’t see any readable text in it.");
        return string.Join(' ', parts);
    }
}

public static class ScreenText
{
    /// <summary>Leaves out lines that look like credentials, links or long codes before anything is read aloud.</summary>
    public static string Presentable(string text) => string.Join(' ', text.Split('\n')
        .Select(l => l.DisplaySafe().Trim())
        .Where(l => l.Length > 1 && !Sensitive(l) && l.Any(char.IsLetter)).Distinct());

    public static bool Sensitive(string line) =>
        line.Has(@"\b(?:password|passcode|passwd|secret|token|api[ _-]?key|one[ -]?time code|verification code|cvv|private key)\b")
        || line.Has(@"https?://\S{40,}") || line.Has(@"\b\d(?:[ -]?\d){8,}\b") || line.Has(@"\b(?=[\w-]*\d)(?=[\w-]*[a-z])[\w-]{28,}\b");

    /// <summary>Splits text into pieces short enough to speak one after another and stop between.</summary>
    public static IReadOnlyList<string> Sentences(string text, int limit = 260)
    {
        var result = new List<string>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            foreach (var piece in System.Text.RegularExpressions.Regex.Split(line, @"(?<=[.!?…][""”’)]?)\s+(?=\S)"))
                for (string rest = piece.Trim(); rest.Length > 0;)
                {
                    if (rest.Length <= limit) { result.Add(rest); break; }
                    int cut = rest.LastIndexOfAny([',', ';', ' '], limit);
                    if (cut < limit / 2) cut = limit;
                    result.Add(rest[..cut].Trim());
                    rest = rest[cut..].Trim();
                }
        return result;
    }
}
