namespace Porcelain.Core;

/// <summary>
/// Turns a complete spoken request into steps without a model. Every rule matches the whole utterance:
/// a request with a part this cannot read is left to the planner, never carried out in half.
/// Phrase rules follow Ceramic's Intents.swift and SpokenRequest.swift (MIT), adapted to Windows.
/// </summary>
public static class Grammar
{
    private static readonly string[] Ones =
        ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve", "thirteen",
         "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen"];
    private static readonly string[] Ordinals =
        ["", "first", "second", "third", "fourth", "fifth", "sixth", "seventh", "eighth", "ninth", "tenth"];
    private static readonly string[] Tens = ["", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"];

    public static string OrdinalWord(int n) => n is >= 1 and <= 10 ? Ordinals[n] : n + "th";
    public static bool IsOrdinal(string word) => Array.IndexOf(Ordinals, word.Utterance().Folded()) > 0;

    /// <summary>Reads a number up to 999 written as digits, words or an ordinal. "last" is -1.</summary>
    public static int? Number(string word)
    {
        string s = word.Utterance().Folded().Replace('-', ' ');
        if (s.Length == 0) return null;
        if (s is "last" or "latest" or "most recent") return -1;
        if (Array.IndexOf(Ones, s) is >= 0 and var one) return one;
        if (Array.IndexOf(Ordinals, s) is > 0 and var ordinal) return ordinal;
        if (s.Find(@"^#?(\d{1,3})(?:st|nd|rd|th)?$") is { } digits) return int.Parse(digits.Groups[1].Value);
        var parts = s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(p => p != "and").ToList();
        int total = 0;
        if (parts.Count >= 2 && parts[1] == "hundred")
        {
            int hundreds = parts[0] == "a" ? 1 : Array.IndexOf(Ones, parts[0]);
            if (hundreds is < 1 or > 9) return null;
            total = hundreds * 100;
            parts = parts.Skip(2).ToList();
            if (parts.Count == 0) return total;
        }
        int ten = parts.Count > 0 ? Array.IndexOf(Tens, parts[0]) : -1;
        if (ten >= 2)
        {
            if (parts.Count == 1) return total + ten * 10;
            int unit = Array.IndexOf(Ones, parts[1]);
            return parts.Count == 2 && unit is >= 1 and <= 9 ? total + ten * 10 + unit : null;
        }
        return total > 0 && parts.Count == 1 && Array.IndexOf(Ones, parts[0]) is >= 1 and var rest ? total + rest : null;
    }

    /// <summary>The spellings under which a recogniser may write a number from 21 to 99.</summary>
    public static IReadOnlyList<string> Spellings(int n) =>
    [
        n.ToString(), Tens[n / 10] + (n % 10 == 0 ? "" : " " + Ones[n % 10]),
        $"{n / 10} {n % 10}", Ones[n / 10] + " " + Ones[n % 10],
    ];

    // MARK: Politeness

    public static string Short(string phrase) =>
        phrase.Utterance().Sub(@"^(?:please,? |(?:can|could|would|will) you (?:please )?|now[,]? )+", "").Sub(@",? please$", "").Trim();

    /// <summary>Drops the wake words and fillers people put before a command. Never used on dictated text.</summary>
    public static string Conversational(string phrase)
    {
        string s = Short(phrase
            .Sub(@"^(?:(?:okay|ok|alright|hey porcelain|porcelain|hey computer|computer|um+|uh+|so)[,.! ]+)+", "")
            .Sub(@"^((?:can|could|would) you )(?:(?:uh|um)[, ]+)+", "$1"));
        s = s.Sub(@"^(?:(?:can|could|would) we |i (?:want|need) you to |i(?:'d|’d| would) like (?:you )?to |let'?s )", "")
            .Sub(@"^(?:please |just |go ahead and ){1,3}", "")
            .Sub(@",? (?:for me|now|right now)$", "");
        if (s.Find(@"^(?:do you )?mind (\w+) (.+)$") is { } mind)
        {
            string? verb = mind.Groups[1].Value.Folded() switch
            {
                "opening" => "open", "launching" => "open", "quitting" => "quit", "closing" => "close", "playing" => "play",
                "pausing" => "pause", "scrolling" => "scroll", "switching" => "switch", "clicking" => "click", "reading" => "read",
                "searching" => "search", _ => null,
            };
            if (verb is not null) s = verb + " " + mind.Groups[2].Value;
        }
        return s.Trim();
    }

    public static bool Negative(string phrase) =>
        phrase.Folded().Has(@"\b(?:don'?t|do not|never|avoid|without|shouldn'?t|mustn'?t|not to|not now|cancel|refuse|instead of)\b");

    // MARK: Session control

    public static bool Stop(string phrase)
    {
        if (phrase.Length > 100) return false;
        string s = Conversational(phrase).Folded();
        return EndsSession(phrase) || s.Has(@"^(?:stop(?: everything| it| talking| reading| speaking)?|be quiet|shut up|quiet|go to sleep|that'?s all(?: for now)?|goodbye)$");
    }

    public static bool EndsSession(string phrase) => phrase.Length <= 100 && Conversational(phrase).Folded()
        .Has(@"^(?:stop listening(?: to me)?|go to sleep|goodbye|that'?s all(?: for now)?|(?:stop|end|finish) (?:(?:a|the|this|our) )?(?:session|conversation))$");

    public static bool Cancel(string phrase)
    {
        if (phrase.Length > 100) return false;
        string s = Conversational(phrase).Folded().Sub(@"^(?:actually|no)[, ]+(?=cancel\b|never ?mind\b|forget\b|don'?t\b)", "");
        return s.Has(@"^(?:cancel(?: it| that| this| (?:the |that |this )?(?:request|quit|action|command|click))?|never ?mind|forget (?:it|that)|no(?:,? thanks|,? thank you)?|don'?t(?: do (?:that|it))?|do not(?: do (?:that|it))?|abort|wait|hold on)$");
    }

    /// <summary>Refusals that count only while a review is open, including words a recogniser confuses with "cancel".</summary>
    public static bool DeclinesReview(string phrase)
    {
        if (phrase.Length >= 100) return false;
        string s = Conversational(phrase).Folded();
        return s.Has(@"^(?:(?:actually|no)[, ]+)?(?:council|counsel|cancell?ed|never ?mind(?: that)?|forget about it|no(?:,? (?:thanks|thank you|i changed my mind))?|i changed my mind|don'?t do (?:it|that)|leave it (?:alone|open)|keep it open|stop that|abort that)$")
            || s.StartsWith("no, ", StringComparison.Ordinal) || s.StartsWith("no. ", StringComparison.Ordinal);
    }

    // MARK: Requests

    public const int MaxSteps = 6;

    /// <summary>All the steps of a request, or null when any part of it needs a planner.</summary>
    public static IReadOnlyList<Step>? Parse(string words)
    {
        if (words.Length is 0 or > 2000 || !words.IsDisplaySafe()) return null;
        var steps = new List<Step>();
        bool several = Sequence(KeepEnding(words), steps) && steps.Count is >= 2 and <= MaxSteps;
        if (One(words) is not { } single) return several ? steps : null;
        // "Open Notepad and type hello" also reads as an app called "Notepad and type hello". Splitting wins, and
        // when the second part is a request this cannot read, the whole goes to the planner.
        bool named = single is Step.Act { Action: DesktopAction.Open or DesktopAction.Quit or DesktopAction.Click };
        if (several && (named || words.Has(TypedThenKey))) return steps;
        return named && KeepEnding(words).Has(FurtherRequest) ? null : [single];
    }

    private const string TypedThenKey = @"^(?:type|insert|write)(?: out| in| the words| the text)? (.+?),? (?:and |then |and then )(?:press|hit) (enter|return|tab)[.!]?$";
    private const string FurtherRequest = @"(?:\b(?:and|then)|[,;.])\s+(?:then |also |please )*(?:find|write|send|search|look|type|tell|show|read|check|start|play|create|make|open|close|click|press|scroll|go|reply|e?mail|message|call|ask|add|delete|save|copy|paste|set|turn|draft|compose|summari[sz]e|explain|help|get|order|buy|book|pay|post|upload|download|move|rename|remove|change|fill|select|choose|watch|listen|pause|stop|let|do|put|give|take|switch|enter|sign|log)\b";

    // Text to be typed keeps its own final punctuation, so clauses are cut from the untrimmed words.
    private static string KeepEnding(string words)
    {
        string trimmed = words.Trim(), core = Conversational(words);
        int at = core.Length == 0 ? -1 : trimmed.LastIndexOf(core, StringComparison.Ordinal);
        return at < 0 ? core : trimmed[at..];
    }

    private static bool Sequence(string literal, List<Step> steps)
    {
        if (steps.Count > MaxSteps) return false;
        // Typing takes everything after it, apart from a closing "and press enter".
        if (literal.Find(TypedThenKey) is { } typed)
        {
            steps.Add(new Step.Act(new DesktopAction.Insert(typed.Groups[1].Value.Trim())));
            steps.Add(new Step.Act(new DesktopAction.Key(KeyChord.Parse(typed.Groups[2].Value)!.Value)));
            return true;
        }
        var cuts = System.Text.RegularExpressions.Regex.Matches(literal, @",?\s+(?:and then|and|then)\s+|[,;.]\s+(?:(?:and then|and|then)\s+)?",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        foreach (System.Text.RegularExpressions.Match cut in cuts)
        {
            string head = literal[..cut.Index], tail = literal[(cut.Index + cut.Length)..];
            if (head.Trim().Length == 0 || tail.Trim().Length == 0 || One(head) is not { } first || first is Step.Ask) continue;
            if (first is Step.Act { Action: DesktopAction.Insert }) break;
            int mark = steps.Count;
            steps.Add(first);
            if (Sequence(tail, steps)) return true;
            steps.RemoveRange(mark, steps.Count - mark);
        }
        if (One(literal) is not { } last || last is Step.Ask) return false;
        if (last is Step.Act { Action: DesktopAction.Open { Name: var name } } && name.Has(@"\b(?:and|then)\b")) return false;
        steps.Add(last);
        return true;
    }

    private static Step Act(DesktopAction action) => new Step.Act(action);

    /// <summary>One whole request that names one action.</summary>
    public static Step? One(string phrase)
    {
        string raw = Conversational(phrase)
            // Short commands are misheard in a few regular ways.
            .Sub(@"^(quit|open|close)(?!ing|er|ed|ness)(\p{L}{4,})$", "$1 $2")
            .Sub(@"^(?:chow|joe|sho|shoe|so) (grid|numbers)$", "show $1");
        string s = raw.Folded();
        if (raw.Length == 0) return null;

        // Text to type is data. Keep its punctuation and read no commands in it.
        string literal = phrase.Trim().Sub(@"^(?:(?:okay|ok|hey porcelain)[, ]+)?(?:please,? |(?:can|could|would|will) you (?:please )?|now[,]? )*", "");
        if (literal.Find(@"^(?:type|insert)(?: out| in| the words?| the text)? (.+)$") is { } type)
            return type.Groups[1].Value.IsDisplaySafe() ? Act(new DesktopAction.Insert(type.Groups[1].Value)) : null;

        if (WebSearch(raw) is { } search) return Act(search);
        if (Negative(raw)) return new Step.Ask("I won’t take an action. What would you like me to do?");

        if (Facts(s) is { } fact) return new Step.Tell(fact);
        if (Reading(s) is { } read) return Act(new DesktopAction.Read(read));
        if (Windows(s) is { } window) return Act(new DesktopAction.Window(window));
        if (Media(s) is { } media) return Act(media);
        if (Scrolling(s) is { } scroll) return Act(scroll);
        if (s.Has(@"^lock (?:(?:my|this|the) )?(?:screen|pc|computer|laptop|machine)$")) return Act(new DesktopAction.Lock());
        if (s.Find(@"^(show|hide|remove|clear) (?:the |me )?(?:numbers|labels|hints)$") is { } numbers)
            return Act(new DesktopAction.Numbers(numbers.Groups[1].Value == "show"));
        if (s.Find(@"^(show|hide|remove|clear) (?:the |me )?grid$") is { } grid)
            return Act(new DesktopAction.Grid(grid.Groups[1].Value == "show"));
        if (Shortcut(s) is { } key) return Act(new DesktopAction.Key(key));

        if (raw.Find(@"^(?:quit|exit|close|force quit|kill) (?:the )?([\p{L}\p{N}][\p{L}\p{N} .+'\-]{0,63}?)(?: app| application| program)?$") is { } quit)
        {
            string name = quit.Groups[1].Value.Trim();
            if (name.Has(@"\b(?:and|or|then|after|when|unless|if|before|except|all|everything|it|this|that|folder|app|apps|windows)\b"))
                return new Step.Ask("Name one open app to quit.");
            return Act(new DesktopAction.Quit(AppNames.Clean(name)));
        }

        if (raw.Find(@"^(?:open|visit|go to|browse to|navigate to|take me to) (?:the )?(?:website |site |page )?((?:https?://)?(?:[a-z0-9-]+(?:\.| dot ))+[a-z]{2,24}(?:/\S*)?)$") is { } visit
            && SiteAddress(visit.Groups[1].Value) is { } url) return Act(new DesktopAction.Visit(url));

        if (raw.Find(@"^(?:open(?: up)?|launch|start(?: up)?|run|activate|bring up|switch (?:back )?(?:to|over to)|go (?:back )?to|focus(?: on)?|show) (?:the |my )?([\p{L}\p{N}][\p{L}\p{N} ().+&'\-]{0,63}?)(?: app| application| program)?((?: in| to)? full[ -]?screen)?$") is { } open
            && !(s.StartsWith("show", StringComparison.Ordinal) && !open.Groups[2].Success) && !(s.StartsWith("run", StringComparison.Ordinal) && open.Groups[1].Value.Has(@"\b(?:command|script|as)\b")))
        {
            string name = open.Groups[1].Value.Sub(@" on (?:my|this|the) (?:computer|pc|laptop|machine)$", "").Trim();
            if (!name.Has(@"\b(?:message|email|mail) (?:from|about)\b|^(?:it|this|that|there|a|an)$"))
                return Act(new DesktopAction.Open(AppNames.Clean(name), open.Groups[2].Success));
        }
        if (raw.Find(@"^bring ([\p{L}\p{N} ().+'\-]{1,64}?) (?:back )?to (?:the )?front$") is { } bring
            && !bring.Groups[1].Value.Has(@"\b(?:it|this|that|window|tab|message|file)\b"))
            return Act(new DesktopAction.Open(AppNames.Clean(bring.Groups[1].Value)));

        if (raw.Find(@"^(click(?: on)?|left[ -]click(?: on)?|double[ -]?click(?: on)?|right[ -]?click(?: on)?|press|tap(?: on)?|hit|select|choose|tick|check|uncheck|untick|toggle|focus(?: on)?|point (?:at|to)|show me(?: where to click)?|where is|locate|highlight) (.{1,200})$") is { } click)
        {
            string verb = click.Groups[1].Value.Folded(), name = click.Groups[2].Value;
            // A further instruction inside the name means this is not one click.
            if (name.Has(@"\b(?:and then|then|and (?:click|press|type|open|send|scroll|select|close|go))\b")) return null;
            if (verb is "press" or "hit" && KeyChord.Parse(name) is { } chord) return Act(new DesktopAction.Key(chord));
            var kind = verb.StartsWith("double", StringComparison.Ordinal) ? ClickKind.DoubleClick
                : verb.StartsWith("right", StringComparison.Ordinal) ? ClickKind.RightClick
                : verb.Has("^(?:point|show|where|locate|highlight)") ? ClickKind.Point : ClickKind.Click;
            var target = TargetChoice.Parse(name);
            if (target.Pointer && kind == ClickKind.Point || verb is "select" or "choose" && target.Pointer) return null;
            return target is { Label: "", Pointer: false, Number: null, Grid: null } ? null : Act(new DesktopAction.Click(target, kind));
        }
        if (s is "click" or "double click" or "double-click" or "right click" or "right-click")
            return Act(new DesktopAction.Click(new() { Pointer = true }, s[0] == 'd' ? ClickKind.DoubleClick : s[0] == 'r' ? ClickKind.RightClick : ClickKind.Click));
        // While numbers are on screen a bare number chooses one. The assistant checks that they are.
        return null;
    }

    private static Fact? Facts(string s) =>
        s.Has(@"^(?:what(?:'s| is) the time|what time is it|tell me the time)$") ? Fact.Time
        : s.Has(@"^(?:what(?:'s| is) (?:the|today'?s) date|what day is it(?: today)?|what(?:'s| is) today)$") ? Fact.Date
        : s.Has(@"^(?:(?:what(?:'s| is) (?:my|the) )?battery(?: level| life| status)?|how much battery (?:do i have|is left)(?: left)?)$") ? Fact.Battery
        : s.Has(@"^(?:help|what can (?:i say|you do)|show (?:me )?(?:the )?commands)$") ? Fact.Help
        : null;

    private static ReadTarget? Reading(string s) =>
        s.Has(@"^(?:(?:(?:(?:tell me|see) )?what(?:'s| is) (?:on|in)|what (?:can|do) you see on|describe|explain|look at|summari[sz]e) (?:my|the|this|current|the current) (?:screen|display|window|desktop|dialog|page|error)|what (?:can|do) you see|what am i looking at|where am i|what(?:'s| is) this)$") ? ReadTarget.Overview
        : s.Has(@"^read (?:(?:me |out )?(?:the |my |this |that )?(?:selection|selected text|highlighted text)|what i(?:'ve| have)? selected)(?: out loud| aloud)?$") ? ReadTarget.Selection
        : s.Has(@"^read (?:(?:me |out )?(?:the |my )?clipboard|what i copied)(?: out loud| aloud)?$") ? ReadTarget.Clipboard
        : s.Has(@"^read (?:(?:me |out )?(?:this|the) (?:field|text box|box|input)|what i (?:wrote|typed)|(?:it|that) back)(?: out loud| aloud)?$") ? ReadTarget.Field
        : s.Has(@"^(?:read|read out|read me|read aloud)(?: (?:me |out )?(?:everything|it|this|that|all of (?:it|this)|(?:my|the|this|that|the whole|this whole|the entire) (?:screen|window|page|article|document|email|message|text|dialog|error|post|website|web page)))?(?: to me)?(?: out loud| aloud)?$") ? ReadTarget.Page
        : null;

    private static WindowCommand? Windows(string s)
    {
        string w = s.Sub(@"\b(?:this|the|that|my|current|active) (?=window|app)", "").Sub(@"\bwindow window\b", "window");
        if (w.Has(@"^(?:minimi[sz]e|hide)(?: window| it| this| that| app)?$")) return WindowCommand.Minimize;
        if (w.Has(@"^(?:maximi[sz]e|make)(?: window| it| this| that| app)?(?: bigger| as big as possible)?$") && w != "make" && !w.Has("^make (?:window|it|this|that|app)$")) return WindowCommand.Maximize;
        if (w.Has(@"^(?:restore|unmaximi[sz]e)(?: window| it| this| that)?$")) return WindowCommand.Restore;
        if (w.Has(@"^close (?:window|it|this|that|app)$")) return WindowCommand.Close;
        if (w.Find(@"^(?:snap|move|put|dock) (?:window |it |this |that |app )?(?:to |on )?(?:the )?(left|right)(?: side| half)?(?: of (?:the )?screen)?$") is { } snap && !w.Has("desktop"))
            return snap.Groups[1].Value == "left" ? WindowCommand.SnapLeft : WindowCommand.SnapRight;
        if (s.Has(@"^(?:(?:make|put) (?:it|this|that|(?:this|that|the) window) (?:in(?:to)? )?|(?:enter|go|switch)(?: in(?:to)?| to)? )?full[ -]?screen(?: mode)?$")) return WindowCommand.FullScreen;
        if (s.Has(@"^(?:(?:exit|leave|get out of|come out of|take (?:it|this|that|(?:this|that|the) window) out of) full[ -]?screen(?: mode)?|(?:go back|switch|return) to window(?:ed)? mode)$")) return WindowCommand.ExitFullScreen;
        if (s.Has(@"^(?:show|go to|go back to) (?:me )?(?:the |my )?desktop$|^minimi[sz]e (?:everything|all(?: windows)?)$")) return WindowCommand.ShowDesktop;
        if (s.Has(@"^(?:(?:open|show) (?:me )?(?:the )?task view|show (?:me )?(?:all )?(?:my |the )?(?:open )?windows)$")) return WindowCommand.TaskView;
        if (s.Has(@"^(?:new|create a new|add a|make a new) (?:virtual )?desktop$")) return WindowCommand.NewDesktop;
        if (s.Has(@"^(?:switch|next|previous|change) (?:the )?(?:window|windows|app|apps)$|^(?:go|switch) back$|^go to (?:the )?(?:last|previous) (?:window|app)$") && s != "go back") return WindowCommand.SwitchWindow;
        if ((s.Find(@"^(?:switch|move|go) (?:to )?(?:the |one |1 )?(?:virtual )?desktop (?:on the |to the )?(left|right)$")
            ?? s.Find(@"^(?:(?:switch|move|go) (?:to )?(?:the )?)?(left|right|next|previous) (?:virtual )?desktop$")) is { } space)
            return space.Groups[1].Value is "right" or "next" ? WindowCommand.NextDesktop : WindowCommand.PreviousDesktop;
        return null;
    }

    private static DesktopAction.Media? Media(string s)
    {
        string m = s.Sub(@"^(start|stop|resume) playing ", "$1 ");
        const string thing = @"(?: (?:(?:my|some|the|this) )?(?:music|song|track|video|playback|media|audio|podcast))";
        if (m.Has($@"^(?:play|resume|unpause|start|continue){thing}$|^(?:play|resume|unpause)$|^put (?:my |some |the )?music on$")) return new(MediaCommand.Play);
        if (m.Has($@"^(?:pause|stop){thing}$|^pause$")) return new(MediaCommand.Pause);
        if (m.Has(@"^(?:(?:play |skip to )?(?:the )?next (?:song|track|video)|skip(?: this)?(?: song| track| video)?)$")) return new(MediaCommand.Next);
        if (m.Has(@"^(?:(?:play |go back to )?(?:the )?(?:previous|last) (?:song|track|video))$")) return new(MediaCommand.Previous);
        if (m.Has(@"^(?:mute|silence)(?: it| (?:the |my )?(?:sound|volume|audio|computer|pc|speakers))?$")) return new(MediaCommand.Mute);
        if (m.Has(@"^unmute(?: it| (?:the |my )?(?:sound|volume|audio|computer|pc|speakers))?$")) return new(MediaCommand.Unmute);
        if ((m.Find(@"^(?:turn )?(?:the |my )?(?:volume|sound) (up|down)(?: (?:by )?(a lot|a little|a bit))?$")
            ?? m.Find(@"^turn (up|down) (?:the |my )?(?:volume|sound|music)(?: (a lot|a little|a bit))?$")
            ?? m.Find(@"^turn (?:it|that|the music) (up|down)(?: (a lot|a little|a bit))?$")) is { } volume)
            return new(volume.Groups[1].Value == "up" ? MediaCommand.VolumeUp : MediaCommand.VolumeDown,
                volume.Groups[2].Value switch { "a lot" => 10, "a little" or "a bit" => 2, _ => 5 });
        if (m.Has(@"^(?:louder|make it louder)$")) return new(MediaCommand.VolumeUp, 5);
        if (m.Has(@"^(?:quieter|softer|make it quieter)$")) return new(MediaCommand.VolumeDown, 5);
        return null;
    }

    private static DesktopAction.Scroll? Scrolling(string s)
    {
        if (s is "page down") return new(Direction.Down, ScrollSize.Lot);
        if (s is "page up") return new(Direction.Up, ScrollSize.Lot);
        if (s.Find(@"^(?:scroll|go) (?:all the way )?(?:down |up )?to (?:the )?(?:very )?(top|bottom|end)(?: of (?:the |this )?(?:page|document|window))?$") is { } end)
            return new(end.Groups[1].Value == "top" ? Direction.Up : Direction.Down, ScrollSize.End);
        if (s.Find(@"^scroll (?:(a little|a little bit|a bit|a lot|all the way) )?(down|up|left|right)(?: (?:by )?(a little|a little bit|a bit|a lot|more|all the way|a page))?$") is not { } m) return null;
        string size = m.Groups[1].Value + m.Groups[3].Value;
        return new(Enum.Parse<Direction>(m.Groups[2].Value, true), size switch
        {
            "a little" or "a little bit" or "a bit" => ScrollSize.Little, "a lot" or "a page" => ScrollSize.Lot,
            "all the way" => ScrollSize.End, _ => ScrollSize.Normal,
        });
    }

    private static KeyChord? Shortcut(string s)
    {
        string name = s.Sub(@"^(?:go |open (?:a |the |my )?|show (?:the |my )?|switch to (?:the )?|create a |make (?:it |this |that )?)", "")
            .Sub(@" (?:it|that|this|this page|the page|page|this document|the document|the file|this file)$", "");
        name = name switch
        {
            "reload" => "refresh", "copy text" => "copy", "paste here" => "paste", "bigger" => "zoom in", "smaller" => "zoom out",
            "search bar" or "url bar" => "address bar", "start" => "start menu", "take a screenshot" or "take screenshot" or "screenshot" => "screenshot",
            "emojis" or "emoji picker" or "emoji panel" => "emoji", "close this tab" or "close the tab" => "close tab",
            "reopen closed tab" or "reopen the tab" or "reopen last tab" => "reopen tab", "select everything" => "select all",
            "actual size" or "zoom reset" => "reset zoom", "find on" => "find", _ => name,
        };
        return KeyChord.Command(name);
    }

    // MARK: Web

    private static DesktopAction.Search? WebSearch(string raw)
    {
        if (raw.Find(@"^(?:search|look on|check) (youtube|google|bing|amazon|wikipedia|github|reddit|google maps|maps|ebay|spotify|images|google images) (?:for )?(.+)$") is { } site)
            return new(site.Groups[2].Value.Trim(), Sites.Canonical(site.Groups[1].Value));
        if (raw.Find(@"^(?:search(?: the (?:web|internet))?(?: for)?|look up|google|web search(?: for)?|find me) (.+?)(?: (?:on|in) (youtube|google|bing|amazon|wikipedia|github|reddit|google maps|maps|ebay|spotify|the web|the internet))?$") is not { } m) return null;
        string query = m.Groups[1].Value.Trim(), where = m.Groups[2].Value.Folded();
        if (query.Has(@"^(?:the web|the internet|youtube|google)$") || query.Has(@"\b(?:and then|then|and (?:open|click|play|send|read|tell))\b")) return null;
        return new(query, where is "" or "the web" or "the internet" ? "" : Sites.Canonical(where));
    }

    /// <summary>An https address from something spoken or typed, or null when it is not a plain web address.</summary>
    public static string? SiteAddress(string text)
    {
        string s = text.Trim().Sub(@" dot ", ".").Sub(@"\s+", "");
        if (!s.Has("^https?://")) s = "https://" + s;
        return Uri.TryCreate(s, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" && uri.UserInfo.Length == 0
            && uri.IsDefaultPort && uri.Host.Contains('.') && uri.HostNameType == UriHostNameType.Dns && s.Length <= 2000 ? uri.AbsoluteUri : null;
    }
}

/// <summary>Well-known sites, so "open YouTube" works when no app of that name is installed.</summary>
public static class Sites
{
    private static readonly Dictionary<string, (string Home, string? Search)> All = new()
    {
        ["YouTube"] = ("https://www.youtube.com/", "https://www.youtube.com/results?search_query="),
        ["Google"] = ("https://www.google.com/", "https://www.google.com/search?q="),
        ["Bing"] = ("https://www.bing.com/", "https://www.bing.com/search?q="),
        ["DuckDuckGo"] = ("https://duckduckgo.com/", "https://duckduckgo.com/?q="),
        ["Google Maps"] = ("https://www.google.com/maps", "https://www.google.com/maps/search/?api=1&query="),
        ["Google Images"] = ("https://images.google.com/", "https://www.google.com/search?tbm=isch&q="),
        ["Amazon"] = ("https://www.amazon.com/", "https://www.amazon.com/s?k="),
        ["Wikipedia"] = ("https://www.wikipedia.org/", "https://en.wikipedia.org/w/index.php?search="),
        ["GitHub"] = ("https://github.com/", "https://github.com/search?q="),
        ["Reddit"] = ("https://www.reddit.com/", "https://www.reddit.com/search/?q="),
        ["eBay"] = ("https://www.ebay.com/", "https://www.ebay.com/sch/i.html?_nkw="),
        ["Spotify"] = ("https://open.spotify.com/", "https://open.spotify.com/search/"),
        ["Gmail"] = ("https://mail.google.com/", null), ["Google Drive"] = ("https://drive.google.com/", null),
        ["Google Docs"] = ("https://docs.google.com/", null), ["Google Calendar"] = ("https://calendar.google.com/", null),
        ["Outlook"] = ("https://outlook.live.com/mail/", null), ["WhatsApp"] = ("https://web.whatsapp.com/", null),
        ["Facebook"] = ("https://www.facebook.com/", null), ["Instagram"] = ("https://www.instagram.com/", null),
        ["LinkedIn"] = ("https://www.linkedin.com/", null), ["X"] = ("https://x.com/", null), ["Twitter"] = ("https://x.com/", null),
        ["Netflix"] = ("https://www.netflix.com/", null), ["ChatGPT"] = ("https://chatgpt.com/", null), ["Claude"] = ("https://claude.ai/", null),
        ["Notion"] = ("https://www.notion.so/", null), ["Figma"] = ("https://www.figma.com/", null), ["Slack"] = ("https://app.slack.com/", null),
        ["Discord"] = ("https://discord.com/app", null), ["Telegram"] = ("https://web.telegram.org/", null),
    };

    public static IEnumerable<string> SearchEngines => ["Google", "Bing", "DuckDuckGo"];

    public static string Canonical(string name)
    {
        string s = name.Folded() switch { "maps" => "google maps", "images" => "google images", var other => other };
        return All.Keys.FirstOrDefault(k => k.Folded() == s) ?? "";
    }
    public static string? Home(string name) => All.TryGetValue(Canonical(name), out var site) ? site.Home : null;

    public static string SearchUrl(string query, string site, string engine)
    {
        string? prefix = All.TryGetValue(Canonical(site), out var named) ? named.Search : null;
        prefix ??= All.TryGetValue(Canonical(engine), out var preferred) ? preferred.Search : null;
        return (prefix ?? All["Google"].Search) + Uri.EscapeDataString(query);
    }

    public static bool Knows(string host) =>
        All.Values.Any(s => new Uri(s.Home).Host is var h && (h == host || host.EndsWith("." + h.Sub("^www\\.", ""), StringComparison.OrdinalIgnoreCase) || h == "www." + host));
}
