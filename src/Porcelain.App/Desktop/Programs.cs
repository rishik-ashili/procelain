using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using Porcelain.Core;

namespace Porcelain.App;

/// <summary>Installed and running apps: finding, starting, switching to and closing them.</summary>
internal sealed class Programs
{
    private static readonly HashSet<string> Terminals = new(StringComparer.OrdinalIgnoreCase)
    {
        "WindowsTerminal", "OpenConsole", "conhost", "cmd", "powershell", "pwsh", "powershell_ise", "bash", "wsl", "mintty", "putty", "kitty", "alacritty",
        "wezterm-gui", "ConEmu", "ConEmu64", "Hyper", "Tabby", "WindTerm", "MobaXterm", "SecureCRT", "warp",
    };
    // Password managers and Windows' own sign-in and permission windows are never read or controlled.
    private static readonly HashSet<string> Hidden = new(StringComparer.OrdinalIgnoreCase)
    {
        "1Password", "Bitwarden", "KeePass", "KeePassXC", "Dashlane", "LastPass", "Enpass", "NordPass", "ProtonPass", "Keeper", "RoboForm", "keepassxc-proxy",
        "CredentialUIBroker", "consent", "LogonUI", "LockApp", "SecurityHealthUI", "SecHealthUI", "WindowsHello",
    };

    private static readonly ConcurrentDictionary<string, string> names = new();
    private volatile IReadOnlyList<AppEntry> installed = [];

    public static bool Private(string program) => Hidden.Contains(program) || program.StartsWith("1Password", StringComparison.OrdinalIgnoreCase);
    public static bool Terminal(string program, string windowClass) =>
        Terminals.Contains(program) || windowClass is "ConsoleWindowClass" or "CASCADIA_HOSTING_WINDOW_CLASS" or "PseudoConsoleWindow" or "mintty" or "PuTTY";
    public static string Name(nint window) => Path.GetFileNameWithoutExtension(Native.ImagePath(Native.ProcessOf(window)));

    public static string FriendlyName(string path, string program) => names.GetOrAdd(path.Length > 0 ? path : program, _ =>
    {
        if (program.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return "File Explorer";
        try { if (path.Length > 0 && FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim() is { Length: > 1 and < 60 } d) return d.Sub(@"(?:\.exe| application)$", ""); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return program;
    });

    public IReadOnlyList<AppEntry> Installed => installed;

    /// <summary>Lists what the Start menu shows. This takes a second or two, so it runs in the background.</summary>
    public Task RefreshAsync()
    {
        var done = new TaskCompletionSource();
        // The Windows shell needs a single-threaded apartment.
        var thread = new Thread(() => { try { installed = List(); } finally { done.TrySetResult(); } }) { IsBackground = true, Name = "App list" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    private static List<AppEntry> List()
    {
        var found = new List<AppEntry>();
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            foreach (dynamic item in shell.NameSpace("shell:AppsFolder").Items())
            {
                string name = item.Name, id = item.Path;
                if (!id.Has(@"^https?:|\.(?:url|html?|txt|chm|pdf|rtf)$")) found.Add(new(name.DisplaySafe(), "app:" + id));
            }
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or ArgumentNullException or NullReferenceException) { }
        if (found.Count == 0)
            foreach (var root in (Environment.SpecialFolder[])[Environment.SpecialFolder.CommonStartMenu, Environment.SpecialFolder.StartMenu])
                try { found.AddRange(Directory.EnumerateFiles(Environment.GetFolderPath(root), "*.lnk", SearchOption.AllDirectories).Select(f => new AppEntry(Path.GetFileNameWithoutExtension(f), "file:" + f))); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        void Folder(string name, string target) { if (!found.Any(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) found.Add(new(name, "folder:" + target)); }
        Folder("Downloads", "shell:Downloads"); Folder("Documents", "shell:Personal"); Folder("Pictures", "shell:My Pictures"); Folder("Videos", "shell:My Video");
        Folder("Desktop folder", "shell:Desktop"); Folder("Recycle Bin", "shell:RecycleBinFolder"); Folder("This PC", "shell:MyComputerFolder");
        Folder("File Explorer", "shell:MyComputerFolder");
        return found.DistinctBy(a => a.Name).ToList();
    }

    private static string RunningName(nint window)
    {
        uint process = Native.ProcessOf(window);
        string path = Native.ImagePath(process), program = Path.GetFileNameWithoutExtension(path);
        // Store apps share a host process, and their window title is the app's name.
        return program.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) ? Native.Title(window).Split(" - ")[^1] : FriendlyName(path, program);
    }

    public IReadOnlyList<(string Name, nint Window)> Running() => Native.AppWindows().Select(w => (RunningName(w), w)).ToList();

    /// <summary>Finds an app among the open windows first, then among everything installed.</summary>
    public AppMatch Find(string spoken) =>
        AppNames.Match(spoken, Running().Select(r => new AppEntry(r.Name, "window:" + r.Window)).DistinctBy(a => a.Name).ToList()) is AppMatch.Found open ? open
            : AppNames.Match(spoken, installed);

    public nint? WindowOf(AppEntry app)
    {
        if (app.Launch.StartsWith("window:", StringComparison.Ordinal)) return nint.Parse(app.Launch[7..]);
        if (app.Launch.StartsWith("folder:", StringComparison.Ordinal)) return null;
        string key = app.Name.WordsOnly();
        foreach (var (name, window) in Running())
        {
            string running = name.WordsOnly();
            if (running == key || running.Length > 3 && (key.EndsWith(" " + running, StringComparison.Ordinal) || running.EndsWith(" " + key, StringComparison.Ordinal))) return window;
            if (app.Launch.StartsWith("app:", StringComparison.Ordinal) && Native.AppId(Native.ProcessOf(window)) is { Length: > 0 } id && app.Launch[4..].Equals(id, StringComparison.OrdinalIgnoreCase)) return window;
        }
        return null;
    }

    public static void Start(AppEntry app)
    {
        var (kind, target) = (app.Launch[..app.Launch.IndexOf(':')], app.Launch[(app.Launch.IndexOf(':') + 1)..]);
        var info = kind == "file" ? new ProcessStartInfo(target) { UseShellExecute = true }
            : new ProcessStartInfo("explorer.exe") { UseShellExecute = false, ArgumentList = { kind == "app" ? "shell:AppsFolder\\" + target : target } };
        try { Process.Start(info)?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { throw new VoiceIssue($"Windows couldn’t start {app.Name}."); }
    }

    public static void Browse(string url)
    {
        if (Grammar.SiteAddress(url) is not { } safe) throw new VoiceIssue("That isn’t a web address I can open.");
        try { Process.Start(new ProcessStartInfo(safe) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { throw new VoiceIssue("Windows has no default web browser set."); }
    }

    /// <summary>Brings a window to the front and says whether it got there.</summary>
    public static async Task<bool> ActivateAsync(nint window, CancellationToken stop)
    {
        if (!Native.IsWindow(window)) return false;
        if (Native.IsIconic(window)) Native.ShowWindow(window, 9);
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (Front(window)) return true;
            // Windows lets a program change the front window only if it sent the last input, so send a key that means nothing.
            Send.Tap(0xE8);
            uint own = Native.GetCurrentThreadId(), front = Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out _);
            bool attached = attempt > 0 && front != 0 && front != own && Native.AttachThreadInput(own, front, true);
            Native.SetForegroundWindow(window);
            if (attached) Native.AttachThreadInput(own, front, false);
            await Task.Delay(80 + attempt * 80, stop);
        }
        return Front(window);
    }

    private static bool Front(nint window) => Native.GetForegroundWindow() is var f && (f == window || Native.GetAncestor(f, 3) == window);
}
