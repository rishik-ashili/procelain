using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Interop.UIAutomationClient;
using Porcelain.Core;

namespace Porcelain.App;

/// <summary>The window the person is working in, which is never one of this app's own.</summary>
internal static class Front
{
    public static nint Window
    {
        get
        {
            nint window = Native.GetForegroundWindow();
            return window != 0 && Native.ProcessOf(window) != Environment.ProcessId ? window : Native.AppWindows().FirstOrDefault();
        }
    }

    /// <summary>Checks that the window may be controlled, and says why when it may not.</summary>
    public static nint Allowed(Settings settings)
    {
        nint window = Window;
        if (window == 0) throw new VoiceIssue("No window is open to work in.");
        string program = Programs.Name(window);
        if (Programs.Private(program)) throw new VoiceIssue("This is a protected window, so I leave it alone.");
        if (settings.OnlyApp.Length > 0 && !program.Equals(settings.OnlyApp, StringComparison.OrdinalIgnoreCase))
            throw new VoiceIssue($"Settings limit me to {settings.OnlyApp}, and another app is in front.");
        if (!Environment.IsPrivilegedProcess && Native.Elevated(Native.ProcessOf(window)))
            throw new VoiceIssue("This window runs as administrator, and Windows blocks me from it. Choose “Restart as administrator” in my tray menu to control it.");
        return window;
    }
}

/// <summary>
/// Writes text into the field that had the focus when the person began to speak. It writes once. If the field
/// changed, or the program does not show the new text, the words are kept for the person instead of sent again.
/// </summary>
internal sealed class Writer(Accessibility ui, Func<Settings> settings, Dispatcher dispatcher) : IWriter
{
    private sealed record Target(nint Window, nint Focus, IUIAutomationElement? Element);

    public Task<FieldSnapshot> CaptureAsync() => Task.Run(() =>
    {
        nint window = Front.Window;
        var element = ui.Focused();
        return new FieldSnapshot(Accessibility.Kind(element, window), Programs.Name(window), new Target(window, Accessibility.KeyboardFocus(window), element));
    });

    /// <summary>Waits for a text field, because a window that has just opened may not have its focus yet.</summary>
    public async Task<FieldSnapshot> CaptureTextAsync(CancellationToken stop)
    {
        for (int i = 0; ; i++)
        {
            var field = await CaptureAsync();
            if (field.Kind is FieldKind.Text or FieldKind.Protected or FieldKind.Terminal || i == 12) return field;
            await Task.Delay(200, stop);
        }
    }

    public void Copy(string text) => dispatcher.Invoke(() => Retry(() => Clipboard.SetText(text)));

    public async Task<WriteResult> WriteAsync(FieldSnapshot field, string text, CancellationToken stop)
    {
        if (field.Token is not Target target || text.Length == 0 || target is { Focus: 0, Element: null }) return WriteResult.Failed;
        if (field.Kind == FieldKind.Protected) throw new VoiceIssue("I never type in password fields.");
        if (field.Kind == FieldKind.Terminal)
        {
            // A line break in a terminal runs the command.
            if (!settings().TypeInTerminals) return WriteResult.Refused;
            text = text.Sub(@"\s*[\r\n]+\s*", " ").Trim();
        }
        await Send.ReleasedAsync(stop);
        return await Task.Run(async () =>
        {
            if (Front.Allowed(settings()) != target.Window || Accessibility.KeyboardFocus(target.Window) != target.Focus) return WriteResult.Moved;
            var element = target.Element;
            if (element is not null)
            {
                if (ui.Focused() is not { } now || !Accessibility.Same(now, element)) return WriteResult.Moved;
                if (Accessibility.Kind(now, target.Window) == FieldKind.Protected) return WriteResult.Refused;
            }
            string? Contents() => (element is null ? null : ui.FieldText(element)) ?? ClassicEdit.Text(target.Focus);
            string? before = Contents();
            var (left, right) = element is null ? default : ui.Around(element);
            if (left is null && right is null) (left, right) = ClassicEdit.Around(target.Focus);
            text = DictationFormat.Spaced(text, left, right);

            // Typing leaves the clipboard alone. Long text and line breaks are pasted, and so is anything sent to a place
            // that may not be a text field, where single letters could be shortcuts.
            Action? restore = null;
            if (field.Kind is FieldKind.Text or FieldKind.Terminal && text.Length <= 300 && !text.Any(char.IsControl)) Send.Characters(text);
            else
            {
                restore = dispatcher.Invoke(() => Place(text));
                await Task.Delay(40, stop);
                Send.Press(new(Modifiers.Control, 'V', "Ctrl+V"));
            }
            try
            {
                if (before is null) { await Task.Delay(700, CancellationToken.None); return WriteResult.Unverified; }
                string wanted = Plain(text), old = Plain(before);
                for (int i = 0; i < 20; i++)
                {
                    await Task.Delay(60, CancellationToken.None);
                    if (Contents() is { } after && Plain(after) is var fresh && fresh != old && Count(fresh, wanted) > Count(old, wanted)) return WriteResult.Verified;
                }
                return WriteResult.Unverified;
            }
            finally { if (restore is not null) { await Task.Delay(250, CancellationToken.None); dispatcher.Invoke(restore); } }
        }, stop);
    }

    // Programs differ in line endings and use special spaces, so only the visible characters are compared.
    private static string Plain(string text) => text.Sub(@"\s+", "");
    private static int Count(string text, string part)
    {
        if (part.Length == 0) return 0;
        int n = 0;
        for (int at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal)) n++;
        return n;
    }

    private static void Retry(Action action)
    {
        for (int i = 0; ; i++)
        {
            try { action(); return; }
            // Another program can hold the clipboard for a moment.
            catch (ExternalException) when (i < 8) { Thread.Sleep(30); }
            catch (ExternalException) { throw new VoiceIssue("Another program is using the clipboard. Please try again."); }
        }
    }

    /// <summary>Puts text on the clipboard and returns what puts the old contents back.</summary>
    private static Action Place(string text)
    {
        DataObject? old = null;
        Retry(() => old = Saved());
        Retry(() => Clipboard.SetDataObject(Unlisted(new DataObject(DataFormats.UnicodeText, text)), true));
        uint mine = Native.GetClipboardSequenceNumber();
        return () =>
        {
            // If the person copied something meanwhile, that is newer and stays.
            if (Native.GetClipboardSequenceNumber() != mine) return;
            try { Retry(() => { if (old is null) Clipboard.Clear(); else Clipboard.SetDataObject(Unlisted(old), true); }); } catch (VoiceIssue) { }
        };
    }

    private static DataObject? Saved()
    {
        if (Clipboard.GetDataObject() is not { } current) return null;
        string[] formats = current.GetFormats(false);
        if (formats.Length == 0) return null;
        var copy = new DataObject();
        int kept = 0;
        foreach (string format in formats)
            try { if (current.GetData(format, false) is { } data) { copy.SetData(format, data, false); kept++; } }
            catch (Exception e) when (e is ExternalException or OutOfMemoryException or NotSupportedException or System.Runtime.Serialization.SerializationException) { }
        return kept > 0 ? copy : throw new VoiceIssue("The clipboard holds something I couldn’t put back, so I didn’t paste over it.");
    }

    /// <summary>Asks clipboard managers and Windows' own history not to record this.</summary>
    private static DataObject Unlisted(DataObject data)
    {
        foreach (string format in (string[])["ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard"])
            data.SetData(format, new MemoryStream(new byte[4]), false);
        return data;
    }

    public string ClipboardText() => dispatcher.Invoke(() => { string text = ""; Retry(() => text = Clipboard.ContainsText() ? Clipboard.GetText() : ""); return text; });
}
