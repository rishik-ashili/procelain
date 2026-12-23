using Porcelain.Core;

namespace Porcelain.Tests;

public class DictationTests
{
    private static readonly DictationFormat Format = new() { Vocabulary = new("GitHub\nT three = T3\nSwiftUI") };

    [Theory]
    [InlineData("Hello comma Morgan question mark", "Hello, Morgan?")]
    [InlineData("Plan A, new paragraph Plan B, new line Monday.", "Plan A\n\nPlan B\nMonday.")]
    [InlineData("Thank you. New paragraph can you help question mark", "Thank you.\n\nCan you help?")]
    [InlineData("New line", "\n")]
    [InlineData("Friday at 3. You line. Can you come?", "Friday at 3.\nCan you come?")]
    [InlineData("Friday at 3. U line, can you come?", "Friday at 3.\ncan you come?")]
    [InlineData("Which bus do you line up for?", "Which bus do you line up for?")]
    [InlineData("I see you. You line up first.", "I see you. You line up first.")]
    [InlineData("What's new? New paragraph eBay customers.", "What's new?\n\neBay customers.")]
    [InlineData("We we can meet Tuesday, sorry, I mean Wednesday.", "We can meet Wednesday.")]
    [InlineData("Please, please send the list.", "Please send the list.")]
    [InlineData("Um, let's use t three and github.", "Let's use T3 and GitHub.")]
    [InlineData("Um, iPhone and, uh, Mac.", "iPhone and Mac.")]
    [InlineData("Meet Thursday at 3.30 in the afternoon.", "Meet Thursday at 3:30 in the afternoon.")]
    [InlineData("I want to buy five, actually, make that seven.", "I want to buy seven.")]
    [InlineData("Do not, actually, make that seven.", "Do not, actually, make that seven.")]
    [InlineData("Hey Josh, comma new paragraph are we still good for tomorrow question mark.", "Hey Josh,\n\nAre we still good for tomorrow?")]
    [InlineData("Delete the file and send it.", "Delete the file and send it.")]
    [InlineData("This is what I mean by safe.", "This is what I mean by safe.")]
    public void FormatsLikeCeramic(string heard, string written) => Assert.Equal(written, Format.Format(heard));

    [Fact]
    public void LeavesTextAloneWhenAsked() =>
        Assert.Equal("Um, yes comma stop.", new DictationFormat { Polish = false, SpokenPunctuation = false }.Format("Um, yes comma stop."));

    [Theory]
    [InlineData("world", 'o', null, " world")] [InlineData("world", ' ', 'x', "world ")] [InlineData(", ok", 'a', null, ", ok")]
    [InlineData("a", '(', null, "a")] [InlineData("\nnext", 'a', null, "\nnext")]
    public void JoinsWithSpaces(string text, char before, char? after, string result) => Assert.Equal(result, DictationFormat.Spaced(text, before, after));

    [Theory]
    [InlineData("Please pay $2.50 tomorrow.")] [InlineData("Send it to Dr. Smith.")] [InlineData("Check example.com later.")]
    public void ScratchThatRemovesOneSentence(string last)
    {
        var draft = new Draft();
        draft.Append("Keep this.");
        draft.Append(last);
        draft.RemoveSentence();
        Assert.Equal("Keep this.", draft.Text);
        draft.RemoveSentence();
        Assert.True(draft.Empty);
    }

    [Fact]
    public void DraftControlsAreWholePhrases()
    {
        Assert.Equal(SessionCommand.FinishWriting, SessionControl.Parse("Finish dictation.", true, false));
        Assert.Equal(SessionCommand.Scratch, SessionControl.Parse("Please scratch that.", true, false));
        Assert.Null(SessionControl.Parse("I said stop listening", true, false));
        Assert.Null(SessionControl.Parse("Open Notepad", true, false));
        Assert.Null(SessionControl.Parse("copy text", false, false));
        Assert.Equal(SessionCommand.CopyRecovered, SessionControl.Parse("copy text", false, true));
    }

    [Theory]
    [InlineData("Open Notepad and find my flight.", Intent.Command)]
    [InlineData("Open Notepad.", Intent.Command)]
    [InlineData("Click the blue button.", Intent.Command)]
    [InlineData("What is on my screen?", Intent.Command)]
    [InlineData("Hey Josh, open Notepad.", Intent.Dictation)]
    [InlineData("I wanted to follow up with you on the proposal.", Intent.Dictation)]
    [InlineData("Can you send me the report?", Intent.Ambiguous)]
    [InlineData("Open enrollment starts on Monday.", Intent.Ambiguous)]
    [InlineData("Can you open the door for me?", Intent.Ambiguous)]
    [InlineData("Please open the package and let me know what you think.", Intent.Ambiguous)]
    public void ChoosesARouteForTheFirstSentence(string words, Intent intent) =>
        Assert.Equal(intent, HandsFreeIntent.Classify(words, FieldKind.Text, name => AppNames.Clean(name).Folded() == "notepad"));

    [Fact]
    public void RoutesByWhatHasTheFocus()
    {
        Assert.Equal(VoiceMode.Dictation, Routing.Mode(Gesture.Hold, FieldKind.Text));
        Assert.Equal(VoiceMode.Command, Routing.Mode(Gesture.Hold, FieldKind.Other));
        Assert.Equal(VoiceMode.Command, Routing.Mode(Gesture.ExplicitCommand, FieldKind.Text));
        Assert.Throws<VoiceIssue>(() => Routing.Mode(Gesture.Hold, FieldKind.Protected));
        Assert.Throws<VoiceIssue>(() => Routing.Mode(Gesture.LockDictation, FieldKind.Other));
    }
}

public class GestureTests
{
    [Fact]
    public void HoldBeginsAndEnds()
    {
        var g = new VoiceGesture();
        g.Press(10);
        Assert.Null(g.Fire(10.1));
        Assert.Equal(GestureEvent.Begin, g.Fire(10.18));
        Assert.Equal(GestureEvent.End, g.Release(12));
    }

    [Fact]
    public void TwoQuickTapsStartHandsFree()
    {
        var g = new VoiceGesture();
        g.Press(1); Assert.Null(g.Release(1.08));
        g.Press(1.3); Assert.Equal(GestureEvent.HandsFree, g.Release(1.38));
        g.Press(5); Assert.Null(g.Release(5.08));
        g.Press(6); Assert.Null(g.Release(6.05));
    }

    [Fact]
    public void AnOrdinaryShortcutCancelsIt()
    {
        var g = new VoiceGesture();
        g.Press(1); g.Fire(1.2);
        Assert.Equal(GestureEvent.Abandon, g.Invalidate());
        Assert.Null(g.Release(1.4));
        g.Press(2); Assert.Null(g.Invalidate()); Assert.Null(g.Release(2.05));
        g.Press(2.2); Assert.Null(g.Release(2.25));
    }

    [Fact]
    public void EscapeTwiceIsAnEmergency()
    {
        var e = new EscapeGesture();
        Assert.False(e.Press(1)); Assert.True(e.Press(1.8)); Assert.False(e.Press(2)); Assert.False(e.Press(4));
    }
}

public class ApprovalTests
{
    private static Approval New() => new(new(ReviewKind.Quit, "Quit Word?"), now: 100, number: 42);

    [Theory]
    [InlineData("Confirm quit 42.")] [InlineData("confirm quit forty-two")] [InlineData("Confirm, quit four two")] [InlineData("confirm quit 4 2")]
    public void AcceptsThePhraseWithItsNumber(string words) => Assert.True(New().Accepts(words, 101, 103));

    [Theory]
    [InlineData("yes")] [InlineData("confirm quit")] [InlineData("confirm quit 43")] [InlineData("confirm click 42")] [InlineData("please confirm quit 42 now")]
    public void AcceptsNothingElse(string words) => Assert.False(New().Accepts(words, 101, 103));

    [Fact]
    public void IgnoresOldSpeechAndExpires()
    {
        Assert.False(New().Accepts("confirm quit 42", 99.9, 101));
        Assert.False(New().Accepts("confirm quit 42", 189, 191));
        Assert.DoesNotContain("confirm quit 42", New().Spoken.Folded());
    }
}

public class ControlTests
{
    private static ControlInfo C(int id, string name, string role = "button", double x = 0, double y = 0, bool enabled = true, double w = 80, double h = 24) =>
        new(id, name, role, new(x, y, w, h), enabled);

    [Fact]
    public void PrefersTheBestKindOfMatch()
    {
        ControlInfo[] all = [C(1, "Save As…"), C(2, "Save", y: 40), C(3, "Autosave", y: 80), C(4, "Undo Ctrl+Z", "menu item", y: 120)];
        Assert.Equal(2, Assert.IsType<ControlMatch.Found>(ControlLabel.Match("save", all)).Control.Id);
        Assert.Equal(1, Assert.IsType<ControlMatch.Found>(ControlLabel.Match("save as", all)).Control.Id);
        Assert.Equal(4, Assert.IsType<ControlMatch.Found>(ControlLabel.Match("undo", all)).Control.Id);
        Assert.IsType<ControlMatch.None>(ControlLabel.Match("print", all));
    }

    [Fact]
    public void UsesTheKindOfControl()
    {
        ControlInfo[] all = [C(1, "Search"), C(2, "Search", "edit", y: 40), C(3, "Home", "tab", y: 80), C(4, "Home", "link", y: 120)];
        Assert.Equal(2, Assert.IsType<ControlMatch.Found>(ControlLabel.Match("search box", all)).Control.Id);
        Assert.Equal(3, Assert.IsType<ControlMatch.Found>(ControlLabel.Match("home tab", all)).Control.Id);
        Assert.Equal(2, Assert.IsType<ControlMatch.Several>(ControlLabel.Match("home", all)).Controls.Count);
    }

    [Fact]
    public void AButtonAndItsTextAreOneTarget()
    {
        ControlInfo[] all = [C(1, "Next"), C(2, "Next", "text", 10, 4, w: 40, h: 14)];
        Assert.Equal(1, Assert.IsType<ControlMatch.Found>(ControlLabel.Match("next", all)).Control.Id);
    }

    [Fact]
    public void CountsInReadingOrder()
    {
        ControlInfo[] all = [C(1, "Reply", y: 200), C(2, "Reply", y: 10), C(3, "Reply", x: 200, y: 11)];
        Assert.Equal(3, Assert.IsType<ControlMatch.Found>(ControlLabel.Match("reply", all, 2)).Control.Id);
        Assert.Equal(1, Assert.IsType<ControlMatch.Found>(ControlLabel.Match("reply", all, -1)).Control.Id);
        Assert.IsType<ControlMatch.None>(ControlLabel.Match("reply", all, 4));
        Assert.IsType<ControlMatch.Disabled>(ControlLabel.Match("go", [C(1, "Go", enabled: false)]));
    }

    [Theory]
    [InlineData("Send")] [InlineData("Confirm payment")] [InlineData("Delete")] [InlineData("Pay now")] [InlineData("Post")] [InlineData("Sign out")]
    [InlineData("Buy")] [InlineData("Submit")] [InlineData("Install")] [InlineData("Place order")] [InlineData("Restart")]
    public void RiskyButtonsNeedReview(string label) => Assert.True(ControlLabel.NeedsReview(C(1, label)));

    [Theory]
    [InlineData("Next page", "button")] [InlineData("Search", "button")] [InlineData("Settings", "button")] [InlineData("Send feedback about", "edit")]
    public void OrdinaryOnesDoNot(string label, string role) => Assert.False(ControlLabel.NeedsReview(C(1, label, role)));

    [Fact]
    public void NeverSpeaksSecrets()
    {
        string text = ScreenText.Presentable("Welcome back\nPassword: hunter2\nCard 4111 1111 1111 1111\nkey sk-ant" + "-abc123def456ghi789jkl012mno\nSee you soon");
        Assert.Equal("Welcome back See you soon", text);
    }
}

public class SettingsTests
{
    [Fact]
    public void SurvivesABrokenFile()
    {
        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName(), "settings.json");
        new Settings { Brain = BrainKind.Claude, Polish = false }.Save(path);
        Assert.Equal((BrainKind.Claude, false), (Settings.Load(path).Brain, Settings.Load(path).Polish));
        File.WriteAllText(path, "{ not json");
        Assert.Equal(BrainKind.Off, Settings.Load(path).Brain);
        Assert.True(File.Exists(path + ".unreadable"));
        Directory.Delete(Path.GetDirectoryName(path)!, true);
    }
}
