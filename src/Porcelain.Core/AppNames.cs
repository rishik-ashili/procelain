namespace Porcelain.Core;

/// <summary>An installed or running app. <see cref="Launch"/> is what Windows needs to start it.</summary>
public sealed record AppEntry(string Name, string Launch);

public abstract record AppMatch
{
    public sealed record Found(AppEntry App) : AppMatch;
    public sealed record Several(IReadOnlyList<string> Names) : AppMatch;
    public sealed record None : AppMatch;
}

/// <summary>Finds the app a person named. A close match counts only when no other app is as close.</summary>
public static class AppNames
{
    private static readonly Dictionary<string, string[]> Aliases = new()
    {
        ["chrome"] = ["google chrome"], ["edge"] = ["microsoft edge"], ["browser"] = ["microsoft edge", "google chrome", "firefox"],
        ["vs code"] = ["visual studio code"], ["v s code"] = ["visual studio code"], ["vscode"] = ["visual studio code"], ["code"] = ["visual studio code"],
        ["files"] = ["file explorer"], ["explorer"] = ["file explorer"], ["my files"] = ["file explorer"], ["finder"] = ["file explorer"],
        ["terminal"] = ["terminal", "windows terminal", "command prompt"], ["command line"] = ["terminal", "windows terminal", "command prompt"],
        ["power shell"] = ["windows powershell", "powershell"], ["powershell"] = ["windows powershell"],
        ["system settings"] = ["settings"], ["control centre"] = ["control panel"],
        ["word"] = ["word", "microsoft word"], ["excel"] = ["excel", "microsoft excel"], ["powerpoint"] = ["powerpoint", "microsoft powerpoint"],
        ["power point"] = ["powerpoint", "microsoft powerpoint"], ["teams"] = ["microsoft teams"], ["email"] = ["outlook", "outlook (new)", "mail"],
        ["mail"] = ["mail", "outlook", "outlook (new)"], ["music"] = ["media player", "spotify"], ["photos"] = ["photos", "microsoft photos"],
        ["store"] = ["microsoft store"], ["app store"] = ["microsoft store"], ["note pad"] = ["notepad"], ["calc"] = ["calculator"],
        ["whats app"] = ["whatsapp"], ["you tube"] = ["youtube"], ["chat gpt"] = ["chatgpt"], ["one note"] = ["onenote"], ["one drive"] = ["onedrive"],
        ["snip"] = ["snipping tool"], ["screen shot tool"] = ["snipping tool"],
    };

    public static string Clean(string name) => name.Utterance().Sub(@"^(?:the |my |an? )", "").Sub(@" (?:app|application|program)$", "").Trim();

    public static AppMatch Match(string spoken, IReadOnlyList<AppEntry> apps)
    {
        string name = Clean(spoken).WordsOnly();
        if (name.Length == 0) return new AppMatch.None();
        var keyed = apps.Select(a => (App: a, Key: a.Name.WordsOnly())).Where(a => a.Key.Length > 0).ToList();

        foreach (string wanted in new[] { name }.Concat(Aliases.GetValueOrDefault(name, [])))
            if (keyed.FirstOrDefault(a => a.Key == wanted.WordsOnly()).App is { } exact) return new AppMatch.Found(exact);

        string tight = name.Replace(" ", "");
        if (Unique(keyed.Where(a => a.Key.Replace(" ", "") == tight)) is { } spacing) return spacing;
        if (Unique(keyed.Where(a => a.Key.StartsWith(name + " ", StringComparison.Ordinal) && !Helper(a.Key))) is { } prefix) return prefix;
        if (Unique(keyed.Where(a => a.Key.ContainsWords(name) && !Helper(a.Key))) is { } inside) return inside;

        // The recogniser can miss one or two letters of a product name. Short words are too easy to confuse.
        if (tight.Length >= 5)
        {
            int allowed = tight.Length >= 9 ? 2 : 1;
            var near = keyed.Select(a => (a.App, a.Key, D: Text.Distance(a.Key.Replace(" ", ""), tight, allowed))).Where(a => a.D <= allowed).ToList();
            if (near.Count > 0)
            {
                int best = near.Min(a => a.D);
                if (Unique(near.Where(a => a.D == best).Select(a => (a.App, a.Key))) is { } close) return close;
            }
        }
        return new AppMatch.None();
    }

    // Start menu entries that sit beside an app but are not the app.
    private static bool Helper(string key) => key.Has(@"\b(?:uninstall|help|readme|documentation|release notes|website|license|repair|safe mode|settings for)\b");

    private static AppMatch? Unique(IEnumerable<(AppEntry App, string Key)> found)
    {
        var list = found.DistinctBy(a => a.Key).ToList();
        return list.Count switch
        {
            0 => null,
            1 => new AppMatch.Found(list[0].App),
            _ => new AppMatch.Several(list.Select(a => a.App.Name).Take(5).ToList()),
        };
    }
}
