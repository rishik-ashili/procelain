using System.Runtime.InteropServices;
using Interop.UIAutomationClient;
using Porcelain.Core;

namespace Porcelain.App;

/// <summary>A read of one window. The elements stay on this side, and everything else sees only their ids.</summary>
internal sealed record WindowRead(ScreenSnapshot Screen, nint Window, IReadOnlyDictionary<int, IUIAutomationElement> Elements);

/// <summary>
/// Reads windows through UI Automation, the interface screen readers use. Call it from a background thread:
/// asking about this app's own windows from the interface thread would wait on itself.
/// </summary>
internal sealed class Accessibility
{
    // Property, control type and pattern numbers from UIAutomationClient.h.
    private const int ControlType = 30003, Name = 30005, HasFocus = 30008, Focusable = 30009, Enabled = 30010, ClassName = 30012, HelpText = 30013,
        Password = 30019, Offscreen = 30022, Bounds = 30001, Value = 30045, ReadOnly = 30046, Toggle = 30086, Selected = 30079, Expanded = 30070, TextEdit = 30149;
    private const int InvokePattern = 10000, SelectionItem = 10010, TogglePattern = 10015, ExpandCollapse = 10005, ScrollPattern = 10004, ScrollItem = 10017, ValuePattern = 10002, TextPattern = 10014;
    private const int MaxControls = 2500;

    private readonly IUIAutomation automation;
    private readonly IUIAutomationCacheRequest cache;

    public Accessibility()
    {
        automation = new CUIAutomation8();
        // Shorter waits for programs that hang. Without them everything still works, only slower.
        try { if (automation is IUIAutomation2 newer) { newer.ConnectionTimeout = 2500; newer.TransactionTimeout = 2500; newer.AutoSetFocus = 0; } }
        catch (Exception e) when (e is NotImplementedException or COMException) { }
        cache = automation.CreateCacheRequest();
        foreach (int p in (int[])[ControlType, Name, HasFocus, Focusable, Enabled, ClassName, HelpText, Password, Offscreen, Bounds, Value, ReadOnly, Toggle, Selected, Expanded, TextEdit]) cache.AddProperty(p);
    }

    private static string Role(int type) => type switch
    {
        50000 or 50035 => "button", 50002 => "check box", 50003 => "combo box", 50004 => "edit", 50005 => "link", 50006 => "image", 50007 or 50029 => "list item",
        50011 => "menu item", 50013 => "radio button", 50015 => "slider", 50019 => "tab", 50020 => "text", 50024 => "tree item", 50030 => "document", 50031 => "split button",
        50034 or 50037 => "heading", _ => "group",
    };

    private static T Read<T>(IUIAutomationElement e, int property, T otherwise)
    {
        try { return e.GetCachedPropertyValue(property) is T value ? value : otherwise; }
        catch (Exception) { return otherwise; }
    }

    /// <summary>True for an exception that means the other program went away, hung, refused or never offered this.</summary>
    private static bool Lost(Exception e) => e is COMException or InvalidOperationException or UnauthorizedAccessException or TimeoutException or NotImplementedException or InvalidCastException;

    /// <summary>Reads the controls of a window and of any menu or list it has open.</summary>
    public WindowRead ReadWindow(nint window, bool text, CancellationToken stop)
    {
        uint process = Native.ProcessOf(window);
        string path = Native.ImagePath(process), program = System.IO.Path.GetFileNameWithoutExtension(path);
        var screen = new ScreenSnapshot { Title = Native.Title(window), Process = program, App = Programs.FriendlyName(path, program), Window = Native.Bounds(window) };
        if (Programs.Private(program)) return new(screen with { Restricted = true }, window, new Dictionary<int, IUIAutomationElement>());

        var controls = new List<ControlInfo>();
        var elements = new Dictionary<int, IUIAutomationElement>();
        bool complete = true;
        IUIAutomationElement? document = null;
        foreach (nint part in Popups(window, process).Append(window))
        {
            stop.ThrowIfCancellationRequested();
            complete &= Collect(part, controls, elements, ref document);
            // Chromium builds its tree only after something asks for it, so an almost empty page is read once more.
            if (part == window && document is not null && controls.Count(c => c.Role is not "group") < 6)
            {
                Thread.Sleep(450);
                controls.Clear();
                elements.Clear();
                complete = Collect(part, controls, elements, ref document);
            }
        }
        string words = "";
        if (text)
        {
            words = document is null ? "" : TextOf(document, 12000, visibleOnly: true);
            if (words.Trim().Length < 40)
                words = string.Join('\n', controls.Where(c => c.Role is "text" or "heading" or "document" && !c.Protected).SelectMany(c => new[] { c.Name, c.Role == "document" ? c.Value : "" }).Where(t => t.Trim().Length > 0).Distinct());
        }
        return new(screen with { Controls = controls, Text = words, Complete = complete }, window, elements);
    }

    /// <summary>Menus, drop-down lists and dialogs of the same program that sit in front of the window.</summary>
    private static List<nint> Popups(nint window, uint process)
    {
        var found = new List<nint>();
        Native.EnumWindows((w, _) =>
        {
            if (w == window) return false;
            if (Native.IsWindowVisible(w) && !Native.Cloaked(w) && Native.ProcessOf(w) == process && !Native.Bounds(w).Empty) found.Add(w);
            return found.Count < 6;
        }, 0);
        return found;
    }

    private bool Collect(nint window, List<ControlInfo> controls, Dictionary<int, IUIAutomationElement> elements, ref IUIAutomationElement? document)
    {
        IUIAutomationElementArray all;
        try
        {
            var root = automation.ElementFromHandle(window);
            var visible = automation.CreateAndCondition(automation.ControlViewCondition, automation.CreatePropertyCondition(Offscreen, false));
            all = root.FindAllBuildCache(TreeScope.TreeScope_Descendants, visible, cache);
        }
        catch (Exception e) when (Lost(e)) { return false; }
        int count = all?.Length ?? 0;
        for (int i = 0; i < Math.Min(count, MaxControls); i++)
        {
            try
            {
                var e = all!.GetElement(i);
                if (Describe(e, controls.Count + 1) is not { } control) continue;
                if (control.Role == "document" && (document is null || control.Focused)) document = e;
                controls.Add(control);
                elements[control.Id] = e;
            }
            catch (Exception e) when (Lost(e)) { }
        }
        return count <= MaxControls;
    }

    private static ControlInfo? Describe(IUIAutomationElement e, int id)
    {
        string role = Role(Read(e, ControlType, 0));
        var box = Read<double[]?>(e, Bounds, null) is [var x, var y, var w, var h] && double.IsFinite(x) ? new Box(x, y, w, h) : default;
        if (box.Width < 2 || box.Height < 2) return null;
        bool secret = Read(e, Password, false), focused = Read(e, HasFocus, false);
        string name = Read(e, Name, "").DisplaySafe().Trim(), help = Read(e, HelpText, "").DisplaySafe().Trim();
        if (name.Length == 0) name = help;
        if (name.Length == 0 && role is "group" && !focused) return null;
        string state = role switch
        {
            "check box" or "button" => Read(e, Toggle, 2) switch { 1 => "on", 0 => role == "check box" ? "off" : "", _ => "" },
            "radio button" or "tab" or "list item" or "tree item" => Read(e, Selected, false) ? "selected" : "",
            _ => "",
        };
        string value = secret || role is not ("edit" or "combo box" or "slider" or "document") ? "" : Read(e, Value, "").DisplaySafe();
        return new(id, name.Abbreviated(400), role, box, Read(e, Enabled, true), value.Abbreviated(2000), secret, focused, state);
    }

    // MARK: Text

    public string TextOf(IUIAutomationElement e, int limit, bool visibleOnly)
    {
        try
        {
            if (e.GetCurrentPattern(TextPattern) is not IUIAutomationTextPattern pattern) return "";
            if (!visibleOnly) return pattern.DocumentRange.GetText(limit).DisplaySafe();
            var ranges = pattern.GetVisibleRanges();
            var parts = new List<string>();
            for (int i = 0; i < Math.Min(ranges.Length, 200) && parts.Sum(p => p.Length) < limit; i++) parts.Add(ranges.GetElement(i).GetText(limit));
            return string.Join('\n', parts).DisplaySafe().Abbreviated(limit);
        }
        catch (Exception error) when (Lost(error)) { return ""; }
    }

    /// <summary>The whole text of the page or document in a window, including the part that is scrolled away.</summary>
    public string PageText(WindowRead read)
    {
        var documents = read.Screen.Controls.Where(c => c.Role is "document" || c.Role == "edit" && c.Bounds.Height > 150 && !c.Protected)
            .OrderByDescending(c => c.Focused).ThenByDescending(c => c.Bounds.Width * c.Bounds.Height);
        foreach (var c in documents.Take(3))
        {
            string text = TextOf(read.Elements[c.Id], 60000, visibleOnly: false);
            if (text.Trim().Length > 60) return text;
        }
        return read.Screen.Text;
    }

    // MARK: The field with the focus

    public IUIAutomationElement? Focused()
    {
        try { return automation.GetFocusedElementBuildCache(cache); }
        catch (Exception e) when (Lost(e)) { return null; }
    }

    public static FieldKind Kind(IUIAutomationElement? e, nint window)
    {
        string program = Programs.Name(window);
        if (Programs.Private(program)) return FieldKind.Protected;
        if (Programs.Terminal(program, Native.Class(window))) return FieldKind.Terminal;
        if (e is not null && Read(e, Password, false)) return FieldKind.Protected;
        if (ClassicEdit.Kind(KeyboardFocus(window)) is { } classic) return classic;
        if (e is null) return HasCaret(window) ? FieldKind.Text : FieldKind.Unknown;
        if (Read(e, ClassName, "").Contains("xterm", StringComparison.OrdinalIgnoreCase)) return FieldKind.Terminal;
        if (!Read(e, Enabled, true)) return FieldKind.Other;
        int type = Read(e, ControlType, 0);
        bool readOnly = Read(e, ReadOnly, false);
        if (Read(e, TextEdit, false) && !readOnly) return FieldKind.Text;
        if (type == 50004 && !readOnly) return FieldKind.Text;
        if (type is 50030 or 50003 or 50033 or 50026 && HasCaret(window)) return FieldKind.Text;
        return FieldKind.Other;
    }

    private static bool HasCaret(nint window)
    {
        var info = new Native.GuiThread { Size = Marshal.SizeOf<Native.GuiThread>() };
        return Native.GetGUIThreadInfo(Native.GetWindowThreadProcessId(window, out _), ref info) && info.Caret != 0;
    }

    public static string NameOf(IUIAutomationElement e) => Read(e, Name, "");

    /// <summary>Null when the program gives its controls no identity.</summary>
    private static bool? Identical(IUIAutomationElement a, IUIAutomationElement b)
    {
        try { return a.GetRuntimeId() is int[] { Length: > 0 } first && b.GetRuntimeId() is int[] { Length: > 0 } second ? first.AsSpan().SequenceEqual(second) : null; }
        catch (NotImplementedException) { return null; }
        catch (Exception e) when (Lost(e)) { return false; }
    }

    /// <summary>True when both are the same field. The caller has already checked that the same window has the keyboard.</summary>
    public static bool Same(IUIAutomationElement a, IUIAutomationElement b) => Identical(a, b) ?? true;

    /// <summary>The window inside a program that receives what is typed.</summary>
    public static nint KeyboardFocus(nint window)
    {
        var info = new Native.GuiThread { Size = Marshal.SizeOf<Native.GuiThread>() };
        return Native.GetGUIThreadInfo(Native.GetWindowThreadProcessId(window, out _), ref info) ? info.Focus : 0;
    }

    /// <summary>The text of a field now, or null when the program does not tell.</summary>
    public string? FieldText(IUIAutomationElement e)
    {
        try
        {
            if (e.GetCurrentPattern(TextPattern) is IUIAutomationTextPattern text) return text.DocumentRange.GetText(200000);
            if (e.GetCurrentPattern(ValuePattern) is IUIAutomationValuePattern value) return value.CurrentValue;
        }
        catch (Exception error) when (Lost(error)) { }
        return null;
    }

    public string Selection(IUIAutomationElement e)
    {
        try
        {
            if (e.GetCurrentPattern(TextPattern) is not IUIAutomationTextPattern pattern) return "";
            var ranges = pattern.GetSelection();
            return ranges is null || ranges.Length == 0 ? "" : ranges.GetElement(0).GetText(20000).DisplaySafe();
        }
        catch (Exception error) when (Lost(error)) { return ""; }
    }

    /// <summary>The characters on each side of the selection, so dictated words can be spaced correctly.</summary>
    public (char? Before, char? After) Around(IUIAutomationElement e)
    {
        try
        {
            if (e.GetCurrentPattern(TextPattern) is not IUIAutomationTextPattern pattern) return default;
            var ranges = pattern.GetSelection();
            if (ranges is null || ranges.Length == 0) return default;
            var before = ranges.GetElement(0).Clone();
            before.MoveEndpointByRange(TextPatternRangeEndpoint.TextPatternRangeEndpoint_End, before, TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start);
            before.MoveEndpointByUnit(TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start, TextUnit.TextUnit_Character, -1);
            var after = ranges.GetElement(0).Clone();
            after.MoveEndpointByRange(TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start, after, TextPatternRangeEndpoint.TextPatternRangeEndpoint_End);
            after.MoveEndpointByUnit(TextPatternRangeEndpoint.TextPatternRangeEndpoint_End, TextUnit.TextUnit_Character, 1);
            string b = before.GetText(2), a = after.GetText(2);
            return (b.Length > 0 ? b[^1] : null, a.Length > 0 ? a[0] : null);
        }
        catch (Exception error) when (Lost(error)) { return default; }
    }

    // MARK: Acting

    /// <summary>True when the control still has the name and place it had when it was found.</summary>
    public static bool Unchanged(IUIAutomationElement e, ControlInfo was)
    {
        try
        {
            var r = e.CurrentBoundingRectangle;
            string name = (e.CurrentName ?? "").DisplaySafe().Trim();
            return Math.Abs(r.left - was.Bounds.X) < 4 && Math.Abs(r.top - was.Bounds.Y) < 4 && (name.Length == 0 || name.Abbreviated(400) == was.Name) && e.CurrentIsEnabled != 0;
        }
        catch (Exception error) when (Lost(error)) { return false; }
    }

    /// <summary>Uses the control's own action, which works even when something covers it. False when it has none.</summary>
    public static bool Activate(IUIAutomationElement e, string role)
    {
        try
        {
            if (role is "check box" or "toggle" && e.GetCurrentPattern(TogglePattern) is IUIAutomationTogglePattern toggle) { toggle.Toggle(); return true; }
            if (role is "radio button" or "tab" && e.GetCurrentPattern(SelectionItem) is IUIAutomationSelectionItemPattern select) { select.Select(); return true; }
            if (role is "button" or "link" or "menu item" or "split button" && e.GetCurrentPattern(InvokePattern) is IUIAutomationInvokePattern invoke) { invoke.Invoke(); return true; }
            if (role is "menu item" or "combo box" && e.GetCurrentPattern(ExpandCollapse) is IUIAutomationExpandCollapsePattern open)
            {
                if (open.CurrentExpandCollapseState == ExpandCollapseState.ExpandCollapseState_Expanded) open.Collapse(); else open.Expand();
                return true;
            }
        }
        // The time limit is reached when the action opens a dialog that waits for an answer. It has happened, so it must not be repeated.
        catch (COMException error) when (error.HResult is unchecked((int)0x80131505) or unchecked((int)0x80040201) && role != "") { return true; }
        catch (Exception error) when (Lost(error)) { }
        return false;
    }

    /// <summary>True when a click at this point would reach the control and not something in front of it.</summary>
    public bool Reachable(IUIAutomationElement e, double x, double y)
    {
        try
        {
            var hit = automation.ElementFromPoint(new tagPOINT { x = (int)x, y = (int)y });
            var walker = automation.ControlViewWalker;
            foreach (var (from, to) in new[] { (hit, e), (e, hit) })
                for (IUIAutomationElement? at = from; at is not null; at = walker.GetParentElement(at))
                    if (Identical(at, to) != false) return true;
            return false;
        }
        catch (Exception error) when (Lost(error)) { return true; }
    }

    public static bool Focus(IUIAutomationElement e)
    {
        try { e.SetFocus(); return true; }
        catch (Exception error) when (Lost(error)) { return false; }
    }

    /// <summary>Looks for a control by name in the scrolled-away part of a window and brings it into view.</summary>
    public bool Reveal(nint window, string label)
    {
        try
        {
            var condition = automation.CreateAndCondition(automation.CreatePropertyCondition(Offscreen, true),
                automation.CreatePropertyConditionEx(Name, label, PropertyConditionFlags.PropertyConditionFlags_IgnoreCase | PropertyConditionFlags.PropertyConditionFlags_MatchSubstring));
            var found = automation.ElementFromHandle(window).FindAll(TreeScope.TreeScope_Descendants, condition);
            for (int i = 0; i < Math.Min(found?.Length ?? 0, 20); i++)
                if (found!.GetElement(i).GetCurrentPattern(ScrollItem) is IUIAutomationScrollItemPattern item) { item.ScrollIntoView(); return true; }
        }
        catch (Exception error) when (Lost(error)) { }
        return false;
    }

    /// <summary>Scrolls the largest scrolling area of a window to its start or end.</summary>
    public bool ScrollToEnd(nint window, Direction direction)
    {
        try
        {
            var areas = automation.ElementFromHandle(window).FindAll(TreeScope.TreeScope_Subtree, automation.CreatePropertyCondition(30034, true));
            IUIAutomationScrollPattern? best = null;
            double size = 0;
            for (int i = 0; i < Math.Min(areas?.Length ?? 0, 100); i++)
            {
                var e = areas!.GetElement(i);
                var r = e.CurrentBoundingRectangle;
                double area = Math.Max(0, r.right - r.left) * (double)Math.Max(0, r.bottom - r.top);
                if (area > size && e.GetCurrentPattern(ScrollPattern) is IUIAutomationScrollPattern p && p.CurrentVerticallyScrollable != 0) (best, size) = (p, area);
            }
            if (best is null) return false;
            best.SetScrollPercent(-1, direction == Direction.Up ? 0 : 100);
            return true;
        }
        catch (Exception error) when (Lost(error)) { return false; }
    }
}
