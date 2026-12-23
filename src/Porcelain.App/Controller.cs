using System.Diagnostics;
using System.Net.Http;
using System.Windows.Threading;
using Microsoft.Win32;
using Porcelain.Core;
using Porcelain.Engine;

namespace Porcelain.App;

/// <summary>
/// Connects the keys, the microphone, the models and the windows to the assistant. Everything here runs on the
/// interface thread. Slow work is awaited, so Escape and "stop" always get through.
/// </summary>
internal sealed class Controller : IDisposable
{
    private const double QuietLimit = 10 * 60;

    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private readonly string settingsPath = System.IO.Path.Combine(Folders.Settings, "settings.json");
    private readonly HttpClient http = new() { Timeout = TimeSpan.FromMinutes(10) };
    private readonly EchoGate echo = new();
    private readonly EscapeGesture escape = new();
    private readonly Microphone microphone = new();
    private readonly Programs programs = new();
    private readonly InputWatcher watcher;
    private readonly Speaker speaker;
    private readonly Writer writer;
    private readonly Overlay overlay = new();
    private readonly Hud hud = new();
    private readonly CommandBox box = new();
    private readonly DispatcherTimer timer;
    private readonly SemaphoreSlim turn = new(1, 1);

    private readonly CardMark cardMark = new(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Folders.Models)!, "trying-graphics-card"));
    private readonly bool cardCrashed;

    private Transcriber? transcriber;
    private VoiceInput? input;
    private IModel? brain;
    private LocalModel? pointing;
    private CancellationTokenSource brainWarmUp = new();
    private Task<FieldSnapshot>? field;
    private Gesture holding;
    private bool recording, answering, spokeLast, wasSpeaking;
    private volatile bool acting;
    private string preview = "", lineSeen = "";
    private double lastSpeech, noticeSince;
    private Notice? noticeSeen, ownNotice;

    public Settings Settings { get; private set; }
    public Downloads Downloads { get; }
    public ModelStore Store { get; }
    public Assistant Assistant { get; }
    public event Action? SettingsChanged, OrbMenu;
    public event Action<double>? Level;
    /// <summary>What the assistant model is doing, for the settings window.</summary>
    public string BrainStatus { get; private set; } = "";
    public bool BrainFailed { get; private set; }
    public event Action? BrainStatusChanged;
    /// <summary>Raised when something needs a speech model and there is none.</summary>
    public event Action? NeedsSetup;

    private static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    public Controller()
    {
        Settings = Settings.Load(settingsPath);
        LocalModel.Note = Log.Write;
        if (cardMark.WasLeft)
        {
            // The last run ended without a word while the card was being tried.
            cardMark.Clear();
            cardCrashed = Settings.UseGraphicsCard;
            Settings = Settings with { UseGraphicsCard = false };
            try { Settings.Save(settingsPath); } catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { Log.Problem(e); }
            Log.Write("The graphics card was turned off, because Porcelain closed unexpectedly while trying it.");
        }
        Store = new(Folders.Models, http);
        Downloads = new(Store, pack => Reload(pack));
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Porcelain/1.0");
        // Made on a background thread, because that is where it is used.
        var ui = Task.Run(() => new Accessibility()).GetAwaiter().GetResult();
        speaker = new(() => Settings, echo, () => Now);
        writer = new(ui, () => Settings, dispatcher);
        overlay.Under = new System.Windows.Interop.WindowInteropHelper(hud).EnsureHandle();
        var desktop = new WindowsDesktop(ui, programs, writer, overlay, () => pointing is null ? null : new Pointer(pointing));
        Assistant = new(desktop, writer, speaker, () => Settings, () => brain, () => Now);
        Assistant.Changed += _ => Refresh();
        Assistant.Broke += Log.Problem;

        watcher = new InputWatcher { Keys = Settings.HoldKeys };
        watcher.Voice += (e, kind) => Guard(() => VoiceKeysAsync(e, kind));
        watcher.Pressed += key => Guard(() => KeyAsync(key));
        watcher.PersonActed += () => { if (acting) dispatcher.BeginInvoke(TakeOver); };

        hud.OrbClicked += () => Guard(ToggleHandsFreeAsync);
        hud.OrbMenu += () => OrbMenu?.Invoke();
        hud.Approved += Assistant.Approve;
        hud.Cancelled += Assistant.Cancel;
        hud.Dismissed += () => { ownNotice = null; speaker.Stop(); Assistant.DismissNotice(); Refresh(); };
        hud.Copied += () => Guard(() => { Assistant.CopyRecovered(); return Task.CompletedTask; });
        hud.Discarded += Assistant.DiscardRecovered;
        box.Submitted += (words, window) => Guard(async () =>
        {
            spokeLast = false;
            ownNotice = null;
            if (window != 0) await Programs.ActivateAsync(window, CancellationToken.None);
            await Assistant.SubmitAsync(words);
        });

        timer = new(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Tick(), dispatcher);
        SystemEvents.SessionSwitch += Switched;
        _ = programs.RefreshAsync();
        LoadSpeech();
        LoadBrain();
        LoadPointer();
        Refresh();
    }

    // MARK: Settings and models

    public void Change(Func<Settings, Settings> edit)
    {
        var old = Settings;
        var next = edit(old);
        if (next == old) return;
        Settings = next;
        try { next.Save(settingsPath); }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { Tell(NoticeKind.Problem, "I couldn’t save the settings.", e.Message); }
        watcher.Keys = next.HoldKeys;
        if (next.SpeechModel != old.SpeechModel) LoadSpeech();
        if ((next.Brain, next.AssistantModel, next.ServerUrl, next.ServerModel, next.ClaudeModel, next.GeminiModel) != (old.Brain, old.AssistantModel, old.ServerUrl, old.ServerModel, old.ClaudeModel, old.GeminiModel)) LoadBrain();
        if (next.UsePointingModel != old.UsePointingModel) LoadPointer();
        if (next.StartAtLogin != old.StartAtLogin) StartAtLogin(next.StartAtLogin);
        SettingsChanged?.Invoke();
        Refresh();
    }

    public ModelPack SpeechPack => Catalog.Speech.FirstOrDefault(p => p.Id == Settings.SpeechModel) ?? Catalog.Speech[0];
    public ModelPack AssistantPack => Catalog.Assistants.FirstOrDefault(p => p.Id == Settings.AssistantModel) ?? Catalog.Assistants[0];
    public bool CanHear => input is not null;

    /// <summary>Starts using a model that has just been downloaded, or stops using one that is about to be deleted.</summary>
    public void Reload(ModelPack pack, bool forget = false)
    {
        if (pack == SpeechPack) LoadSpeech(forget);
        if (pack == AssistantPack && Settings.Brain == BrainKind.BuiltIn) LoadBrain(forget);
        if (pack == Catalog.Pointer) LoadPointer(forget);
        SettingsChanged?.Invoke();
        Refresh();
    }

    private void LoadSpeech(bool forget = false)
    {
        input?.Abandon();
        recording = answering = false;
        var old = transcriber;
        (input, transcriber) = (null, null);
        // It may still be reading the last sentence, and closing waits for that.
        if (old is not null) _ = Task.Run(old.Dispose);
        if (forget || !Store.Ready(SpeechPack)) return;
        transcriber = new(Store.Folder(SpeechPack));
        input = new(microphone, transcriber, Store.File(SpeechPack, "silero_vad.onnx"), () => Now);
        input.Level += level => { hud.Level = level; Level?.Invoke(level); };
        input.Preview += words => { preview = words; Refresh(); };
        input.SpeechBegan += () => lastSpeech = Now;
        input.Finished += u => Guard(() => HeardAsync(u));
        input.Failed += why => Guard(() => MicrophoneFailedAsync(why));
        _ = Quietly(WarmUpSpeechAsync(transcriber));
    }

    private static async Task WarmUpSpeechAsync(Transcriber model)
    {
        double began = Now;
        await model.WarmUpAsync();
        Log.Write($"Speech model ready in {Now - began:0.0} s");
    }

    public void LoadBrain(bool forget = false)
    {
        brainWarmUp.Cancel();
        brainWarmUp = new();
        var old = brain;
        brain = null;
        if (old is not null) _ = Task.Run(async () => { if (old is IAsyncDisposable a) await a.DisposeAsync(); else (old as IDisposable)?.Dispose(); });
        BrainFailed = false;
        SetBrainStatus("");
        if (forget) return;
        switch (Settings.Brain)
        {
            case BrainKind.BuiltIn when Store.Ready(AssistantPack):
                var local = new LocalModel(Store.File(AssistantPack, "model.gguf"), Store.File(AssistantPack, "mmproj.gguf"), Settings.UseGraphicsCard, "The assistant", cardMark);
                brain = local;
                // A request may succeed after the first try failed.
                local.Started = () => dispatcher.BeginInvoke(() => { if (brain == local && BrainFailed) { BrainFailed = false; SetBrainStatus(Describe(local)); } });
                _ = WarmUp(local, brainWarmUp.Token);
                break;
            case BrainKind.BuiltIn: Unready("Download a model to use the built-in assistant.", "The assistant’s model isn’t downloaded yet. Get it in Settings, under Assistant."); break;
            case BrainKind.Server when Settings.ServerModel.Trim().Length > 0: brain = new ServerModel(http, Settings.ServerUrl, Settings.ServerModel, Secrets.Read("server")); break;
            case BrainKind.Server: Unready("Enter the name of a model on the server.", "The assistant needs the name of a model on your server. Enter it in Settings, under Assistant."); break;
            case BrainKind.Gemini when Secrets.Read("gemini") is { Length: > 0 } key && Settings.GeminiModel.Trim().Length > 0: brain = new GeminiModel(http, Settings.GeminiModel, key); break;
            case BrainKind.Gemini: Unready("Enter your Gemini API key and press Save.", "Gemini needs your API key. Enter it in Settings, under Assistant."); break;
            case BrainKind.Claude: brain = new ClaudeModel(Settings.ClaudeModel, Secrets.Read("claude")); break;
        }
    }

    private void Unready(string status, string answer) { brain = new UnreadyModel(answer); SetBrainStatus(status); }

    /// <summary>Sends one small request, so that a wrong key or name shows up in Settings and not in the middle of a task.</summary>
    public async Task TestBrainAsync()
    {
        if (brain is not { } tested || tested is UnreadyModel) return;
        SetBrainStatus("Testing…");
        double began = Now;
        string result;
        try
        {
            await Planner.NextAsync(tested, new PlanContext { Request = "Say hello to me." }, brainWarmUp.Token);
            result = $"It works. {tested.Name} answered in {Now - began:0.0} seconds.";
        }
        catch (OperationCanceledException) { return; }
        catch (VoiceIssue e) { result = e.Message; }
        catch (Exception e) { Log.Problem(e); result = "The test failed. The log says why."; }
        if (brain == tested) SetBrainStatus(result);
    }

    private async Task WarmUp(LocalModel model, CancellationToken stop)
    {
        BrainFailed = false;
        SetBrainStatus("Loading the assistant…");
        double began = Now;
        try
        {
            await model.WarmUpAsync(stop);
            if (stop.IsCancellationRequested) return;
            Log.Write($"The assistant was ready after {Now - began:0.0} s");
            SetBrainStatus(Describe(model));
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            if (stop.IsCancellationRequested) return;
            // The model stays chosen, so the next request tries again and says what is wrong.
            if (e is not VoiceIssue) Log.Problem(e);
            BrainFailed = true;
            SetBrainStatus(e is VoiceIssue ? e.Message : "The assistant couldn’t start. The log says why.");
        }
    }

    private string Describe(LocalModel model) => model.OnCard ? "The assistant is ready and uses the graphics card."
        : "The assistant is ready. It uses the processor, so answers can take a minute or more. " + (
            cardCrashed && !Settings.UseGraphicsCard ? "The graphics card is turned off, because Porcelain closed unexpectedly while trying it."
            : !Settings.UseGraphicsCard ? "The graphics card is turned off below."
            : model.CardWasFull ? "The graphics card doesn’t have enough free memory for this model."
            : "No suitable graphics card was found.");

    private void SetBrainStatus(string text) { BrainStatus = text; BrainStatusChanged?.Invoke(); }

    private void LoadPointer(bool forget = false)
    {
        var old = pointing;
        pointing = null;
        if (old is not null) _ = Task.Run(async () => await old.DisposeAsync());
        if (!forget && Settings.UsePointingModel && Store.Ready(Catalog.Pointer))
            pointing = new(Store.File(Catalog.Pointer, "model.gguf"), Store.File(Catalog.Pointer, "mmproj.gguf"), Settings.UseGraphicsCard, "The pointing model", cardMark);
    }

    private static async Task Quietly(Task work) { try { await work; } catch (Exception e) { Log.Problem(e); } }

    private void StartAtLogin(bool on)
    {
        using var run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if (on) run.SetValue("Porcelain", $"\"{Environment.ProcessPath}\" --quiet"); else run.DeleteValue("Porcelain", throwOnMissingValue: false);
    }

    // MARK: Keys

    /// <summary>Runs an event handler. A problem is shown to the person instead of closing the app.</summary>
    private async void Guard(Func<Task> work)
    {
        try { await work(); }
        catch (OperationCanceledException) { }
        catch (VoiceIssue e) { Tell(NoticeKind.Problem, e.Message); }
        catch (Exception e) { Log.Problem(e); Tell(NoticeKind.Problem, "Something went wrong.", e.Message.Abbreviated(300)); }
    }

    private bool Ready()
    {
        if (input is not null) return true;
        Tell(NoticeKind.Problem, "I need a speech model before I can listen.", "Download one in the setup window.");
        NeedsSetup?.Invoke();
        return false;
    }

    private async Task VoiceKeysAsync(GestureEvent e, Gesture kind)
    {
        switch (e)
        {
            case GestureEvent.HandsFree: await ToggleHandsFreeAsync(); break;
            case GestureEvent.Begin when !recording:
                if (!Ready()) return;
                speaker.Stop();
                CloseAnswerMicrophone();
                if (Assistant.HandsFree) { input!.StopHandsFree(); await Assistant.EndHandsFreeAsync(); }
                (holding, preview, ownNotice) = (kind, "", null);
                field = writer.CaptureAsync();
                input!.StartHold(Settings.Microphone);
                recording = true;
                watcher.Locked = kind == Gesture.LockDictation;
                if (Settings.Sounds) Chime.Start();
                Refresh();
                // Say at once when this place takes no dictation, instead of after the person has finished speaking.
                if (!Assistant.WaitingForAnswer) try { Route(await field, kind); } catch (VoiceIssue) { Abandon(); throw; }
                break;
            case GestureEvent.End when recording && holding != Gesture.LockDictation: await FinishAsync(kind); break;
            case GestureEvent.Abandon when recording && holding != Gesture.LockDictation: Abandon(); break;
        }
    }

    private VoiceMode Route(FieldSnapshot at, Gesture kind) =>
        Routing.Mode(kind, at.Kind == FieldKind.Terminal && Settings.TypeInTerminals ? FieldKind.Text : at.Kind);

    private void Abandon()
    {
        input?.Abandon();
        recording = watcher.Locked = false;
        preview = "";
        Refresh();
    }

    private async Task FinishAsync(Gesture kind)
    {
        recording = watcher.Locked = false;
        if (Settings.Sounds) Chime.End();
        Refresh();
        var said = await input!.FinishHoldAsync();
        preview = "";
        if (said.Words.Length == 0) { Refresh(); return; }
        var at = await (field ?? writer.CaptureAsync());
        spokeLast = true;
        if (Assistant.WaitingForAnswer || Route(at, kind) is not (VoiceMode.Dictation or VoiceMode.LockedDictation)) await Assistant.HeardAsync(said.Words, said.Began);
        else if (Assistant.Busy) await Assistant.HeardAsync(said.Words, said.Began);
        else await Assistant.WriteAsync(said.Words, at);
        Refresh();
    }

    private async Task KeyAsync(HotKey key)
    {
        switch (key)
        {
            case HotKey.CommandBox: await OpenBoxAsync(); break;
            case HotKey.FinishLocked when recording: await FinishAsync(Gesture.LockDictation); break;
            case HotKey.Escape:
                bool all = escape.Press(Now);
                if (recording) Abandon();
                else if (all) StopEverything();
                else if (Assistant.Busy || Assistant.WaitingForAnswer || speaker.Speaking) Assistant.Cancel();
                else if (ownNotice is not null) { ownNotice = null; Refresh(); }
                break;
        }
    }

    public void OpenCommandBox() => _ = Quietly(OpenBoxAsync());

    private async Task OpenBoxAsync()
    {
        if (!await box.OpenAsync()) Tell(NoticeKind.Problem, "Windows didn’t let me open the command box over this window. Please try again.");
    }

    public void StopEverything()
    {
        input?.Abandon();
        recording = answering = watcher.Locked = false;
        speaker.Stop();
        Assistant.EmergencyStop();
        Refresh();
    }

    private void TakeOver()
    {
        if (!acting) return;
        Assistant.Cancel();
        Tell(NoticeKind.Info, "You took over, so I stopped.");
    }

    private void Switched(object? sender, SessionSwitchEventArgs e)
    {
        // Nothing listens or acts while the PC is locked or someone else is signed in.
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect) dispatcher.BeginInvoke(StopEverything);
    }

    // MARK: Hands-free

    public void ToggleHandsFree() => Guard(ToggleHandsFreeAsync);

    private async Task ToggleHandsFreeAsync()
    {
        if (Assistant.HandsFree) { await EndHandsFreeAsync(); return; }
        if (!Ready() || recording) return;
        speaker.Stop();
        CloseAnswerMicrophone();
        ownNotice = null;
        spokeLast = true;
        await Assistant.StartHandsFreeAsync();
        try { input!.StartHandsFree(Settings.Microphone); }
        catch { await Assistant.EndHandsFreeAsync(); throw; }
        lastSpeech = Now;
        if (Settings.Sounds) Chime.Start();
    }

    private async Task EndHandsFreeAsync()
    {
        input?.StopHandsFree();
        await Assistant.EndHandsFreeAsync();
        if (Settings.Sounds) Chime.End();
    }

    private async Task HeardAsync(Utterance u)
    {
        lastSpeech = Now;
        preview = "";
        if (echo.Covers(u.Began, u.Ended) && !EchoGate.Passes(u.Words)) { Refresh(); return; }
        await turn.WaitAsync();
        try { await Assistant.HeardAsync(u.Words, u.Began); }
        finally { turn.Release(); }
        // "Stop listening" ends the session from inside the assistant. The microphone must close with it.
        if (!Assistant.HandsFree && !answering && !recording) input?.StopHandsFree();
        Refresh();
    }

    /// <summary>Opens the microphone for the reply when a spoken request ends in a question, and closes it afterwards.</summary>
    private void MindAnswers()
    {
        if (Assistant.HandsFree || recording || input is null) return;
        if (!answering && spokeLast && Assistant.WaitingForAnswer && !input.Listening)
        {
            answering = true;
            Guard(() => { try { input.StartHandsFree(Settings.Microphone); } catch { answering = spokeLast = false; throw; } return Task.CompletedTask; });
        }
        else if (answering && !Assistant.WaitingForAnswer) CloseAnswerMicrophone();
    }

    private void CloseAnswerMicrophone() { if (answering) { answering = false; input?.StopHandsFree(); } }

    private async Task MicrophoneFailedAsync(string why)
    {
        bool handsFree = Assistant.HandsFree;
        input?.Abandon();
        recording = answering = watcher.Locked = false;
        if (handsFree) await Assistant.EndHandsFreeAsync();
        Tell(NoticeKind.Problem, why);
    }

    private void Tick()
    {
        if (speaker.Speaking != wasSpeaking) { wasSpeaking = !wasSpeaking; Refresh(); }
        MindAnswers();
        if (Assistant.HandsFree && !Assistant.Busy && !speaker.Speaking && Now - lastSpeech > QuietLimit)
            Guard(async () => { await EndHandsFreeAsync(); Tell(NoticeKind.Info, "I stopped listening, because nobody spoke for ten minutes."); });
        // Cards that need no answer go away by themselves, after enough time to read them.
        var notice = ownNotice ?? Assistant.State.Notice;
        string line = Assistant.State.Caption;
        if (!ReferenceEquals(notice, noticeSeen) || line != lineSeen) (noticeSeen, lineSeen, noticeSince) = (notice, line, Now);
        if (notice is null && line.Length > 0 && Assistant.State.Phase == Phase.Idle && !speaker.Speaking && Now - noticeSince > 4) Assistant.DismissNotice();
        if (notice is { Kind: NoticeKind.Info or NoticeKind.Problem } && !Assistant.Busy && !speaker.Speaking && Now - noticeSince > Math.Clamp(5 + (notice.Title.Length + notice.Body.Length) / 14.0, 6, 60))
        {
            if (ownNotice is not null) { ownNotice = null; Refresh(); } else Assistant.DismissNotice();
        }
    }

    // MARK: What is on screen

    private void Tell(NoticeKind kind, string title, string body = "") { ownNotice = new(kind, title, body); (noticeSeen, noticeSince) = (ownNotice, Now); Refresh(); }

    private void Refresh()
    {
        var s = Assistant.State;
        acting = s.Phase == Phase.Acting;
        watcher.WantsEscape = recording || Assistant.Busy || Assistant.WaitingForAnswer || speaker.Speaking;
        if (Assistant.Busy) ownNotice = null;
        MindAnswers();

        var notice = ownNotice ?? s.Notice;
        if (notice is null && s.Draft.Length > 0) notice = new(NoticeKind.Info, "Dictating", s.Draft);
        string tail = preview.Length > 110 ? "…" + preview[^110..] : preview;
        string caption = recording ? tail.Length > 0 ? tail : holding switch
            {
                Gesture.ExplicitCommand => "Listening for a command", Gesture.LockDictation => "Dictating. Press the voice keys again to finish", _ => "Listening",
            }
            : tail.Length > 0 ? tail : s.Caption;
        var mood = recording ? Mood.Listening : s.Phase switch
        {
            Phase.Thinking or Phase.Acting => Mood.Working, Phase.Asking => Mood.Asking, Phase.Reading => Mood.Speaking, Phase.Listening or Phase.Writing => Mood.Listening,
            _ => speaker.Speaking ? Mood.Speaking : Mood.Rest,
        };
        // The card already says it.
        if (notice is not null && (mood == Mood.Rest || notice.Title.StartsWith(caption.TrimEnd('…'), StringComparison.Ordinal))) caption = "";
        hud.Show(new(mood, caption, notice, Settings.ShowOrb || mood != Mood.Rest || notice is not null));
    }

    public void Dispose()
    {
        cardMark.Clear();
        SystemEvents.SessionSwitch -= Switched;
        timer.Stop();
        watcher.Dispose();
        input?.Abandon();
        microphone.Dispose();
        speaker.Stop();
        brainWarmUp.Cancel();
        http.Dispose();
    }
}
