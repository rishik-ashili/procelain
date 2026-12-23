namespace Porcelain.Core;

public enum ReviewKind { Quit, Click, Insert, Press, Open, Request }

public sealed record Review(ReviewKind Kind, string Title, string Details = "", string? Speech = null);

/// <summary>
/// Permission for one action. A spoken "yes" is never enough, because a video or another person can say it:
/// the person reads out a phrase with a fresh number. Ported from Ceramic's Approval.swift (MIT).
/// </summary>
public sealed class Approval
{
    public Guid Id { get; } = Guid.NewGuid();
    public Review Review { get; }
    public int Number { get; }
    public double Issued { get; }
    public double Deadline { get; }

    public Approval(Review review, double now, int? number = null)
    {
        Review = review;
        Number = number ?? System.Security.Cryptography.RandomNumberGenerator.GetInt32(21, 100);
        Issued = now;
        Deadline = now + 90;
    }

    private string Word => Review.Kind.ToString().ToLowerInvariant();
    public string Phrase => $"Confirm {Word} {Number}";
    public string Instruction => $"Say “{Phrase}”, or “cancel”.";

    /// <summary>What is spoken aloud. It never contains the exact accepting phrase, so an echo cannot approve.</summary>
    public string Spoken => ((Review.Speech ?? Review.Title) is { Length: <= 400 } s ? s : Review.Title.Abbreviated(150)) + $" Say confirm {Word}, followed by the number {Number}.";

    public bool Accepts(string spoken, double began, double now)
    {
        if (began < Issued || now < began || now >= Deadline) return false;
        string clean = spoken.Utterance().Folded().Sub(@"[,.\-:]", " ").Folded();
        string lead = $"confirm {Word} ";
        return clean.StartsWith(lead, StringComparison.Ordinal) && Grammar.Spellings(Number).Contains(clean[lead.Length..].Sub("^number ", ""));
    }
}
