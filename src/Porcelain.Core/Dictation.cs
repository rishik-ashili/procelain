using System.Text.RegularExpressions;

namespace Porcelain.Core;

/// <summary>
/// A vocabulary line is a spelling to keep, or "heard phrase = spelling". Applied to dictated text only.
/// Ported from Ceramic's Dictation.swift (MIT).
/// </summary>
public sealed class Vocabulary
{
    public const string Defaults = "GitHub\nChatGPT\nYouTube\nLinkedIn\nWhatsApp\nPowerPoint\nJavaScript\nTypeScript";
    private readonly Dictionary<string, string> map = [];
    private readonly Regex? pattern;

    public Vocabulary(string lines = Defaults)
    {
        var entries = new List<(string Heard, string Spelling)>();
        void Add(string heard, string spelling)
        {
            heard = heard.Trim();
            spelling = spelling.Trim();
            if (heard.Length is 0 or > 96 || spelling.Length is 0 or > 128 || !heard.IsDisplaySafe() || !spelling.IsDisplaySafe()) return;
            if (map.TryAdd(heard.Folded(), spelling)) entries.Add((heard, spelling));
        }
        foreach (string line in lines.Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(256))
        {
            int at = line.IndexOf('=');
            if (at < 0) Add(line, line); else Add(line[..at], line[(at + 1)..]);
        }
        if (entries.Count == 0) return;
        string options = string.Join('|', entries.OrderByDescending(e => e.Heard.Length).Select(e => Regex.Escape(e.Heard)));
        pattern = new Regex(@"(?<![\p{L}\p{N}_])(?:" + options + @")(?![\p{L}\p{N}_])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
    }

    public string Apply(string text)
    {
        if (pattern is null) return text;
        try { return pattern.Replace(text, m => map.GetValueOrDefault(m.Value.Folded(), m.Value)); }
        catch (RegexMatchTimeoutException) { return text; }
    }
}

/// <summary>Formats dictated speech. The result is text only: spoken punctuation never becomes a key press.</summary>
public sealed record DictationFormat
{
    public Vocabulary Vocabulary { get; init; } = new();
    public bool Polish { get; init; } = true;
    public bool SpokenPunctuation { get; init; } = true;

    private static readonly (string Words, string Value)[] Marks =
    [
        ("new paragraph", "\n\n"), ("new line", "\n"), ("question mark", "?"), ("exclamation (?:mark|point)", "!"),
        ("semicolon", ";"), ("comma", ","), ("full stop", "."),
    ];

    private static string Capitalized(string s) =>
        s.Length > 0 && char.IsLower(s[0]) && !(s.Length > 1 && char.IsUpper(s[1])) ? char.ToUpperInvariant(s[0]) + s[1..] : s;

    public string Format(string text)
    {
        string s = text.Trim();
        if (s.Length == 0) return "";
        if (SpokenPunctuation)
        {
            // The recogniser often hears "new line" as "you line". As a sentence of its own it can mean nothing else.
            s = s.Sub(@"(?<=^|[.!?,][ \t]+)(?:you|u|nu|knew) ?line(?=[.,!?]|$)", "new line");
            foreach (var (words, value) in Marks)
            {
                bool line = value[0] == '\n';
                s = s.Sub((line ? @"[ \t]*,?[ \t]*" : @"[ \t]*[,.:]?[ \t]*") + $@"\b(?:{words})\b[,.!?]?[ \t]*", line ? value : value + " ");
            }
            s = s.Sub(@"[ \t]+(?=\n)", "");
        }
        if (Polish)
        {
            bool leading = s.Has(@"^(?:um+|uh+|erm+)\b[, ]+");
            s = s.Sub(@",[ \t]*(?:um+|uh+|erm+),[ \t]+", " ").Sub(@"(?<![\p{L}\d])(?:um+|uh+|erm+)\b[, ]+", "");
            if (leading) s = Capitalized(s);
            if (SpokenPunctuation && s.Contains("\n\n"))
                s = string.Join("\n\n", s.Split("\n\n").Select((line, i) => i == 0 ? line : Capitalized(line)));
            s = s.Sub(@"\b(I|we|the|to|a|it|can|could|would|please|and)(?:,?[ \t]+\1)+\b", "$1");
            // A repair needs its own comma, so "what I mean" can never remove the word before it.
            s = s.Sub(@"(?<![\p{L}\p{N}'’\-])(?!actually\b|no\b|not\b|never\b|without\b|don\b|can\b|won\b|cannot\b|nothing\b|none\b)([\p{L}]+),[ \t]+(?:(?:sorry,?[ \t]+)?(?:I mean|make that|correction)|actually,?[ \t]+make that)[,:]?[ \t]+([\p{L}]+)\b", "$2");
            s = s.Sub(@"(?<![\p{N}.$€£])\b(0?[1-9]|1[0-2])\.([0-5]\d)(?=[ \t]+(?:[ap]\.?m\.?\b|(?:in the|this) (?:morning|afternoon|evening)|tonight)\b)", "$1:$2");
            s = s.Sub(@"[ \t]+([,.;:!?])", "$1").Sub(@"[ \t]{2,}", " ").Sub(@"([.?!])\.(?=\s|$)", "$1");
        }
        return Vocabulary.Apply(s.Trim(' ', '\t'));
    }

    /// <summary>Adds the spaces needed where dictated text meets the text already in the field.</summary>
    public static string Spaced(string text, char? before, char? after)
    {
        if (text.Length == 0) return text;
        const string opening = "([{<“‘/@#$-";
        if (before is { } left && !char.IsWhiteSpace(left) && !char.IsWhiteSpace(text[0])
            && !opening.Contains(left) && !".,;:!?)]}”’".Contains(text[0])) text = " " + text;
        if (after is { } right && char.IsLetterOrDigit(right) && !char.IsWhiteSpace(text[^1]) && !opening.Contains(text[^1])) text += " ";
        return text;
    }
}

/// <summary>A hands-free draft that is written only when the person finishes it.</summary>
public sealed class Draft
{
    private readonly List<string> parts = [];
    public string Text => string.Join(' ', parts).Replace("\n ", "\n");
    public bool Empty => parts.Count == 0;
    public void Append(string text) { if (text.Trim().Length > 0) parts.Add(text.Trim(' ')); }
    public void Clear() => parts.Clear();

    /// <summary>"Scratch that" removes the last sentence, and keeps abbreviations and decimals whole.</summary>
    public void RemoveSentence()
    {
        string text = Text;
        int cut = 0;
        foreach (Match m in Regex.Matches(text, @"[.!?…][""”’)]?\s+(?=\S)|\n+(?=\S)"))
            if (!text[..m.Index].Has(@"\b(?:dr|mr|mrs|ms|prof|st|vs|e\.g|i\.e|no)$")) cut = m.Index + m.Length;
        parts.Clear();
        if (cut > 0) parts.Add(text[..cut].TrimEnd());
    }
}

public enum SessionCommand { StartWriting, Commands, FinishWriting, DiscardDraft, Scratch, CopyRecovered, DiscardRecovered }

public static class SessionControl
{
    /// <summary>Only a whole standalone phrase is a control. "I said stop listening" stays in the draft.</summary>
    public static SessionCommand? Parse(string text, bool writing, bool recovering)
    {
        if (text.Length > 108 || !text.IsDisplaySafe() || text.Contains('\n')) return null;
        string words = (writing ? text.Utterance().Sub(@"^please,? ", "").Sub(@",? please$", "") : Grammar.Conversational(text)).Folded();
        if (words.Has(@"^(?:start (?:dictation|dictating|writing)|dictation mode|switch (?:back )?to dictation(?: mode)?|take a note)$")) return SessionCommand.StartWriting;
        if (words.Has(@"^(?:(?:start |switch (?:back )?to |back to )?command mode|switch (?:back )?to commands)$")) return SessionCommand.Commands;
        if (words.Has(@"^(?:finish|stop|end) (?:dictation|dictating|writing)$")) return SessionCommand.FinishWriting;
        if (words.Has(@"^(?:cancel|discard) dictation$")) return SessionCommand.DiscardDraft;
        if (writing)
        {
            if (words is "finnish dictation" or "finish the dictation" or "insert it" or "insert that") return SessionCommand.FinishWriting;
            if (words is "cancel") return SessionCommand.DiscardDraft;
            if (words is "stop" || Grammar.EndsSession(words) && words.Has("^(?:stop|end)")) return SessionCommand.FinishWriting;
            if (words.Has(@"^(?:scratch that|delete the last sentence|(?:actually, )?change that last sentence)$")) return SessionCommand.Scratch;
            return null;
        }
        if (recovering && words.Has(@"^copy (?:(?:the |that )?text|it)$")) return SessionCommand.CopyRecovered;
        if (recovering && words.Has(@"^discard (?:(?:the |that )?text|it)$")) return SessionCommand.DiscardRecovered;
        return null;
    }
}

public enum FieldKind { Text, Other, Protected, Terminal, Unknown }
public enum VoiceMode { Dictation, Command, HandsFree, LockedDictation }
public enum Gesture { Hold, DoubleTap, ExplicitCommand, LockDictation }

public static class Routing
{
    public static VoiceMode Mode(Gesture gesture, FieldKind field)
    {
        if (gesture == Gesture.DoubleTap) return VoiceMode.HandsFree;
        if (gesture == Gesture.ExplicitCommand) return VoiceMode.Command;
        if (field == FieldKind.Protected) throw new VoiceIssue("Dictation is off in password fields.");
        if (gesture == Gesture.LockDictation)
            return field == FieldKind.Text ? VoiceMode.LockedDictation : throw new VoiceIssue("Click a text field first, then lock dictation.");
        return field == FieldKind.Text ? VoiceMode.Dictation : VoiceMode.Command;
    }
}

public enum Intent { Dictation, Command, Ambiguous }

/// <summary>Decides what the first hands-free sentence is. It can suggest a route and nothing more.</summary>
public static class HandsFreeIntent
{
    public static Intent Classify(string text, FieldKind field, Func<string, bool> isApp)
    {
        string words = Grammar.Short(text).Folded();
        if (words.Length == 0) return Intent.Ambiguous;
        if (!words.StartsWith("hey porcelain", StringComparison.Ordinal) && words.Has(@"^(?:hi|hey|hello|dear|good morning|good afternoon|good evening|thanks|thank you)\b")) return Intent.Dictation;
        if (field != FieldKind.Text) return Intent.Command;
        if (words.Has(@"^(?:send me|send this|forward this|delete|remove|approve|pay|buy|publish|submit|tell me when|let me know|call me)\b")) return Intent.Ambiguous;
        // "Can we open the window" is a likely start to a message when a text field has focus.
        if (words.Has(@"^(?:i (?:want|need) you to |i(?:'d| would) like you to |(?:can|could|would) we |(?:do you )?mind )") && Grammar.Parse(text) is not null) return Intent.Ambiguous;
        var steps = Grammar.Negative(text) ? null : Grammar.Parse(text);
        if (steps is { Count: > 0 })
        {
            if (steps[0] is Step.Act { Action: DesktopAction.Open { Name: var name } }) return isApp(name) ? Intent.Command : Intent.Ambiguous;
            return steps[0] is Step.Ask ? Intent.Ambiguous : Intent.Command;
        }
        if (words.Find(@"^(?:open(?: up)?|launch|switch to|activate|bring up|go to) (.+?)(?:,? and |,? then |$)") is { } m)
            return !Grammar.Negative(text) && isApp(m.Groups[1].Value) ? Intent.Command : Intent.Ambiguous;
        if (words.Has(@"^(?:search (?:for|the web)|look up|how do i|how can i|help me|explain|summari[sz]e)\b")) return Intent.Command;
        if (words.Has(@"^(?:i|we|our|my|following up|just wanted|it was|it is|it's|the|this|that|there|he|she|they|you)\b")) return Intent.Dictation;
        return Intent.Ambiguous;
    }
}
