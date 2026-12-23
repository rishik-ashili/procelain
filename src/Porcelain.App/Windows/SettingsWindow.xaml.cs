using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Porcelain.Core;
using Porcelain.Engine;

namespace Porcelain.App;

/// <summary>Setup and settings in one window. Every change applies at once.</summary>
internal sealed partial class SettingsWindow : Window
{
    private readonly Controller app;
    private readonly Dictionary<string, Action> pages;
    private readonly List<Action> refresh = [];
    private readonly List<Action> leave = [];
    private bool building;

    private Settings S => app.Settings;

    public SettingsWindow(Controller controller)
    {
        app = controller;
        InitializeComponent();
        pages = new() { ["Start"] = Start, ["Voice"] = Voice, ["Dictation"] = Dictation, ["Assistant"] = AssistantPage, ["Control"] = ControlPage, ["What to say"] = Phrases, ["About"] = About };
        foreach (string name in pages.Keys) Pages.Items.Add(new ListBoxItem { Content = name });
        Pages.SelectionChanged += (_, _) => { if (Pages.SelectedItem is ListBoxItem { Content: string name }) Open(name); };
        app.Downloads.Changed += Update;
        app.BrainStatusChanged += Update;
        app.SettingsChanged += Update;
        Closed += (_, _) =>
        {
            app.Downloads.Changed -= Update;
            app.BrainStatusChanged -= Update;
            app.SettingsChanged -= Update;
            Leave();
        };
        Pages.SelectedIndex = 0;
    }

    public void Go(string page) => Pages.SelectedIndex = pages.Keys.ToList().IndexOf(page);

    private void Leave() { leave.ForEach(a => a()); leave.Clear(); refresh.Clear(); }

    private void Open(string name)
    {
        Leave();
        building = true;
        Page.Children.Clear();
        Scroll.ScrollToTop();
        pages[name]();
        building = false;
        Update();
    }

    private void Update() { building = true; foreach (var action in refresh.ToArray()) action(); building = false; }

    /// <summary>Rebuilds the page after a choice that changes which rows it needs.</summary>
    private void Again() => Dispatcher.BeginInvoke(() => { if (Pages.SelectedItem is ListBoxItem { Content: string name }) { double at = Scroll.VerticalOffset; Open(name); Scroll.ScrollToVerticalOffset(at); } });

    // MARK: Pieces of a page

    private static TextBlock Words(string text, double size = 13.5, string colour = "Muted", bool bold = false)
    {
        var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
        t.SetResourceReference(TextBlock.ForegroundProperty, colour);
        return t;
    }

    private void PageTitle(string text, string about = "")
    {
        var title = Words(text, 24, "Ink", bold: true);
        title.SetResourceReference(TextBlock.FontFamilyProperty, "Display");
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
        Page.Children.Add(title);
        if (about.Length > 0) { var t = Words(about, 14); t.Margin = new(0, 6, 0, 0); Page.Children.Add(t); }
        Page.Children.Add(new Border { Height = 14 });
    }

    private void Heading(string text)
    {
        var t = Words(text, 15.5, "Ink", bold: true);
        t.Margin = new(0, 22, 0, 2);
        AutomationProperties.SetHeadingLevel(t, AutomationHeadingLevel.Level2);
        Page.Children.Add(t);
    }

    private void Row(string title, string about, FrameworkElement control, bool below = false)
    {
        AutomationProperties.SetName(control, title);
        if (about.Length > 0) AutomationProperties.SetHelpText(control, about);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 20, 0) };
        text.Children.Add(Words(title, 14, "Ink"));
        if (about.Length > 0) { var t = Words(about, 12.5); t.Margin = new(0, 2, 0, 0); text.Children.Add(t); }
        var row = new Grid { Margin = new(0, 12, 0, 12) };
        if (below)
        {
            row.RowDefinitions.Add(new() { Height = GridLength.Auto });
            row.RowDefinitions.Add(new());
            control.Margin = new(0, 8, 0, 0);
            Grid.SetRow(control, 1);
        }
        else
        {
            row.ColumnDefinitions.Add(new());
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            Grid.SetColumn(control, 1);
            control.VerticalAlignment = VerticalAlignment.Center;
        }
        row.Children.Add(text);
        row.Children.Add(control);
        var border = new Border { BorderThickness = new(0, 0, 0, 1), Child = row };
        border.SetResourceReference(Border.BorderBrushProperty, "Line");
        Page.Children.Add(border);
    }

    private void Switch(string title, string about, Func<Settings, bool> get, Func<Settings, bool, Settings> set)
    {
        var box = new CheckBox { MinWidth = 0, IsChecked = get(S) };
        box.Click += (_, _) => app.Change(s => set(s, box.IsChecked == true));
        refresh.Add(() => box.IsChecked = get(S));
        Row(title, about, box);
    }

    private void Choice<T>(string title, string about, IReadOnlyList<(T Value, string Name)> options, Func<Settings, T> get, Func<Settings, T, Settings> set, bool rebuild = false)
    {
        var box = new ComboBox { MinWidth = 210, MaxWidth = 280 };
        foreach (var (_, name) in options) box.Items.Add(name);
        void Pick() => box.SelectedIndex = Math.Max(0, options.ToList().FindIndex(o => EqualityComparer<T>.Default.Equals(o.Value, get(S))));
        Pick();
        refresh.Add(Pick);
        box.SelectionChanged += (_, _) =>
        {
            if (building || box.SelectedIndex < 0) return;
            app.Change(s => set(s, options[box.SelectedIndex].Value));
            if (rebuild) Again();
        };
        Row(title, about, box);
    }

    private void Entry(string title, string about, Func<Settings, string> get, Func<Settings, string, Settings> set, int lines = 1)
    {
        var box = new TextBox { Text = get(S), Width = lines > 1 ? double.NaN : 280, AcceptsReturn = lines > 1, MinHeight = lines > 1 ? lines * 20 : 0, VerticalScrollBarVisibility = lines > 1 ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled, MaxHeight = 260 };
        void Keep() { if (box.Text.ReplaceLineEndings("\n") != get(S)) app.Change(s => set(s, box.Text.ReplaceLineEndings("\n"))); }
        box.LostKeyboardFocus += (_, _) => Keep();
        leave.Add(Keep);
        Row(title, about, box, below: lines > 1);
    }

    private void Key(string title, string about, string name)
    {
        var box = new PasswordBox { Width = 200 };
        var state = Words("", 12.5);
        void Show() => state.Text = Secrets.Read(name) is { Length: > 0 } ? "Saved. Enter a new one to replace it." : "None saved.";
        var save = new Button { Content = "Save", Margin = new(8, 0, 0, 0) };
        // An empty box would erase the saved key, so the button says so.
        void Label() { bool saved = Secrets.Read(name) is { Length: > 0 }, typed = box.Password.Trim().Length > 0; save.Content = saved && !typed ? "Remove" : "Save"; save.IsEnabled = saved || typed; }
        void Save()
        {
            bool typed = box.Password.Trim().Length > 0;
            Secrets.Write(name, box.Password);
            box.Clear(); Show(); Label();
            app.LoadBrain();
            if (typed) _ = app.TestBrainAsync();
        }
        save.Click += (_, _) => Save();
        box.PasswordChanged += (_, _) => Label();
        box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter && box.Password.Trim().Length > 0) Save(); };
        Show();
        Label();
        var line = new StackPanel { Orientation = Orientation.Horizontal, Children = { box, save } };
        AutomationProperties.SetName(box, title);
        Row(title, about, new StackPanel { Children = { line, state } });
    }

    private WrapPanel Buttons(params (string Name, Action Click)[] buttons)
    {
        var line = new WrapPanel { Margin = new(0, 14, 0, 0) };
        foreach (var (name, click) in buttons)
        {
            var b = new Button { Content = name, Margin = new(0, 0, 10, 8), Padding = new(16, 7, 16, 7) };
            b.Click += (_, _) => click();
            line.Children.Add(b);
        }
        Page.Children.Add(line);
        return line;
    }

    private void Model(ModelPack pack)
    {
        var state = Words("", 12.5);
        state.TextAlignment = TextAlignment.Right;
        var bar = new ProgressBar { Width = 200, Height = 6, Maximum = 1, Margin = new(0, 0, 0, 6) };
        var button = new Button { MinWidth = 110, HorizontalAlignment = HorizontalAlignment.Right };
        AutomationProperties.SetName(bar, "Download progress");
        void Show()
        {
            double? running = app.Downloads.Progress(pack);
            bool ready = app.Store.Ready(pack);
            bar.Visibility = running is null ? Visibility.Collapsed : Visibility.Visible;
            bar.Value = running ?? 0;
            button.Content = running is not null ? "Pause" : ready ? "Delete" : "Download";
            state.Text = app.Downloads.Problem(pack) ?? (running is { } r ? r >= 1 ? "Checking the file…" : $"{r * 100:0}% of {pack.Size / 1e9:0.0} GB" : ready ? "Ready to use." : $"{pack.Size / 1e9:0.0} GB, kept on this PC.");
            state.SetResourceReference(TextBlock.ForegroundProperty, app.Downloads.Problem(pack) is null ? "Muted" : "Alarm");
        }
        button.Click += (_, _) =>
        {
            if (app.Downloads.Progress(pack) is not null) { app.Downloads.Cancel(pack); return; }
            if (!app.Store.Ready(pack)) { app.Downloads.Start(pack); return; }
            if (MessageBox.Show(this, $"Delete this model? It frees {pack.Size / 1e9:0.0} GB. You can download it again later.", "Delete model", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            app.Reload(pack, forget: true);
            _ = DeleteAsync();
        };
        async Task DeleteAsync()
        {
            // Windows keeps the file in use until the model has closed.
            for (int i = 0; ; i++)
            {
                try { app.Store.Delete(pack); break; }
                catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
                {
                    if (i == 20) { MessageBox.Show(this, "The model is still in use. Restart Porcelain and try again.", "Delete model"); break; }
                    await Task.Delay(500);
                }
            }
            Update();
        }
        refresh.Add(Show);
        Show();
        Row(pack.Title, $"{pack.About} {pack.Credit}.", new StackPanel { Width = 200, Children = { bar, button, new Border { Height = 5 }, state } });
    }

    // MARK: Pages

    private string Keys => S.HoldKeys switch { HoldKeys.ControlAlt => "Ctrl + Alt", HoldKeys.ControlWindows => "Ctrl + Windows", _ => "right Ctrl" };

    private void Start()
    {
        PageTitle("Control this PC with your voice", "Three steps, and the last one is optional. Speech is turned into words on this PC and is never sent anywhere.");
        Heading("1. Get a speech model");
        LanguageChoice();
        Heading("2. Check the microphone");
        Microphone();
        Heading("3. Choose an assistant (optional)");
        Page.Children.Add(Spaced(Words("Without one, Porcelain follows its own list of commands. With one, you can ask in your own words, like “find the cheapest flight on this page and tell me about it”.")));
        Buttons(("Choose an assistant", () => Go("Assistant")));
        Heading("Then try it");
        Page.Children.Add(Spaced(Words($"Hold {Keys} and speak, then let go. In a text field your words are typed. Anywhere else they are a command: “open Notepad”, “what’s on my screen”, “show numbers”.\n\nPress {Keys} twice quickly to talk hands-free. Press Esc twice to stop everything.", 14, "Ink")));
        Buttons(("See what you can say", () => Go("What to say")), ("Type a command", app.OpenCommandBox));
        if (!S.SetupDone && app.CanHear) app.Change(s => s with { SetupDone = true });
    }

    private static FrameworkElement Spaced(FrameworkElement e) { e.Margin = new(0, 6, 0, 6); return e; }

    private void LanguageChoice()
    {
        Choice("Language you speak", "", Catalog.Speech.Select(p => (p.Id, p.Title)).ToList(), s => s.SpeechModel, (s, v) => s with { SpeechModel = v }, rebuild: true);
        Model(app.SpeechPack);
    }

    private void Microphone()
    {
        Choice("Microphone", "Porcelain listens only while you hold the voice keys, talk hands-free or answer a question.", [("", "Windows default"), .. Microphones()], s => s.Microphone, (s, v) => s with { Microphone = v });
        var meter = new ProgressBar { Width = 210, Height = 6, Maximum = 1 };
        void Level(double level) => meter.Value = Math.Clamp(Math.Sqrt(level) * 3, 0, 1);
        app.Level += Level;
        leave.Add(() => app.Level -= Level);
        Row("Level", $"Hold {Keys} and say something. The bar should move.", meter);
    }

    private static IEnumerable<(string, string)> Microphones() => App.Microphones.Select(m => (m.Id, m.Name));

    private void Voice()
    {
        PageTitle("Voice");
        Choice("Voice keys", "Hold to talk. Press twice for hands-free. Add C to give a command inside a text field, D to keep dictating after you let go, or K to type a command.",
            [(HoldKeys.ControlAlt, "Ctrl + Alt"), (HoldKeys.ControlWindows, "Ctrl + Windows"), (HoldKeys.RightControl, "Right Ctrl")], s => s.HoldKeys, (s, v) => s with { HoldKeys = v });
        Microphone();
        Heading("Speech model");
        LanguageChoice();
        Heading("Answers");
        Switch("Speak answers aloud", "Answers always appear on screen too.", s => s.SpeakAnswers, (s, v) => s with { SpeakAnswers = v });
        Choice("Voice", "These come from Windows. You can add more in Settings › Time & language › Speech.", [("", "Windows default"), .. Speaker.Voices().Select(v => (v, v))], s => s.Voice, (s, v) => s with { Voice = v });
        Choice("Speed", "", [(0.9, "Slow"), (1.1, "Normal"), (1.4, "Fast"), (1.8, "Very fast")], s => s.VoiceRate, (s, v) => s with { VoiceRate = v });
        Switch("Play a sound when listening starts and ends", "", s => s.Sounds, (s, v) => s with { Sounds = v });
    }

    private void Dictation()
    {
        PageTitle("Dictation");
        Switch("Tidy up what I say", "Leaves out “um”, repeated words and corrections like “no, I mean”.", s => s.Polish, (s, v) => s with { Polish = v });
        Switch("Spoken punctuation", "“Comma”, “question mark” and “new line” become the real thing.", s => s.SpokenPunctuation, (s, v) => s with { SpokenPunctuation = v });
        Switch("Type in terminals", "Off by default, because a wrong word in a terminal can do harm. Porcelain never presses Enter there by itself.", s => s.TypeInTerminals, (s, v) => s with { TypeInTerminals = v });
        Entry("Words to spell your way", "One on each line. To correct a word that is often misheard, write “heard = spelling”, like “cooper netties = Kubernetes”.", s => s.Vocabulary, (s, v) => s with { Vocabulary = v }, lines: 9);
    }

    private void AssistantPage()
    {
        PageTitle("Assistant", "It plans requests that aren’t on the list of commands. It can only use the same actions you can ask for, and anything that sends, deletes, buys or publishes still waits for your approval.");
        Choice("Assistant", "", [(BrainKind.Off, "Off"), (BrainKind.BuiltIn, "Built in, on this PC"), (BrainKind.Gemini, "Gemini, online"), (BrainKind.Server, "Ollama, LM Studio or a server"), (BrainKind.Claude, "Claude, online")], s => s.Brain, (s, v) => s with { Brain = v }, rebuild: true);
        var status = Words("", 13);
        refresh.Add(() => { status.Text = app.BrainStatus; status.Visibility = app.BrainStatus.Length > 0 ? Visibility.Visible : Visibility.Collapsed; });
        Page.Children.Add(Spaced(status));
        if (S.Brain is BrainKind.Gemini or BrainKind.Claude or BrainKind.Server) Buttons(("Test", () => _ = app.TestBrainAsync()));
        if (S.Brain == BrainKind.BuiltIn)
        {
            var retry = Buttons(("Try again", () => app.LoadBrain()), ("Show the log", () => Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{Log.File}\"") { UseShellExecute = true })?.Dispose()));
            refresh.Add(() => retry.Visibility = app.BrainFailed ? Visibility.Visible : Visibility.Collapsed);
        }
        switch (S.Brain)
        {
            case BrainKind.BuiltIn:
                Choice("Model", "", Catalog.Assistants.Select(p => (p.Id, p.Title)).ToList(), s => s.AssistantModel, (s, v) => s with { AssistantModel = v }, rebuild: true);
                Model(app.AssistantPack);
                Switch("Use the graphics card", "Much faster on most PCs. Turn it off if the assistant crashes. Applies after a restart.", s => s.UseGraphicsCard, (s, v) => s with { UseGraphicsCard = v });
                break;
            case BrainKind.Server:
                Entry("Address", "Any server that speaks the OpenAI chat format.", s => s.ServerUrl, (s, v) => s with { ServerUrl = v.Trim() });
                Entry("Model", "Its exact name on the server.", s => s.ServerModel, (s, v) => s with { ServerModel = v.Trim() });
                Key("Key", "Only if the server needs one.", "server");
                break;
            case BrainKind.Gemini:
                Key("API key", "Make one for free at aistudio.google.com/apikey. Windows encrypts it, and only Google gets it.", "gemini");
                Entry("Model", "Google now answers gemini-3.7-flash with its replacement, Gemini 3.8 Flash.", s => s.GeminiModel, (s, v) => s with { GeminiModel = GeminiModel.Tidy(v) });
                break;
            case BrainKind.Claude:
                Entry("Model", "Claude Opus 5.6 needs 30-day data retention on your Anthropic account.", s => s.ClaudeModel, (s, v) => s with { ClaudeModel = v.Trim() });
                Key("API key", "Leave this empty if you signed in with “ant auth login” or set ANTHROPIC_API_KEY.", "claude");
                break;
        }
        if (S.Brain is BrainKind.Server or BrainKind.Claude or BrainKind.Gemini)
        {
            Heading("What may leave this PC");
            Page.Children.Add(Spaced(Words(S.Brain == BrainKind.Gemini
                ? "Your request, and the ones just before it, are always sent to Google. With a free key, Google may use what is sent to improve its products, and people may read it. Don’t share private or confidential windows with a free key."
                : "Your request, and the ones just before it, are always sent. A server on this PC gets the window as well, because nothing leaves the PC.")));
            Switch("Send the names of controls and the text in the window", "Without this an online assistant can’t see what is on your screen. Password fields and password managers are never included.", s => s.ShareWindowOnline, (s, v) => s with { ShareWindowOnline = v });
            Switch("Send a picture of the window when names and text aren’t enough", "", s => s.SharePictureOnline, (s, v) => s with { SharePictureOnline = v });
        }
        if (S.Brain != BrainKind.BuiltIn && Catalog.Assistants.Where(app.Store.Ready).ToList() is { Count: > 0 } unused)
        {
            Heading("On this PC but not in use");
            foreach (var pack in unused) Model(pack);
        }
        Heading("Finding things by looking");
        Switch("Use the pointing model", "Finds unlabelled buttons in a picture of the window. It is often wrong, so it always shows you the place and asks first.", s => s.UsePointingModel, (s, v) => s with { UsePointingModel = v });
        Model(Catalog.Pointer);
    }

    private void ControlPage()
    {
        PageTitle("Control");
        Switch("Ask before every action", "Normally Porcelain asks only before it closes an app or presses something like Send, Delete or Buy.", s => s.AskBeforeEveryAction, (s, v) => s with { AskBeforeEveryAction = v });
        Switch("Guide mode", "Porcelain points and explains, and never clicks or types.", s => s.GuideOnly, (s, v) => s with { GuideOnly = v });
        Entry("Only control this app", "The name of its program file, like “winword”. Leave it empty for all apps.", s => s.OnlyApp, (s, v) => s with { OnlyApp = v.Trim().Sub(@"\.exe$", "") });
        Choice("Search with", "", Sites.SearchEngines.Select(e => (e, e)).ToList(), s => s.SearchEngine, (s, v) => s with { SearchEngine = v });
        Heading("App");
        Switch("Show the disc all the time", "When this is off, it appears only while Porcelain is listening or working.", s => s.ShowOrb, (s, v) => s with { ShowOrb = v });
        Switch("Start when I sign in", "", s => s.StartAtLogin, (s, v) => s with { StartAtLogin = v });
        if (!Environment.IsPrivilegedProcess)
        {
            Heading("Apps that run as administrator");
            Page.Children.Add(Spaced(Words("Windows blocks ordinary programs from controlling these. Restart Porcelain as administrator when you need them.")));
            Buttons(("Restart as administrator", App.RestartElevated));
        }
    }

    private void Phrases()
    {
        PageTitle("What to say", "These work without an assistant. You can join them with “and” or “then”.");
        foreach (string line in WindowsDesktop.Help.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            int at = line.IndexOf(": ", StringComparison.Ordinal);
            Row(line[..at], "", Wide(Words(line[(at + 2)..].Trim(), 14, "Muted")));
        }
        Heading("When it asks first");
        Page.Children.Add(Spaced(Words("Before something that can’t be undone, a card shows what will happen. Press Allow, or read out the phrase on the card, like “confirm click 47”. The number changes each time, so a voice in a video can’t approve anything.")));
        Heading("While you dictate hands-free");
        Page.Children.Add(Spaced(Words("“Finish dictation” types the text. “Scratch that” removes the last sentence. “Discard dictation” throws all of it away.")));
    }

    private static FrameworkElement Wide(FrameworkElement e) { e.Width = 470; return e; }

    private void About()
    {
        string version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "";
        PageTitle("About", $"Porcelain {version}");
        Page.Children.Add(Spaced(Words("Porcelain brings the ideas of Ceramic, an open-source voice control app for the Mac, to Windows. Its command grammar, voice keys and approval rules follow Ceramic’s source code, which is under the MIT licence.")));
        Heading("Your data");
        Page.Children.Add(Spaced(Words("Sound, words and pictures of the screen are kept in memory only while they are needed, and are never written to disk. There are no accounts and no usage statistics. Porcelain goes online to download models you choose, to open pages you ask for, and to reach an online assistant if you turn one on.")));
        Buttons(("Open the settings folder", () => Show(Folders.Settings)), ("Open the models folder", () => Show(Folders.Models)));
        static void Show(string folder) { System.IO.Directory.CreateDirectory(folder); Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose(); }
        Heading("Made with");
        foreach (string line in (string[])["NVIDIA Parakeet TDT 0.6B, CC BY 4.0", "sherpa-onnx, Apache 2.0", "Silero VAD, MIT", "Qwen3-VL, Apache 2.0", "Deixis, Apache 2.0", "llama.cpp and LLamaSharp, MIT", "NAudio, MIT"])
            Page.Children.Add(Words(line));
    }
}
