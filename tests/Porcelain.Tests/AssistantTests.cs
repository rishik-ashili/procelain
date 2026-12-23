using System.Text.Json;
using Porcelain.Core;

namespace Porcelain.Tests;

/// <summary>Runs a test body on one thread, as the interface thread does.</summary>
internal sealed class OneThread : SynchronizationContext
{
    private readonly System.Collections.Concurrent.BlockingCollection<(SendOrPostCallback, object?)> queue = [];
    public override void Post(SendOrPostCallback d, object? state) { try { queue.Add((d, state)); } catch (InvalidOperationException) { } }
    public static void Run(Func<Task> body)
    {
        var old = Current;
        var self = new OneThread();
        SetSynchronizationContext(self);
        try
        {
            var task = body();
            task.ContinueWith(_ => self.queue.CompleteAdding(), TaskScheduler.Default);
            foreach (var (d, s) in self.queue.GetConsumingEnumerable()) d(s);
            task.GetAwaiter().GetResult();
        }
        finally { SetSynchronizationContext(old); }
    }
}

internal sealed class FakeDesktop : IDesktop
{
    public List<string> Done = [];
    public Func<DesktopAction, Proposal?> Prepare = _ => null;
    public bool NumbersVisible { get; set; }
    public int Highlights;
    public Task<Proposal> PrepareAsync(DesktopAction a, Settings s, CancellationToken stop) => Task.FromResult(Prepare(a) ?? new Proposal
    {
        Review = a is DesktopAction.Quit ? new(ReviewKind.Quit, a.Summary + "?") : null,
        Perform = async t => { await Task.Yield(); t.ThrowIfCancellationRequested(); Done.Add(a.Summary); return new("Done."); },
    });
    public Task<ScreenSnapshot> ObserveAsync(bool readText, CancellationToken stop) => Task.FromResult(Screen);
    public ScreenSnapshot Screen = new() { App = "Test", Controls = [new(1, "Go", "button", new(0, 0, 9, 9))] };
    public byte[]? Picture;
    public Task<byte[]?> PictureAsync(CancellationToken stop) => Task.FromResult(Picture);
    public bool KnowsApp(string name) => name.Folded() is "notepad" or "word";
    public void ShowChoices(IReadOnlyList<ControlInfo> choices) => NumbersVisible = true;
    public void Highlight(Box? spot) => Highlights++;
    public void HideOverlays() => NumbersVisible = false;
    public string Tell(Fact fact) => fact.ToString();
}

internal sealed class FakeWriter : IWriter
{
    public FieldKind Kind = FieldKind.Text;
    public WriteResult Result = WriteResult.Verified;
    public List<string> Written = [];
    public string Copied = "";
    public Task<FieldSnapshot> CaptureAsync() => Task.FromResult(new FieldSnapshot(Kind));
    public Task<WriteResult> WriteAsync(FieldSnapshot f, string text, CancellationToken stop) { Written.Add(text); return Task.FromResult(Result); }
    public void Copy(string text) => Copied = text;
}

internal sealed class FakeVoice : IVoice
{
    public List<string> Said = [];
    public bool Speaking => false;
    public Task SpeakAsync(string text, CancellationToken stop) { Said.Add(text); return Task.CompletedTask; }
    public void Stop() { }
}

internal sealed class FakeModel(params string[] replies) : IModel
{
    public List<ModelRequest> Requests = [];
    public string Name => "fake";
    public bool Local { get; init; } = true;
    public bool SeesPictures { get; init; }
    public Task<string> AskAsync(ModelRequest r, CancellationToken stop) { Requests.Add(r); return Task.FromResult(replies[Math.Min(Requests.Count, replies.Length) - 1]); }
}

public class AssistantTests
{
    private readonly FakeDesktop desktop = new();
    private readonly FakeWriter writer = new();
    private readonly FakeVoice voice = new();
    private Settings settings = new();
    private IModel? model;
    private double now = 1000;
    private Assistant New() => new(desktop, writer, voice, () => settings, () => model, () => now);
    // Replies continue on the thread pool before they return to this thread, so yielding alone is not enough.
    private static async Task Settle() { for (int i = 0; i < 4; i++) await Task.Delay(10); }

    private static string Plan(bool finished, params (string op, string target, string text, int id)[] steps) =>
        JsonSerializer.Serialize(new { steps = steps.Select(s => new { s.op, s.target, s.text, s.id }), finished });

    [Fact]
    public void RunsSeveralStepsInOrder() => OneThread.Run(async () =>
    {
        var a = New();
        await a.SubmitAsync("open Notepad and type hello and press enter");
        await a.Current;
        Assert.Equal(["Open Notepad", "Type “hello”", "Press Enter"], desktop.Done);
        Assert.Equal(Phase.Idle, a.State.Phase);
        Assert.False(a.Busy);
    });

    [Fact]
    public void QuittingWaitsForTheSpokenCode() => OneThread.Run(async () =>
    {
        var a = New();
        await a.HeardAsync("quit Word", now);
        await Settle();
        Assert.Equal(NoticeKind.Review, a.State.Notice!.Kind);
        Assert.True(a.WaitingForAnswer);
        await a.HeardAsync("yes", now += 1);
        await Settle();
        Assert.Empty(desktop.Done);
        int first = a.PendingApproval!.Number;
        await a.HeardAsync("give me a new code", now += 1);
        await a.HeardAsync($"confirm quit {a.PendingApproval!.Number}", now += 1);
        await a.Current;
        Assert.Equal(["Quit Word"], desktop.Done);
        Assert.InRange(first, 21, 99);
    });

    [Theory]
    [InlineData("cancel")] [InlineData("Council.")] [InlineData("no, leave it")] [InlineData("stop")]
    public void ARefusalChangesNothing(string words) => OneThread.Run(async () =>
    {
        var a = New();
        await a.HeardAsync("quit Word", now);
        await Settle();
        await a.HeardAsync(words, now += 1);
        await a.Current;
        Assert.Empty(desktop.Done);
        Assert.False(a.WaitingForAnswer);
    });

    [Fact]
    public void AnOldCardApprovesNothing() => OneThread.Run(async () =>
    {
        var a = New();
        await a.HeardAsync("quit Word", now);
        await Settle();
        var id = a.PendingApproval!.Id;
        a.Approve(Guid.NewGuid());
        Assert.NotNull(a.PendingApproval);
        now += 91;
        a.Approve(id);
        await a.Current;
        Assert.Empty(desktop.Done);
    });

    [Fact]
    public void StopInterruptsWorkInProgress() => OneThread.Run(async () =>
    {
        var gate = new TaskCompletionSource();
        desktop.Prepare = a => a is DesktopAction.Open ? new() { Perform = async t => { await gate.Task.WaitAsync(t); return new("x"); } } : null;
        var a = New();
        await a.HeardAsync("open Word then lock my screen", now);
        await Settle();
        Assert.True(a.Busy);
        await a.HeardAsync("open Notepad", now);
        await a.HeardAsync("stop", now);
        await a.Current;
        gate.SetResult();
        await Settle();
        Assert.Empty(desktop.Done);
        Assert.False(a.Busy);
    });

    [Fact]
    public void ChoosesBetweenEqualMatchesByNumber() => OneThread.Run(async () =>
    {
        desktop.Prepare = a => a is DesktopAction.Click { Target.Number: null } ? new()
        {
            Choices = [new(1, "Reply", "button", new(0, 0, 9, 9)), new(2, "Reply", "button", new(0, 20, 9, 9))], Perform = _ => throw new InvalidOperationException(),
        } : null;
        var a = New();
        await a.HeardAsync("click Reply", now);
        await Settle();
        Assert.Equal(Phase.Asking, a.State.Phase);
        await a.HeardAsync("the second one", now += 1);
        await a.Current;
        Assert.Single(desktop.Done);
    });

    [Fact]
    public void GuideModeOnlyPoints() => OneThread.Run(async () =>
    {
        settings = new() { GuideOnly = true };
        var a = New();
        await a.HeardAsync("click Save", now);
        await a.Current;
        Assert.Contains("Show", Assert.Single(desktop.Done));
        await a.HeardAsync("open Word", now);
        await a.Current;
        Assert.Single(desktop.Done);
        Assert.Equal(NoticeKind.Problem, a.State.Notice!.Kind);
    });

    [Fact]
    public void WithoutAModelItSaysSo() => OneThread.Run(async () =>
    {
        var a = New();
        await a.HeardAsync("make this paragraph friendlier", now);
        await a.Current;
        Assert.Contains("assistant model", a.State.Notice!.Title);
    });

    [Fact]
    public void AGoalLooksActsAndLooksAgain() => OneThread.Run(async () =>
    {
        var fake = new FakeModel(Plan(false, ("open", "Word", "", 0)), Plan(true, ("click", "", "", 1), ("answer", "", "Your document is ready.", 0)));
        model = fake;
        var a = New();
        await a.HeardAsync("get my report ready somehow", now);
        await a.Current;
        Assert.Equal(["Open Word", "Click “Go”"], desktop.Done);
        Assert.Contains("Open Word: Done.", fake.Requests[1].Prompt);
        Assert.Equal("Your document is ready.", voice.Said[^1]);
    });

    [Fact]
    public void WrittenTextIsReviewedAndAQuestionIsAnswered() => OneThread.Run(async () =>
    {
        var fake = new FakeModel(Plan(false, ("ask", "", "Who is it for?", 0)), Plan(true, ("type", "", "Dear Morgan, happy birthday!", 0)));
        model = fake;
        var a = New();
        await a.HeardAsync("draft a birthday note", now);
        await Settle();
        await a.HeardAsync("Morgan", now += 1);
        await Settle();
        Assert.Contains("Morgan", fake.Requests[1].Prompt);
        Assert.Equal("Dear Morgan, happy birthday!", a.State.Notice!.Body);
        a.Approve(a.PendingApproval!.Id);
        await a.Current;
        Assert.Single(desktop.Done);
    });

    [Theory]
    [InlineData("what's on my screen", true, true), InlineData("what does the chart show", true, true)]
    [InlineData("what does the chart show", false, false)]
    public void AWindowWithoutWordsIsShownAsAPicture(string words, bool local, bool shown) => OneThread.Run(async () =>
    {
        var fake = new FakeModel(Plan(true, ("answer", "", "A red balloon.", 0))) { Local = local, SeesPictures = true };
        model = fake;
        settings = settings with { ShareWindowOnline = true };
        desktop.Screen = new() { App = "Paint", Window = new(0, 0, 800, 600) };
        desktop.Picture = [1, 2, 3];
        var a = New();
        await a.HeardAsync(words, now);
        await a.Current;
        Assert.Equal(shown, Assert.Single(fake.Requests).Png is not null);
    });

    [Fact]
    public void AModelThatCannotStartSaysWhyInsteadOfAskingForOne() => OneThread.Run(async () =>
    {
        model = new BrokenModel();
        var a = New();
        await a.HeardAsync("make this paragraph friendlier", now);
        await a.Current;
        Assert.Equal("Not enough memory.", a.State.Notice!.Title);

        // An app that isn't there is the better answer than a model that isn't running.
        desktop.Prepare = _ => throw new NotFoundIssue("I can’t find Blorp.");
        await a.HeardAsync("open blorp", now += 1);
        await a.Current;
        Assert.Equal("I can’t find Blorp.", a.State.Notice!.Title);
    });

    private sealed class BrokenModel : IModel
    {
        public string Name => "broken";
        public bool Local => true;
        public bool SeesPictures => true;
        public Task<string> AskAsync(ModelRequest r, CancellationToken stop) => throw new ModelIssue("Not enough memory.");
    }

    [Fact]
    public void AWindowWithWordsIsReadWithoutTheModel() => OneThread.Run(async () =>
    {
        var fake = new FakeModel(Plan(true, ("answer", "", "Hi", 0))) { SeesPictures = true };
        model = fake;
        desktop.Screen = new() { App = "Word", Window = new(0, 0, 800, 600), Text = "Dear Sam, the meeting has moved." };
        var a = New();
        await a.HeardAsync("what's on my screen", now);
        await a.Current;
        Assert.Empty(fake.Requests);
        Assert.Single(desktop.Done);
    });

    [Fact]
    public void AnOnlineModelSeesNoWindowUntilAllowed() => OneThread.Run(async () =>
    {
        var fake = new FakeModel(Plan(true, ("answer", "", "Hi", 0))) { Local = false };
        model = fake;
        var a = New();
        await a.HeardAsync("tell me something about this", now);
        await a.Current;
        Assert.Contains("Not shared.", fake.Requests[0].Prompt);
        settings = new() { ShareWindowOnline = true };
        await a.HeardAsync("tell me something about this", now);
        await a.Current;
        Assert.Contains("\"Go\"", fake.Requests[1].Prompt);
    });

    [Fact]
    public void AnOnlineModelCanWriteWithoutSeeingTheWindow() => OneThread.Run(async () =>
    {
        model = new FakeModel(Plan(true, ("type", "", "Towel, hat, sun cream", 0))) { Local = false };
        var a = New();
        await a.HeardAsync("write a three item packing list for a beach trip", now);
        await Settle();
        Assert.Equal(NoticeKind.Review, a.State.Notice!.Kind);
        Assert.Empty(desktop.Done);
        await a.HeardAsync("cancel", now += 1);
        await a.Current;
        Assert.Empty(desktop.Done);
    });

    [Fact]
    public void HandsFreeDictationWritesOnceAtTheEnd() => OneThread.Run(async () =>
    {
        var a = New();
        await a.StartHandsFreeAsync();
        await a.HeardAsync("I wanted to follow up on the proposal.", now);
        await a.HeardAsync("Open Notepad.", now);
        await a.HeardAsync("Scratch that.", now);
        await a.HeardAsync("Talk soon.", now);
        Assert.Empty(writer.Written);
        await a.HeardAsync("Finish dictation.", now);
        Assert.Equal(["I wanted to follow up on the proposal. Talk soon."], writer.Written);
        Assert.True(a.HandsFree);
        await a.HeardAsync("open Word", now);
        await a.Current;
        Assert.Equal(["Open Word"], desktop.Done);
        await a.HeardAsync("stop listening", now);
        Assert.False(a.HandsFree);
    });

    [Fact]
    public void AnUnclearFirstSentenceIsAskedAbout() => OneThread.Run(async () =>
    {
        var a = New();
        await a.StartHandsFreeAsync();
        await a.HeardAsync("Can you send me the report?", now);
        Assert.Equal(NoticeKind.Question, a.State.Notice!.Kind);
        await a.HeardAsync("dictation", now);
        await a.HeardAsync("finish dictation", now);
        Assert.Equal(["Can you send me the report?"], writer.Written);
    });

    [Fact]
    public void UnconfirmedTextIsKeptAndNeverSentAgain() => OneThread.Run(async () =>
    {
        writer.Result = WriteResult.Unverified;
        var a = New();
        await a.WriteAsync("hello there", new(FieldKind.Text));
        Assert.Single(writer.Written);
        Assert.Equal(NoticeKind.Recovery, a.State.Notice!.Kind);
        await a.HeardAsync("copy text", now);
        Assert.Equal("hello there", writer.Copied);
        Assert.Equal("", a.Recovery);
    });

    [Fact]
    public void EmergencyStopKeepsTheDraft() => OneThread.Run(async () =>
    {
        var a = New();
        await a.StartHandsFreeAsync();
        await a.HeardAsync("I was about to say something long.", now);
        a.EmergencyStop();
        Assert.Empty(writer.Written);
        Assert.False(a.HandsFree);
        Assert.Contains("something long", a.Recovery);
    });
}
