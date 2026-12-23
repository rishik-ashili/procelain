using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Porcelain.App;

/// <summary>A line to type requests in, for people who can't or don't want to speak. The up arrow brings back the last one.</summary>
internal sealed partial class CommandBox : Window
{
    private nint before;
    private string last = "";

    /// <summary>The words, and the window that was in front before this one opened.</summary>
    public event Action<string, nint>? Submitted;

    public CommandBox()
    {
        InitializeComponent();
        nint handle = new WindowInteropHelper(this).EnsureHandle();
        Native.SetWindowLong(handle, Native.ExStyle, Native.GetWindowLong(handle, Native.ExStyle) | Native.ToolWindow);
        Native.SetWindowDisplayAffinity(handle, 0x11);
        Deactivated += (_, _) => Hide();
        PreviewKeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case Key.Escape: Leave(); e.Handled = true; break;
                case Key.Up when Words.Text.Length == 0: Words.Text = last; Words.CaretIndex = last.Length; e.Handled = true; break;
                case Key.Enter when Words.Text.Trim().Length > 0:
                    last = Words.Text.Trim();
                    Words.Clear();
                    Leave();
                    Submitted?.Invoke(last, before);
                    e.Handled = true;
                    break;
            }
        };
    }

    private void Leave() { Hide(); if (before != 0) Native.SetForegroundWindow(before); }

    public void Open()
    {
        before = Front.Window;
        var work = Native.MonitorOf(before).Work;
        Show();
        nint handle = new WindowInteropHelper(this).Handle;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        Native.SetWindowPos(handle, -1, (int)(work.X + (work.Width - ActualWidth * scale) / 2), (int)(work.Y + work.Height * 0.24), 0, 0, 0x1);
        Send.Tap(0xE8);
        Activate();
        Native.SetForegroundWindow(handle);
        Words.Focus();
        Words.SelectAll();
    }
}
