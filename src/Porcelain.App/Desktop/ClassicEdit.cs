using System.Runtime.InteropServices;
using Porcelain.Core;

namespace Porcelain.App;

/// <summary>
/// Text fields made from the original Windows edit controls. Some older programs, and editors such as Notepad++,
/// do not describe them to screen readers, but the controls still answer Windows messages.
/// </summary>
internal static class ClassicEdit
{
    private const uint GetText = 0x0D, GetTextLength = 0x0E, GetSel = 0xB0;
    private const long PasswordStyle = 0x20, ReadOnlyStyle = 0x800;

    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeoutW(nint window, uint message, nint w, [Out] char[]? text, uint flags, uint milliseconds, out nint result);
    [DllImport("user32")]
    private static extern nint SendMessageTimeoutW(nint window, uint message, out int start, out int end, uint flags, uint milliseconds, out nint result);

    private static bool IsEdit(nint control) => Native.Class(control).Has(@"^(?:T?Edit|TMemo|T?RichEdit.*|WindowsForms10\.(?:EDIT|RichEdit).*)$");

    /// <summary>Null when the control is not one of these.</summary>
    public static FieldKind? Kind(nint control)
    {
        if (control == 0) return null;
        long style = Native.GetWindowLong(control, -16);
        if (Native.Class(control) == "Scintilla") return FieldKind.Text;
        return !IsEdit(control) ? null : (style & PasswordStyle) != 0 ? FieldKind.Protected : (style & ReadOnlyStyle) != 0 ? FieldKind.Other : FieldKind.Text;
    }

    public static string? Text(nint control)
    {
        if (control == 0 || !IsEdit(control) || Kind(control) == FieldKind.Protected) return null;
        if (SendMessageTimeoutW(control, GetTextLength, 0, null, 2, 500, out nint length) == 0 || length > 500_000) return null;
        var text = new char[length + 1];
        return SendMessageTimeoutW(control, GetText, text.Length, text, 2, 1000, out nint got) == 0 ? null : new string(text, 0, (int)Math.Min(got, length));
    }

    /// <summary>The characters on each side of the selection.</summary>
    public static (char? Before, char? After) Around(nint control)
    {
        if (Text(control) is not { } text || SendMessageTimeoutW(control, GetSel, out int start, out int end, 2, 500, out _) == 0) return default;
        return (start > 0 && start <= text.Length ? text[start - 1] : null, end >= 0 && end < text.Length ? text[end] : null);
    }
}
