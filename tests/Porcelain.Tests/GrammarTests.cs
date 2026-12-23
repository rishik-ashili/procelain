using Porcelain.Core;
using static Porcelain.Core.DesktopAction;

namespace Porcelain.Tests;

public class GrammarTests
{
    private static DesktopAction? Single(string words) => Grammar.Parse(words) is [Step.Act act] ? act.Action : null;

    [Theory]
    [InlineData("Could you open Notepad on my computer?", "Notepad")]
    [InlineData("Switch to Word on this PC.", "Word")]
    [InlineData("Okay, can you uh open Spotify please", "Spotify")]
    [InlineData("Bring Excel to the front.", "Excel")]
    [InlineData("Would you mind opening the Calculator app?", "Calculator")]
    [InlineData("launch visual studio code", "visual studio code")]
    [InlineData("Hey Porcelain, open Paint", "Paint")]
    [InlineData("Go to Settings", "Settings")]
    [InlineData("Open Deer Park", "Deer Park")]
    public void OpensApps(string words, string name) => Assert.Equal(new Open(name), Single(words));

    [Fact]
    public void OpensInFullScreen() => Assert.Equal(new Open("Netflix", true), Single("Open Netflix in full screen"));

    [Theory]
    [InlineData("Quit Safari", "Safari")]
    [InlineData("close Google Chrome", "Google Chrome")]
    [InlineData("Would you mind closing the Notepad app", "Notepad")]
    [InlineData("Quitnotepad.", "notepad")]
    public void QuitsNamedApps(string words, string name) => Assert.Equal(new Quit(name), Single(words));

    [Theory]
    [InlineData("quit everything")]
    [InlineData("quit all apps")]
    [InlineData("quiteverything")]
    [InlineData("Don't open Notepad.")]
    [InlineData("never send that")]
    public void AsksInsteadOfActing(string words) => Assert.IsType<Step.Ask>(Assert.Single(Grammar.Parse(words)!));

    [Fact]
    public void MisheardGridStillOpensIt() => Assert.Equal(new Grid(true), Single("Chow Grid"));

    [Theory]
    [InlineData("Opening."), InlineData("Closed"), InlineData("So what")]
    public void OrdinaryWordsAreNotSplitIntoCommands(string words) => Assert.Null(Grammar.Parse(words));

    [Theory]
    [InlineData("Type Open Notepad on my computer.", "Open Notepad on my computer.")]
    [InlineData("Type quit Safari", "quit Safari")]
    [InlineData("Type lock my screen.", "lock my screen.")]
    [InlineData("Please type don't forget the milk!", "don't forget the milk!")]
    [InlineData("type salt and pepper, then stir", "salt and pepper, then stir")]
    public void TypedWordsAreNeverCommands(string words, string text) => Assert.Equal(new Insert(text), Single(words));

    [Fact]
    public void TypingCanEndWithEnter()
    {
        var steps = Grammar.Parse("type hello world and press enter")!;
        Assert.Equal(new Insert("hello world"), ((Step.Act)steps[0]).Action);
        Assert.Equal(0x0D, ((Key)((Step.Act)steps[1]).Action).Chord.Code);
        Assert.Equal(2, steps.Count);
    }

    [Theory]
    [InlineData("Open Notepad and type hello there", 2)]
    [InlineData("open Notepad, maximize it, and then type buy milk", 3)]
    [InlineData("open notepad and type hello world and press enter", 3)]
    [InlineData("mute the sound and lock my computer", 2)]
    [InlineData("scroll down then click Next", 2)]
    [InlineData("Open Chrome. Go to youtube.com", 2)]
    public void SplitsRequestsItFullyUnderstands(string words, int count) => Assert.Equal(count, Grammar.Parse(words)!.Count);

    [Theory]
    [InlineData("Open Notepad and write my cousin a poem about the sea")]
    [InlineData("Open Safari and find my flight")]
    [InlineData("Open Deer and send a message.")]
    [InlineData("Move two desktops left")]
    [InlineData("Summarize the last three emails and reply to the first")]
    [InlineData("make this paragraph friendlier")]
    [InlineData("the meeting is at three")]
    public void LeavesTheRestToAPlannerAsAWhole(string words) => Assert.Null(Grammar.Parse(words));

    [Theory]
    [InlineData("Click Save", "Save", null)]
    [InlineData("click on the Sign in button", "Sign in button", null)]
    [InlineData("press Continue", "Continue", null)]
    [InlineData("click the second Reply", "Reply", 2)]
    [InlineData("click the last Download link", "Download link", -1)]
    public void ClicksByName(string words, string label, int? index) =>
        Assert.Equal(new Click(new TargetChoice { Label = label, Index = index }), Single(words));

    [Fact]
    public void OtherWaysToPointAtThings()
    {
        Assert.Equal(new Click(new() { Pointer = true }), Single("click that"));
        Assert.Equal(new Click(new() { Pointer = true }, ClickKind.RightClick), Single("right click"));
        Assert.Equal(new Click(new() { Number = 23 }), Single("click twenty three"));
        Assert.Equal(new Click(new() { Number = 7 }, ClickKind.DoubleClick), Single("double click number 7"));
        Assert.Equal(new Click(new() { Grid = [5, 9] }), Single("click grid five nine"));
        Assert.Equal(new Click(new() { Label = "Settings" }, ClickKind.Point), Single("show me where to click Settings"));
        Assert.Equal(new Numbers(true), Single("show numbers"));
        Assert.Equal((150d, 150d), TargetChoice.Center([5], 0, 0, 300, 300));
    }

    [Theory]
    [InlineData("press enter", 0x0D, Modifiers.None)]
    [InlineData("press control shift t", 'T', Modifiers.Control | Modifiers.Shift)]
    [InlineData("hit alt f4", 0x73, Modifiers.Alt)]
    [InlineData("press ctrl+s", 'S', Modifiers.Control)]
    [InlineData("press the down arrow", 0x28, Modifiers.None)]
    [InlineData("new tab", 'T', Modifiers.Control)]
    [InlineData("go back", 0x25, Modifiers.Alt)]
    [InlineData("select all", 'A', Modifiers.Control)]
    [InlineData("undo that", 'Z', Modifiers.Control)]
    [InlineData("save the document", 'S', Modifiers.Control)]
    [InlineData("open the start menu", 0, Modifiers.Windows)]
    [InlineData("take a screenshot", 'S', Modifiers.Windows | Modifiers.Shift)]
    public void PressesKeys(string words, int code, Modifiers modifiers)
    {
        var chord = Assert.IsType<Key>(Single(words)).Chord;
        Assert.Equal((code, modifiers), (chord.Code, chord.Modifiers));
    }

    [Theory]
    [InlineData("minimize this window", WindowCommand.Minimize)]
    [InlineData("Maximise the window", WindowCommand.Maximize)]
    [InlineData("close this", WindowCommand.Close)]
    [InlineData("snap this window to the left", WindowCommand.SnapLeft)]
    [InlineData("move the window to the right side of the screen", WindowCommand.SnapRight)]
    [InlineData("Make this window full screen.", WindowCommand.FullScreen)]
    [InlineData("exit full screen", WindowCommand.ExitFullScreen)]
    [InlineData("show desktop", WindowCommand.ShowDesktop)]
    [InlineData("next desktop", WindowCommand.NextDesktop)]
    [InlineData("Go to the left desktop", WindowCommand.PreviousDesktop)]
    [InlineData("switch windows", WindowCommand.SwitchWindow)]
    public void ControlsWindows(string words, WindowCommand command) => Assert.Equal(new Window(command), Single(words));

    [Theory]
    [InlineData("pause the music", MediaCommand.Pause)]
    [InlineData("put some music on", MediaCommand.Play)]
    [InlineData("next song", MediaCommand.Next)]
    [InlineData("turn the volume up a lot", MediaCommand.VolumeUp)]
    [InlineData("turn it down a bit", MediaCommand.VolumeDown)]
    [InlineData("mute", MediaCommand.Mute)]
    public void ControlsMedia(string words, MediaCommand command) => Assert.Equal(command, Assert.IsType<Media>(Single(words)).Command);

    [Theory]
    [InlineData("What's on my screen?", ReadTarget.Overview)]
    [InlineData("what am I looking at", ReadTarget.Overview)]
    [InlineData("Read this page to me", ReadTarget.Page)]
    [InlineData("read everything", ReadTarget.Page)]
    [InlineData("read it out loud", ReadTarget.Page)]
    [InlineData("read the selected text", ReadTarget.Selection)]
    [InlineData("read what I wrote", ReadTarget.Field)]
    [InlineData("read my clipboard", ReadTarget.Clipboard)]
    public void ReadsTheScreen(string words, ReadTarget target) => Assert.Equal(new Read(target), Single(words));

    [Theory]
    [InlineData("scroll down", Direction.Down, ScrollSize.Normal)]
    [InlineData("scroll up a little", Direction.Up, ScrollSize.Little)]
    [InlineData("scroll to the bottom", Direction.Down, ScrollSize.End)]
    [InlineData("page down", Direction.Down, ScrollSize.Lot)]
    public void Scrolls(string words, Direction direction, ScrollSize size) => Assert.Equal(new Scroll(direction, size), Single(words));

    [Fact]
    public void UsesTheWeb()
    {
        Assert.Equal(new Search("cheap flights to Rome"), Single("search for cheap flights to Rome"));
        Assert.Equal(new Search("lo-fi beats", "YouTube"), Single("search YouTube for lo-fi beats"));
        Assert.Equal(new Search("usb hubs", "Amazon"), Single("Search for usb hubs on Amazon"));
        Assert.Equal(new Search("things not to do in Paris"), Single("Search for things not to do in Paris"));
        Assert.Equal(new Visit("https://example.com/"), Single("go to example dot com"));
        Assert.Equal(new Visit("https://news.ycombinator.com/"), Single("Open news.ycombinator.com"));
        Assert.Null(Grammar.SiteAddress("https://user:pass@example.com"));
        Assert.Null(Grammar.SiteAddress("file:///c:/windows"));
        Assert.Equal("https://www.youtube.com/results?search_query=a%26b", Sites.SearchUrl("a&b", "youtube", "Bing"));
        Assert.Equal("https://www.bing.com/search?q=x", Sites.SearchUrl("x", "", "Bing"));
    }

    [Theory]
    [InlineData("stop", true, false)]
    [InlineData("Stop listening.", true, false)]
    [InlineData("Okay, stop talking", true, false)]
    [InlineData("cancel that", false, true)]
    [InlineData("No, never mind", false, true)]
    [InlineData("I said stop listening to him", false, false)]
    [InlineData("stop the car", false, false)]
    [InlineData("cancel my subscription to the paper", false, false)]
    public void OnlyWholePhrasesStopOrCancel(string words, bool stop, bool cancel)
    {
        Assert.Equal(stop, Grammar.Stop(words));
        Assert.Equal(cancel, Grammar.Cancel(words));
    }

    [Theory]
    [InlineData("twenty three", 23)] [InlineData("one hundred and five", 105)] [InlineData("7th", 7)] [InlineData("ninety", 90)]
    [InlineData("a hundred", 100)] [InlineData("last", -1)] [InlineData("Twenty-one.", 21)] [InlineData("okay", null)] [InlineData("twenty twenty", null)]
    public void ReadsNumbers(string words, int? value) => Assert.Equal(value, Grammar.Number(words));

    [Fact]
    public void RefusesHiddenCharacters() => Assert.Null(Grammar.Parse("open Note\u202Epad"));
}

public class AppNameTests
{
    private static readonly AppEntry[] Apps = new[]
    {
        "Google Chrome", "Microsoft Edge", "Visual Studio Code", "Visual Studio 2026", "Notepad", "Notepad++", "Word", "File Explorer",
        "Calculator", "Settings", "Spotify", "Slack", "Outlook (new)", "Uninstall Spotify", "Adobe Photoshop 2026", "Terminal",
    }.Select(n => new AppEntry(n, n)).ToArray();

    [Theory]
    [InlineData("chrome", "Google Chrome")]
    [InlineData("VS Code", "Visual Studio Code")]
    [InlineData("files", "File Explorer")]
    [InlineData("note pad", "Notepad")]
    [InlineData("the calculator app", "Calculator")]
    [InlineData("photoshop", "Adobe Photoshop 2026")]
    [InlineData("Spotifi", "Spotify")]
    [InlineData("calculater", "Calculator")]
    [InlineData("my email", "Outlook (new)")]
    [InlineData("spotify", "Spotify")]
    public void FindsTheApp(string spoken, string name) => Assert.Equal(name, Assert.IsType<AppMatch.Found>(AppNames.Match(spoken, Apps)).App.Name);

    [Fact]
    public void AsksWhenTwoFit() => Assert.Equal(2, Assert.IsType<AppMatch.Several>(AppNames.Match("visual studio", Apps)).Names.Count);

    [Theory]
    [InlineData("slick deals")] [InlineData("Teams")] [InlineData("enrollment")] [InlineData("wood")]
    public void DoesNotGuess(string spoken) => Assert.IsType<AppMatch.None>(AppNames.Match(spoken, Apps));
}
