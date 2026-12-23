namespace Porcelain.Core;

public enum Phase { Idle, Listening, Writing, Thinking, Acting, Asking, Reading }
public enum NoticeKind { Info, Question, Review, Recovery, Problem }

public sealed record Notice(NoticeKind Kind, string Title, string Body = "")
{
    public Guid? Approval { get; init; }
}

/// <summary>Everything the interface needs to draw. Replaced as a whole whenever something changes.</summary>
public sealed record AssistantState
{
    public Phase Phase { get; init; }
    public bool HandsFree { get; init; }
    public string Caption { get; init; } = "";
    public string Draft { get; init; } = "";
    public Notice? Notice { get; init; }
}

/// <summary>
/// Runs one request at a time: parse or plan, check, ask when needed, act, report. All methods are called on
/// one thread (the interface thread). Work in progress keeps running while speech arrives, so "stop" always works.
/// </summary>
public sealed class Assistant(IDesktop desktop, IWriter writer, IVoice voice, Func<Settings> settings, Func<IModel?> model, Func<double>? clock = null)
{
    public const double AnswerWindow = 45;
    private const int MaxRounds = 10;
    private const double MemoryLasts = 15 * 60;

    /// <summary>A question or review ended without a yes. The reason is already on screen.</summary>
    private sealed class Unanswered : Exception;

    private enum Hearing { Choosing, Commands, Writing, Clarifying }

    private readonly Func<double> now = clock ?? (() => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency);
    private readonly Draft draft = new();
    private readonly List<(string Words, double At)> recent = [];
    private Hearing hearing = Hearing.Commands;
    private FieldSnapshot field = new(FieldKind.Other);
    private string unclear = "", recovery = "";
    private CancellationTokenSource? work;
    private Approval? approval;
    private TaskCompletionSource<bool>? decision;
    private TaskCompletionSource<string?>? answer;
    private double asked;
    private AssistantState state = new();

    public event Action<AssistantState>? Changed;
    /// <summary>A fault in the app itself, for the log.</summary>
    public event Action<Exception>? Broke;
    /// <summary>The request in progress. Completed when nothing is running.</summary>
    public Task Current { get; private set; } = Task.CompletedTask;

    public AssistantState State
    {
        get => state;
        private set { if (state != value) { state = value; Changed?.Invoke(value); } }
    }
    public bool Busy => work is not null;
    public bool HandsFree => State.HandsFree;
    public Approval? PendingApproval => approval;
    /// <summary>True while a question or review is open, so a held command keeps the microphone on for the reply.</summary>
    public bool WaitingForAnswer => (decision is not null || answer is not null) && now() - asked < AnswerWindow;

    private bool Asking => decision is not null || answer is not null;

    // MARK: Sessions

    public async Task StartHandsFreeAsync()
    {
        CancelWork();
        draft.Clear();
        field = await writer.CaptureAsync();
        hearing = field.Kind == FieldKind.Text ? Hearing.Choosing : Hearing.Commands;
        State = State with { HandsFree = true, Phase = Phase.Listening, Caption = hearing == Hearing.Choosing ? "Speak a command, or start dictating" : "Listening. Say “stop” to end", Notice = null };
    }

    /// <summary>Ends hands-free listening. A draft in progress is written, the same as "finish dictation".</summary>
    public async Task EndHandsFreeAsync()
    {
        if (hearing == Hearing.Writing && !draft.Empty) await FinishWritingAsync();
        hearing = Hearing.Commands;
        CancelWork();
        State = State with { HandsFree = false, Phase = Phase.Idle, Caption = "", Draft = "" };
    }

    public void EmergencyStop()
    {
        CancelWork();
        voice.Stop();
        if (!draft.Empty) Recover(draft.Text, "Stopped", "Your dictated text was not written.");
        draft.Clear();
        hearing = Hearing.Commands;
        desktop.HideOverlays();
        State = State with { HandsFree = false, Phase = Phase.Idle, Caption = "Stopped", Draft = "", Notice = State.Notice?.Kind == NoticeKind.Recovery ? State.Notice : null };
    }

    /// <summary>Cancels a question, a review or running work, and keeps hands-free listening on.</summary>
    public void Cancel()
    {
        voice.Stop();
        bool active = Busy || Asking;
        CancelWork();
        desktop.HideOverlays();
        State = State with { Phase = Resting, Caption = active ? "Cancelled" : "", Notice = active ? new(NoticeKind.Info, "Cancelled") : null };
    }

    public void DismissNotice()
    {
        if (Asking) { Cancel(); return; }
        State = State with { Notice = null, Caption = "" };
    }

    private Phase Resting => !State.HandsFree ? Phase.Idle : hearing == Hearing.Writing ? Phase.Writing : Phase.Listening;

    private void CancelWork()
    {
        work?.Cancel();
        work = null;
        ClearAsks();
    }

    private void ClearAsks()
    {
        approval = null;
        var d = decision; var a = answer;
        decision = null; answer = null;
        d?.TrySetResult(false);
        a?.TrySetResult(null);
    }

    // MARK: Hearing

    /// <summary>
    /// Takes one finished piece of speech, or typed text. Returns once it has been routed. The request itself
    /// may still be running, see <see cref="Current"/>.
    /// </summary>
    public async Task HeardAsync(string words, double began, bool spoken = true)
    {
        words = words.DisplaySafe().Trim();
        if (words.Utterance().Length == 0) return;
        if (hearing == Hearing.Writing) { await WriteHeardAsync(words); return; }

        if (Asking) { Answer(words, began, spoken); return; }
        if (Grammar.Stop(words))
        {
            bool quiet = voice.Speaking || Busy;
            voice.Stop();
            CancelWork();
            desktop.HideOverlays();
            // "Stop" first silences what is running. Said again, or as "stop listening", it ends the session.
            if (State.HandsFree && (!quiet || Grammar.EndsSession(words))) await EndHandsFreeAsync();
            else State = State with { Phase = Resting, Caption = "Stopped", Notice = null };
            return;
        }
        if (Grammar.Cancel(words)) { Cancel(); return; }
        if (Busy) { State = State with { Caption = "Still working. Say “stop” to cancel" }; return; }

        switch (SessionControl.Parse(words, writing: false, recovering: recovery.Length > 0))
        {
            case SessionCommand.StartWriting when State.HandsFree: await StartWritingAsync(); return;
            case SessionCommand.StartWriting: State = State with { Notice = new(NoticeKind.Info, "Hold the voice keys in a text field to dictate") }; return;
            case SessionCommand.Commands: hearing = Hearing.Commands; State = State with { Phase = Resting, Caption = "Listening for commands" }; return;
            case SessionCommand.CopyRecovered: CopyRecovered(); return;
            case SessionCommand.DiscardRecovered: DiscardRecovered(); return;
        }

        if (hearing == Hearing.Clarifying)
        {
            string s = Grammar.Conversational(words).Folded();
            string original = unclear;
            if (s.Has(@"^(?:dictation|dictate|write it|type it|text)$")) { unclear = ""; await StartWritingAsync(); await WriteHeardAsync(original); return; }
            hearing = Hearing.Commands;
            unclear = "";
            if (s.Has(@"^(?:command|do it|run it|an? command)$")) words = original;
        }
        else if (hearing == Hearing.Choosing && spoken)
        {
            switch (HandsFreeIntent.Classify(words, field.Kind, desktop.KnowsApp))
            {
                case Intent.Dictation: await StartWritingAsync(); await WriteHeardAsync(words); return;
                case Intent.Ambiguous:
                    hearing = Hearing.Clarifying;
                    unclear = words;
                    State = State with { Phase = Phase.Asking, Caption = "Say “dictation” or “command”", Notice = new(NoticeKind.Question, "Dictation or command?", $"“{words.Abbreviated(140)}”") };
                    return;
            }
            hearing = Hearing.Commands;
        }
        Run(words);
    }

    public Task SubmitAsync(string typed) => HeardAsync(typed, now(), spoken: false);

    private void Answer(string words, double began, bool spoken)
    {
        if (approval is { } pending && decision is { } choice)
        {
            if (Grammar.Stop(words) || Grammar.Cancel(words) || Grammar.DeclinesReview(words)) { Cancel(); return; }
            if (pending.Accepts(words, began, now())) { approval = null; decision = null; choice.TrySetResult(true); return; }
            if (words.Folded().Has(@"\b(?:new|another|different) (?:code|number)\b|^(?:repeat|say) (?:that|it)(?: again)?")) { Issue(pending.Review); return; }
            State = State with { Caption = spoken ? $"Waiting. {pending.Instruction}" : pending.Instruction };
            return;
        }
        if (answer is not { } reply) return;
        if (Grammar.Stop(words) || Grammar.Cancel(words)) { Cancel(); return; }
        answer = null;
        reply.TrySetResult(words);
    }

    public void Approve(Guid id)
    {
        if (approval?.Id != id || decision is not { } choice) return;
        // An old card cannot approve anything: its approval is used up before any work starts.
        bool current = now() < approval.Deadline;
        approval = null;
        decision = null;
        choice.TrySetResult(current);
    }

    // MARK: Writing

    /// <summary>Writes a held dictation into the field that had the focus when it began.</summary>
    public async Task WriteAsync(string transcript, FieldSnapshot target)
    {
        string text = settings().DictationFormat().Format(transcript.DisplaySafe());
        if (text.Trim(' ').Length == 0) return;
        State = State with { Phase = Phase.Writing, Caption = "Writing" };
        WriteResult result;
        try { result = await writer.WriteAsync(target, text, CancellationToken.None); }
        catch (VoiceIssue e) { Recover(text, "Not written", e.Message); return; }
        State = State with { Phase = Resting, Caption = "", Draft = "" };
        switch (result)
        {
            case WriteResult.Verified: State = State with { Notice = null }; break;
            case WriteResult.Unverified: Recover(text, "Check the text", "I sent the text once but couldn’t confirm that it arrived. I won’t send it again."); break;
            case WriteResult.Moved: Recover(text, "Text not written", "The text field changed while you were speaking."); break;
            case WriteResult.Refused: Recover(text, "Text not written", "I don’t type in this kind of window."); break;
            default: Recover(text, "Text not written", "The app didn’t accept the text."); break;
        }
    }

    private void Recover(string text, string title, string why)
    {
        recovery = text;
        State = State with { Phase = Resting, Draft = "", Notice = new(NoticeKind.Recovery, title, why + " Say “copy text” or “discard text”.\n\n" + text) };
    }
    public string Recovery => recovery;
    public void CopyRecovered()
    {
        if (recovery.Length == 0) return;
        writer.Copy(recovery);
        recovery = "";
        State = State with { Notice = new(NoticeKind.Info, "Copied") };
    }
    public void DiscardRecovered() { recovery = ""; State = State with { Notice = null }; }

    private async Task StartWritingAsync()
    {
        field = await writer.CaptureAsync();
        if (field.Kind != FieldKind.Text)
        {
            hearing = Hearing.Commands;
            State = State with { Phase = Resting, Notice = new(NoticeKind.Problem, field.Kind == FieldKind.Protected ? "Dictation is off in password fields" : "Click a text field, then say “start dictation”") };
            return;
        }
        draft.Clear();
        hearing = Hearing.Writing;
        State = State with { Phase = Phase.Writing, Caption = "Dictating. Say “finish dictation”", Draft = "", Notice = null };
    }

    private async Task WriteHeardAsync(string words)
    {
        switch (SessionControl.Parse(words, writing: true, recovering: false))
        {
            case SessionCommand.Scratch: draft.RemoveSentence(); break;
            case SessionCommand.DiscardDraft:
                draft.Clear();
                hearing = Hearing.Commands;
                State = State with { Phase = Resting, Draft = "", Caption = "Draft discarded" };
                return;
            case SessionCommand.FinishWriting or SessionCommand.Commands:
                bool end = Grammar.EndsSession(words);
                await FinishWritingAsync();
                if (end) await EndHandsFreeAsync();
                return;
            case null: draft.Append(settings().DictationFormat().Format(words)); break;
        }
        State = State with { Phase = Phase.Writing, Draft = draft.Text };
    }

    private async Task FinishWritingAsync()
    {
        string text = draft.Text;
        draft.Clear();
        hearing = Hearing.Commands;
        if (text.Trim().Length > 0) await WriteFormattedAsync(text);
        State = State with { Phase = Resting, Draft = "", Caption = State.HandsFree ? "Listening for commands" : "" };
    }

    // The draft was formatted sentence by sentence, so it must not be formatted a second time.
    private async Task WriteFormattedAsync(string text)
    {
        try
        {
            var result = await writer.WriteAsync(field, text, CancellationToken.None);
            if (result != WriteResult.Verified)
                Recover(text, result == WriteResult.Unverified ? "Check the text" : "Text not written",
                    result == WriteResult.Unverified ? "I sent the text once but couldn’t confirm that it arrived. I won’t send it again." : "The text field is no longer ready.");
        }
        catch (VoiceIssue e) { Recover(text, "Text not written", e.Message); }
    }

    // MARK: Running a request

    private void Run(string words)
    {
        var cancel = new CancellationTokenSource();
        work = cancel;
        State = State with { Phase = Phase.Thinking, Caption = words.Abbreviated(160), Notice = null };
        Current = Guarded();

        async Task Guarded()
        {
            try
            {
                await RequestAsync(words, cancel.Token);
                if (work == cancel) Remember(words);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return; }
            catch (Unanswered) { }
            catch (OperationCanceledException) { if (work == cancel) Finish("That took too long, so I stopped.", problem: true); }
            catch (VoiceIssue e) { if (work == cancel) await ReportAsync(e.Message, cancel.Token); }
            catch (Exception e) { Broke?.Invoke(e); if (work == cancel) await ReportAsync("Something went wrong: " + e.Message.Abbreviated(160), cancel.Token); }
            finally
            {
                if (work == cancel)
                {
                    work = null;
                    ClearAsks();
                    State = State with { Phase = Resting };
                }
                cancel.Dispose();
            }
        }
    }

    private async Task ReportAsync(string problem, CancellationToken stop)
    {
        Finish(problem, problem: true);
        if (settings().SpeakAnswers) await QuietlyAsync(problem, stop);
    }

    private void Finish(string text, bool problem = false) =>
        State = State with { Phase = Resting, Caption = text.Abbreviated(200), Notice = problem ? new(NoticeKind.Problem, text) : State.Notice };

    private async Task RequestAsync(string words, CancellationToken stop)
    {
        // With numbers on screen, a bare number is a click.
        if (desktop.NumbersVisible && Grammar.Number(Grammar.Conversational(words)) is { } chosen and > 0 && !Grammar.IsOrdinal(words))
        {
            await ActAsync(new DesktopAction.Click(new() { Number = chosen }), null, stop);
            return;
        }
        var steps = Grammar.Parse(words);
        var brain = model();
        if (steps is null)
        {
            if (brain is null)
                throw new VoiceIssue($"I don’t know how to do “{Grammar.Conversational(words).Abbreviated(80)}”. Say “help” for commands, or choose an assistant model in Settings for requests in your own words.");
            await GoalAsync(words, brain, stop);
            return;
        }
        // A window without words can still be described by a model that sees it.
        if (brain is not null && MayLook(brain) && steps is [Step.Act { Action: DesktopAction.Read { Target: ReadTarget.Overview or ReadTarget.Page } }]
            && (await desktop.ObserveAsync(readText: true, stop)).Bare)
        {
            try { await GoalAsync(words, brain, stop); return; }
            catch (ModelIssue) { } // Then say what can be said without it.
        }
        bool acted = false;
        try
        {
            foreach (var step in steps) { await StepAsync(new(step), stop); acted = true; }
        }
        // "Open the report from last week" reads as an app name. A planner may know better, but only from a clean start.
        catch (NotFoundIssue missing) when (!acted && brain is not null)
        {
            try { await GoalAsync(words, brain, stop); }
            catch (ModelIssue) { throw missing; }
        }
    }

    /// <summary>Looks at the window, asks the model for the next steps, carries them out, and looks again.</summary>
    private async Task GoalAsync(string words, IModel brain, CancellationToken stop)
    {
        var done = new List<StepResult>();
        var clarifications = new List<(string, string)>();
        bool share = brain.Local || settings().ShareWindowOnline;
        int failures = 0;
        bool look = false;
        for (int round = 0; round < MaxRounds; round++)
        {
            stop.ThrowIfCancellationRequested();
            State = State with { Phase = Phase.Thinking };
            var screen = share ? await desktop.ObserveAsync(readText: true, stop) : null;
            var plan = await Planner.NextAsync(brain, new PlanContext
            {
                Request = words, Clarifications = clarifications, Done = done, GuideOnly = settings().GuideOnly, Shared = share,
                Recent = recent.Where(r => now() - r.At < MemoryLasts).Select(r => r.Words).ToList(), Screen = screen,
                Picture = look || screen is { FromPicture: true } or { Bare: true } ? await PictureAsync(brain, stop) : null,
            }, stop);
            look = false;
            stop.ThrowIfCancellationRequested();

            // A small model may not notice that it is done, and plan the same steps again.
            if (done.Count >= plan.Steps.Count && plan.Steps.Select(Name).SequenceEqual(done.TakeLast(plan.Steps.Count).Where(d => d.Worked).Select(d => d.Action))) return;
            bool interrupted = false;
            foreach (var step in plan.Steps)
            {
                if (step.Step is Step.Ask ask)
                {
                    if (clarifications.Count >= 3) throw new VoiceIssue("I still don’t have enough to go on. Try saying it another way.");
                    string? reply = await AskAsync(ask.Question, stop) ?? throw new Unanswered();
                    clarifications.Add((ask.Question, reply));
                    interrupted = true;
                    break;
                }
                string name = Name(step);
                if (step.Step is Step.Look)
                {
                    look = MayLook(brain);
                    done.Add(new("Looked at the window", look ? "The picture is below." : "Pictures are turned off. Use the list and the text.", look));
                    interrupted = true;
                    break;
                }
                try
                {
                    string result = await StepAsync(step, stop);
                    done.Add(new(name, result, true));
                }
                catch (VoiceIssue e)
                {
                    done.Add(new(name, e.Message, false));
                    if (++failures >= 3) throw;
                    interrupted = true;
                    break;
                }
            }
            if (plan.Finished && !interrupted) return;
        }
        throw new VoiceIssue("I stopped after several tries. Say what to do next, one step at a time.");

        static string Name(PlannedStep step) => step.Step switch { Step.Act a => a.Action.Summary, Step.Say s => "Answered: " + s.Text.Abbreviated(80), _ => "Waited" };
    }

    private bool MayLook(IModel brain) => brain.SeesPictures && (brain.Local || settings().SharePictureOnline);

    private async Task<byte[]?> PictureAsync(IModel brain, CancellationToken stop) => MayLook(brain) ? await desktop.PictureAsync(stop) : null;

    private async Task<string> StepAsync(PlannedStep planned, CancellationToken stop)
    {
        switch (planned.Step)
        {
            case Step.Act act: return await ActAsync(act.Action, planned.Review, stop);
            case Step.Wait: await Task.Delay(2000, stop); return "Waited.";
            case Step.Tell tell: return await SayAsync(desktop.Tell(tell.Fact), stop, tell.Fact == Fact.Help ? "Things you can say" : null);
            case Step.Say say: return await SayAsync(say.Text, stop);
            case Step.Ask ask:
                State = State with { Phase = Resting, Caption = ask.Question, Notice = new(NoticeKind.Info, ask.Question) };
                return ask.Question;
            default: return "";
        }
    }

    private async Task<string> SayAsync(string text, CancellationToken stop, string? title = null)
    {
        State = State with { Notice = title is null ? new(NoticeKind.Info, text) : new(NoticeKind.Info, title, text), Caption = "" };
        if (settings().SpeakAnswers && title is null) await QuietlyAsync(text, stop);
        return "Told the person.";
    }

    private async Task<string> ActAsync(DesktopAction action, Review? extra, CancellationToken stop)
    {
        var s = settings();
        if (s.GuideOnly) action = Guided(action);
        State = State with { Phase = Phase.Thinking, Caption = action.Summary };
        // Numbers and the grid belong to the window as it was. Anything but a click may change it.
        if (action is not (DesktopAction.Click or DesktopAction.Numbers or DesktopAction.Grid)) desktop.HideOverlays();
        var proposal = await desktop.PrepareAsync(action, s, stop);
        stop.ThrowIfCancellationRequested();

        if (proposal.Choices is { Count: > 1 } choices && action is DesktopAction.Click click)
        {
            desktop.ShowChoices(choices);
            string? reply = await AskAsync($"There are {choices.Count} of those. Which number?", stop, speak: "Which one? Say its number.");
            if (reply is null) throw new Unanswered();
            string picked = Grammar.Conversational(reply).Folded().Sub(@"^(?:number|the|click(?: on)?|option|use|choose) ", "").Sub(@" one$", "");
            int number = Grammar.Number(picked) ?? 0;
            if (number == -1) number = choices.Count;
            if (number < 1 || number > choices.Count) { desktop.HideOverlays(); throw new VoiceIssue("I didn’t catch a number, so I left it alone."); }
            proposal = await desktop.PrepareAsync(click with { Target = new() { Number = number, Label = click.Target.Label } }, s, stop);
        }

        var review = proposal.Review ?? extra ?? (s.AskBeforeEveryAction && !Harmless(action) ? new(ReviewKind.Request, action.Summary + "?") : null);
        if (review is not null)
        {
            desktop.Highlight(proposal.Spot);
            bool allowed = await ApproveAsync(review, stop);
            desktop.Highlight(null);
            if (!allowed) throw new Unanswered();
        }
        State = State with { Phase = Phase.Acting, Caption = action.Summary, Notice = null };
        var outcome = await proposal.Perform(stop);
        stop.ThrowIfCancellationRequested();
        if (outcome.ReadAloud is { } text) await ReadAsync(outcome.Text, text, stop);
        else State = State with { Caption = outcome.Text, Notice = outcome.Verified ? null : new(NoticeKind.Info, outcome.Text) };
        return outcome.Text + (outcome.Verified ? "" : " (not confirmed)");
    }

    private static bool Harmless(DesktopAction a) => a is DesktopAction.Read or DesktopAction.Numbers or DesktopAction.Grid or DesktopAction.Click { Kind: ClickKind.Point };

    private static DesktopAction Guided(DesktopAction action) => action switch
    {
        DesktopAction.Click c => c with { Kind = ClickKind.Point },
        _ when Harmless(action) => action,
        _ => throw new VoiceIssue($"Guide mode is on, so I only point and explain. You can do this yourself: {action.Summary.ToLowerInvariant()}."),
    };

    private async Task ReadAsync(string title, string text, CancellationToken stop)
    {
        State = State with { Phase = Phase.Reading, Notice = new(NoticeKind.Info, title, text.Abbreviated(1500)), Caption = "Reading. Say “stop” to end" };
        foreach (string sentence in ScreenText.Sentences(text))
        {
            stop.ThrowIfCancellationRequested();
            await QuietlyAsync(sentence, stop);
        }
    }

    // A PC without a working voice still shows every answer.
    private async Task QuietlyAsync(string text, CancellationToken stop)
    {
        try { await voice.SpeakAsync(text, stop); }
        catch (Exception e) when (e is not OperationCanceledException) { }
    }

    // MARK: Asking

    private async Task<string?> AskAsync(string ask, CancellationToken stop, string? speak = null)
    {
        var reply = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        answer = reply;
        asked = now();
        State = State with { Phase = Phase.Asking, Caption = "Listening for your answer", Notice = new(NoticeKind.Question, ask) };
        if (settings().SpeakAnswers) _ = QuietlyAsync(speak ?? ask, stop);
        return await WithDeadlineAsync(reply, AnswerWindow, null, stop);
    }

    private async Task<bool> ApproveAsync(Review review, CancellationToken stop)
    {
        var choice = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        decision = choice;
        Issue(review);
        return await WithDeadlineAsync(choice, 90, false, stop);
    }

    private void Issue(Review review)
    {
        approval = new Approval(review, now());
        asked = now();
        State = State with
        {
            Phase = Phase.Asking, Caption = approval.Instruction,
            Notice = new(NoticeKind.Review, review.Title, review.Details) { Approval = approval.Id },
        };
        if (settings().SpeakAnswers) _ = QuietlyAsync(approval.Spoken, work?.Token ?? default);
    }

    private async Task<T> WithDeadlineAsync<T>(TaskCompletionSource<T> source, double seconds, T expired, CancellationToken stop)
    {
        using var ended = stop.Register(() => source.TrySetCanceled(stop));
        using var timer = new CancellationTokenSource();
        var late = Task.Delay(TimeSpan.FromSeconds(seconds), timer.Token);
        if (await Task.WhenAny(source.Task, late) == late)
        {
            ClearAsks();
            State = State with { Phase = Resting, Caption = "I didn’t hear an answer, so I stopped", Notice = null };
            return expired;
        }
        timer.Cancel();
        voice.Stop();
        return await source.Task;
    }

    private void Remember(string words)
    {
        recent.Add((words.Abbreviated(200), now()));
        if (recent.Count > 3) recent.RemoveAt(0);
    }
}
