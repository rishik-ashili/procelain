namespace Porcelain.Core;

public sealed record Outcome(string Text, bool Verified = true)
{
    /// <summary>Text the person asked to hear. It is spoken a sentence at a time and can be stopped.</summary>
    public string? ReadAloud { get; init; }
}

/// <summary>
/// An action that has been checked and located but not carried out. Perform checks the target again,
/// because the window can change while the person is reading a review.
/// </summary>
public sealed record Proposal
{
    public Review? Review { get; init; }
    public Box? Spot { get; init; }
    /// <summary>Several controls fit the name. The person picks one by number.</summary>
    public IReadOnlyList<ControlInfo>? Choices { get; init; }
    public required Func<CancellationToken, Task<Outcome>> Perform { get; init; }
}

public interface IDesktop
{
    Task<Proposal> PrepareAsync(DesktopAction action, Settings settings, CancellationToken stop);
    Task<ScreenSnapshot> ObserveAsync(bool readText, CancellationToken stop);
    /// <summary>A picture of the window in front, for a model that can see. Null when it may not be captured.</summary>
    Task<byte[]?> PictureAsync(CancellationToken stop);
    bool KnowsApp(string name);
    bool NumbersVisible { get; }
    void ShowChoices(IReadOnlyList<ControlInfo> choices);
    void Highlight(Box? spot);
    void HideOverlays();
    string Tell(Fact fact);
}

/// <summary>The field that had the focus when the person started to speak. Text goes there or nowhere.</summary>
public sealed record FieldSnapshot(FieldKind Kind, string App = "", object? Token = null);
public enum WriteResult { Verified, Unverified, Moved, Refused, Failed }

public interface IWriter
{
    Task<FieldSnapshot> CaptureAsync();
    Task<WriteResult> WriteAsync(FieldSnapshot field, string text, CancellationToken stop);
    void Copy(string text);
}

public interface IVoice
{
    bool Speaking { get; }
    Task SpeakAsync(string text, CancellationToken stop);
    void Stop();
}
