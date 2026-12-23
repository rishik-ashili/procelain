using System.Runtime.InteropServices;
using System.Text;
using Porcelain.Core;

namespace Porcelain.App;

/// <summary>The Win32 calls the app needs, and small helpers that hide their details.</summary>
internal static partial class Native
{
    /// <summary>Marks every key and click this app sends, so its own hooks can ignore them.</summary>
    public static readonly nint Signature = 0x50524331;

    [StructLayout(LayoutKind.Sequential)] public struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct KeyboardInput { public ushort Vk, Scan; public uint Flags, Time; public nint Extra; }
    [StructLayout(LayoutKind.Sequential)]
    public struct MouseInput { public int X, Y; public uint Data, Flags, Time; public nint Extra; }
    [StructLayout(LayoutKind.Explicit)]
    public struct InputUnion { [FieldOffset(0)] public MouseInput Mouse; [FieldOffset(0)] public KeyboardInput Key; }
    [StructLayout(LayoutKind.Sequential)]
    public struct Input { public uint Type; public InputUnion Data; }

    [StructLayout(LayoutKind.Sequential)]
    public struct KeyboardHook { public uint Vk, Scan, Flags, Time; public nint Extra; }
    [StructLayout(LayoutKind.Sequential)]
    public struct MouseHook { public Point At; public uint Data, Flags, Time; public nint Extra; }
    [StructLayout(LayoutKind.Sequential)]
    public struct Message { public nint Window; public uint Id; public nint W, L; public uint Time; public Point At; public uint Private; }
    [StructLayout(LayoutKind.Sequential)]
    public struct GuiThread { public int Size, Flags; public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret; public Rect CaretBox; }
    [StructLayout(LayoutKind.Sequential)]
    public struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }

    public delegate nint HookProc(int code, nint w, nint l);
    public delegate bool WindowProc(nint window, nint l);

    [DllImport("user32", SetLastError = true)] public static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32", SetLastError = true)] public static extern nint SetWindowsHookExW(int id, HookProc proc, nint module, uint thread);
    [DllImport("user32")] public static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32")] public static extern nint CallNextHookEx(nint hook, int code, nint w, nint l);
    [DllImport("user32")] public static extern int GetMessageW(out Message message, nint window, uint min, uint max);
    [DllImport("user32")] public static extern bool PostThreadMessageW(uint thread, uint message, nint w, nint l);
    [DllImport("kernel32")] public static extern uint GetCurrentThreadId();
    [DllImport("kernel32", CharSet = CharSet.Unicode)] public static extern nint GetModuleHandleW(string? name);
    [DllImport("user32")] public static extern short GetAsyncKeyState(int vk);
    [DllImport("user32")] public static extern uint MapVirtualKeyW(uint code, uint type);
    [DllImport("user32")] public static extern bool GetCursorPos(out Point at);
    [DllImport("user32")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32")] public static extern int GetSystemMetrics(int index);

    [DllImport("user32")] public static extern nint GetForegroundWindow();
    [DllImport("user32")] public static extern bool SetForegroundWindow(nint window);
    [DllImport("user32")] public static extern bool ShowWindow(nint window, int command);
    [DllImport("user32")] public static extern bool PostMessageW(nint window, uint message, nint w, nint l);
    [DllImport("user32")] public static extern bool IsWindow(nint window);
    [DllImport("user32")] public static extern bool IsWindowVisible(nint window);
    [DllImport("user32")] public static extern bool IsIconic(nint window);
    [DllImport("user32")] public static extern bool IsZoomed(nint window);
    [DllImport("user32")] public static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32")] public static extern nint GetWindow(nint window, uint relation);
    [DllImport("user32")] public static extern nint GetAncestor(nint window, uint relation);
    [DllImport("user32")] public static extern nint WindowFromPoint(Point at);
    [DllImport("user32")] public static extern bool EnumWindows(WindowProc proc, nint l);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern nint FindWindowW(string? name, string? title);
    [DllImport("user32")] public static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(nint window, StringBuilder text, int size);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint window, StringBuilder text, int size);
    [DllImport("user32", EntryPoint = "GetWindowLongPtrW")] public static extern nint GetWindowLong(nint window, int index);
    [DllImport("user32", EntryPoint = "SetWindowLongPtrW")] public static extern nint SetWindowLong(nint window, int index, nint value);
    [DllImport("user32")] public static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32")] public static extern bool SetWindowDisplayAffinity(nint window, uint affinity);
    [DllImport("user32")] public static extern bool GetGUIThreadInfo(uint thread, ref GuiThread info);
    [DllImport("user32")] public static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("user32")] public static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32")] public static extern nint MonitorFromPoint(Point at, uint flags);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32")] public static extern bool LockWorkStation();
    [DllImport("user32")] public static extern uint GetClipboardSequenceNumber();
    [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out Rect value, int size);
    [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
    [DllImport("kernel32")] private static extern nint OpenProcess(uint access, bool inherit, uint id);
    [DllImport("kernel32")] private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(nint process, uint flags, StringBuilder name, ref int size);
    [DllImport("advapi32", SetLastError = true)] private static extern bool OpenProcessToken(nint process, uint access, out nint token);
    [DllImport("advapi32")] private static extern bool GetTokenInformation(nint token, int kind, out int value, int size, out int needed);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern int GetApplicationUserModelId(nint process, ref uint length, StringBuilder id);

    public const uint WmClose = 0x10, WmQuit = 0x12;
    public const int ExStyle = -20;
    public const nint NoActivate = 0x08000000, ToolWindow = 0x80, ClickThrough = 0x20;

    public static string Title(nint window) { var b = new StringBuilder(512); GetWindowTextW(window, b, b.Capacity); return b.ToString().DisplaySafe(); }
    public static string Class(nint window) { var b = new StringBuilder(256); GetClassNameW(window, b, b.Capacity); return b.ToString(); }
    public static uint ProcessOf(nint window) { GetWindowThreadProcessId(window, out uint id); return id; }

    /// <summary>The visible edges of a window, without the invisible border Windows adds for resizing.</summary>
    public static Box Bounds(nint window)
    {
        if (DwmGetWindowAttribute(window, 9, out Rect r, Marshal.SizeOf<Rect>()) != 0 || r.Right <= r.Left) GetWindowRect(window, out r);
        return new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    /// <summary>True for a window that exists but is hidden by Windows, as on another virtual desktop.</summary>
    public static bool Cloaked(nint window) => DwmGetWindowAttribute(window, 14, out int cloaked, 4) == 0 && cloaked != 0;

    public static (Box Monitor, Box Work) MonitorOf(nint window) => MonitorAt(MonitorFromWindow(window, 2));
    public static nint MonitorHandle((double X, double Y) at) => MonitorFromPoint(new() { X = (int)at.X, Y = (int)at.Y }, 2);

    public static (Box Monitor, Box Work) MonitorAt(nint monitor)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfoW(monitor, ref info);
        static Box B(Rect r) => new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        return (B(info.Monitor), B(info.Work));
    }

    public static string ImagePath(uint process)
    {
        nint handle = OpenProcess(0x1000, false, process);
        if (handle == 0) return "";
        try
        {
            var b = new StringBuilder(1024);
            int size = b.Capacity;
            return QueryFullProcessImageNameW(handle, 0, b, ref size) ? b.ToString() : "";
        }
        finally { CloseHandle(handle); }
    }

    public static string AppId(uint process)
    {
        nint handle = OpenProcess(0x1000, false, process);
        if (handle == 0) return "";
        try
        {
            uint length = 256;
            var b = new StringBuilder((int)length);
            return GetApplicationUserModelId(handle, ref length, b) == 0 ? b.ToString() : "";
        }
        catch (EntryPointNotFoundException) { return ""; }
        finally { CloseHandle(handle); }
    }

    /// <summary>True when the process runs as administrator. Windows drops input from ordinary programs to such windows.</summary>
    public static bool Elevated(uint process)
    {
        nint handle = OpenProcess(0x1000, false, process);
        if (handle == 0) return false;
        try
        {
            if (!OpenProcessToken(handle, 8, out nint token)) return Marshal.GetLastWin32Error() == 5;
            try { return GetTokenInformation(token, 20, out int elevated, 4, out _) && elevated != 0; }
            finally { CloseHandle(token); }
        }
        finally { CloseHandle(handle); }
    }

    /// <summary>Top-level windows a person can switch to, front to back.</summary>
    public static List<nint> AppWindows()
    {
        var found = new List<nint>();
        uint own = (uint)Environment.ProcessId;
        EnumWindows((w, _) =>
        {
            if (!IsWindowVisible(w) || Cloaked(w) || ProcessOf(w) == own) return true;
            long style = GetWindowLong(w, ExStyle);
            bool tool = (style & ToolWindow) != 0, forced = (style & 0x40000) != 0;
            if (tool && !forced || GetWindow(w, 4) != 0 && !forced || Title(w).Length == 0) return true;
            if (Class(w) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Windows.UI.Core.CoreWindow") return true;
            found.Add(w);
            return true;
        }, 0);
        return found;
    }
}
