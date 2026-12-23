using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Porcelain.Core;

/// <summary>Raised for a condition the person should read. The message is shown as it is.</summary>
public class VoiceIssue(string message) : Exception(message);

/// <summary>The app, control or page named was not found. A planner may still know what was meant.</summary>
public sealed class NotFoundIssue(string message) : VoiceIssue(message);

/// <summary>An assistant model was chosen but can't run on this PC.</summary>
public sealed class ModelIssue(string message) : VoiceIssue(message);

public static class Text
{
    static Text() => Regex.CacheSize = 256;

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(250);

    /// <summary>The words of a spoken phrase without the punctuation the recogniser adds at the end.</summary>
    public static string Utterance(this string s) => s.Trim().TrimEnd(' ', '.', '?', '!', '…', ',').Trim();

    /// <summary>A form for comparison only: no case, accents, width variants or repeated spaces.</summary>
    public static string Folded(this string s)
    {
        var b = new StringBuilder(s.Length);
        bool space = false;
        foreach (char raw in s.Normalize(NormalizationForm.FormKD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(raw) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsWhiteSpace(raw)) { space = b.Length > 0; continue; }
            if (space) { b.Append(' '); space = false; }
            b.Append(raw switch { '’' or '‘' or '`' => '\'', '“' or '”' => '"', _ => char.ToLowerInvariant(raw) });
        }
        return b.ToString();
    }

    public static Match? Find(this string s, string pattern)
    {
        try
        {
            var m = Regex.Match(s, pattern, Options, Limit);
            return m.Success ? m : null;
        }
        catch (RegexMatchTimeoutException) { return null; }
    }

    public static bool Has(this string s, string pattern) => s.Find(pattern) is not null;

    public static string Sub(this string s, string pattern, string with)
    {
        try { return Regex.Replace(s, pattern, with, Options, Limit); }
        catch (RegexMatchTimeoutException) { return s; }
    }

    /// <summary>Removes control characters and the direction marks that can disguise text on screen.</summary>
    public static string DisplaySafe(this string s)
    {
        var b = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            bool hidden = c is '\u061C' or '\u200B' or '\u200E' or '\u200F' or '\u2060' or '\uFEFF'
                or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');
            if (hidden || (char.IsControl(c) && c is not ('\n' or '\t'))) continue;
            b.Append(c);
        }
        return b.ToString();
    }

    public static bool IsDisplaySafe(this string s) => s == s.DisplaySafe();

    public static string Abbreviated(this string s, int limit)
    {
        s = s.Trim();
        if (s.Length <= limit) return s;
        int cut = Math.Max(1, limit - 1);
        if (char.IsHighSurrogate(s[cut - 1])) cut--;
        return s[..cut].TrimEnd() + "…";
    }

    /// <summary>Letters and digits only, separated by single spaces. "Save As…" becomes "save as".</summary>
    public static string WordsOnly(this string s) => Regex.Replace(s.Folded(), @"[^\p{L}\p{N}+#]+", " ").Trim();

    public static string[] Tokens(this string s) => s.WordsOnly().Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>True when <paramref name="phrase"/> appears in this text as whole words.</summary>
    public static bool ContainsWords(this string s, string phrase) =>
        phrase.Length > 0 && (" " + s.WordsOnly() + " ").Contains(" " + phrase.WordsOnly() + " ", StringComparison.Ordinal);

    /// <summary>Edit distance with adjacent swaps, stopped once it passes <paramref name="max"/>.</summary>
    public static int Distance(string a, string b, int max = 3)
    {
        if (Math.Abs(a.Length - b.Length) > max) return max + 1;
        var twoBack = new int[b.Length + 1];
        var back = new int[b.Length + 1];
        var row = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) back[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            row[0] = i;
            int best = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                row[j] = Math.Min(Math.Min(row[j - 1] + 1, back[j] + 1), back[j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) row[j] = Math.Min(row[j], twoBack[j - 2] + 1);
                best = Math.Min(best, row[j]);
            }
            if (best > max) return max + 1;
            (twoBack, back, row) = (back, row, twoBack);
        }
        return back[b.Length];
    }
}
