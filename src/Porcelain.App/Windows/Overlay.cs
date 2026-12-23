using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Porcelain.Core;

namespace Porcelain.App;

internal static class Floating
{
    /// <summary>Keeps a window from taking the focus and leaves it out of pictures of the screen, including the app's own.</summary>
    public static void Prepare(Window window, bool clickThrough)
    {
        nint handle = new WindowInteropHelper(window).EnsureHandle();
        Native.SetWindowLong(handle, Native.ExStyle, Native.GetWindowLong(handle, Native.ExStyle) | Native.NoActivate | Native.ToolWindow | (clickThrough ? Native.ClickThrough : 0));
        Native.SetWindowDisplayAffinity(handle, 0x11);
        HwndSource.FromHwnd(handle)?.AddHook(KeepFocus);
    }

    // A click must leave the keyboard where it is, or an allowed action would have nowhere to type.
    private static nint KeepFocus(nint window, int message, nint w, nint l, ref bool handled)
    {
        const int mouseActivate = 0x21, noActivate = 3;
        if (message != mouseActivate) return 0;
        handled = true;
        return noActivate;
    }

    /// <summary>Puts a window at a place given in screen pixels. Windows may rescale it on the way to another monitor, so it is placed twice.</summary>
    public static void Place(Window window, Box at, nint under = -1)
    {
        nint handle = new WindowInteropHelper(window).Handle;
        for (int i = 0; i < 2; i++) Native.SetWindowPos(handle, under, (int)at.X, (int)at.Y, (int)at.Width, (int)at.Height, 0x10);
    }
}

/// <summary>Numbers, the grid and the highlight ring. One window covers one monitor and lets every click through.</summary>
internal sealed class Overlay : IOverlay
{
    private sealed class Sheet : FrameworkElement
    {
        public IReadOnlyList<(int Number, Box Bounds)> Marks = [];
        public Box? Grid, Ring;
        public Box Area;

        protected override void OnRender(DrawingContext d)
        {
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            Rect Local(Box b) => new((b.X - Area.X) / scale, (b.Y - Area.Y) / scale, b.Width / scale, b.Height / scale);
            Brush paper = Look.Brush("Paper"), cobalt = Look.Brush("Cobalt"), on = Look.Brush("OnCobalt");

            if (Grid is { } grid)
            {
                var r = Local(grid);
                var under = new Pen(paper, 4);
                var line = new Pen(cobalt, 1.5);
                foreach (var pen in (Pen[])[under, line])
                    for (int i = 1; i < 3; i++)
                    {
                        d.DrawLine(pen, new(r.X + r.Width * i / 3, r.Y), new(r.X + r.Width * i / 3, r.Bottom));
                        d.DrawLine(pen, new(r.X, r.Y + r.Height * i / 3), new(r.Right, r.Y + r.Height * i / 3));
                    }
                for (int i = 0; i < 9; i++)
                {
                    var middle = new Point(r.X + r.Width * (i % 3 + 0.5) / 3, r.Y + r.Height * (i / 3 + 0.5) / 3);
                    var text = Look.Words((i + 1).ToString(), 30, on, this);
                    d.DrawEllipse(cobalt, new Pen(paper, 3), middle, 28, 28);
                    d.DrawText(text, new(middle.X - text.Width / 2, middle.Y - text.Height / 2));
                }
            }
            if (Ring is { } ring)
            {
                var r = Local(ring);
                r.Inflate(5, 5);
                d.DrawRoundedRectangle(null, new Pen(paper, 7), r, 9, 9);
                d.DrawRoundedRectangle(null, new Pen(cobalt, 3.5), r, 9, 9);
            }
            foreach (var (number, bounds) in Marks)
            {
                var r = Local(bounds);
                var text = Look.Words(number.ToString(), 12.5, on, this);
                double width = text.Width + 9;
                // Beside the start of a control, so its own label stays readable.
                double x = Math.Clamp(r.X - width / 2, 0, Math.Max(0, ActualWidth - width)), y = Math.Clamp(r.Y - 6, 0, Math.Max(0, ActualHeight - 18));
                d.DrawRoundedRectangle(cobalt, new Pen(paper, 1.5), new(x, y, width, 18), 5, 5);
                d.DrawText(text, new(x + 4.5, y + (18 - text.Height) / 2));
            }
        }
    }

    private readonly Window window;
    private readonly Sheet sheet = new();

    public Overlay()
    {
        window = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false, ShowActivated = false,
            Topmost = true, ResizeMode = ResizeMode.NoResize, Title = "Porcelain marks", Content = sheet, IsHitTestVisible = false,
        };
        Floating.Prepare(window, clickThrough: true);
    }

    /// <summary>The window with the messages, which must never be covered by the numbers or the grid. -1 puts them above everything.</summary>
    public nint Under = -1;

    private void Show(Box near) => window.Dispatcher.Invoke(() =>
    {
        var area = Native.MonitorAt(Native.MonitorHandle(near.Center)).Monitor;
        sheet.Area = area;
        window.Show();
        Floating.Place(window, area, Under);
        sheet.InvalidateVisual();
    });

    public void Marks(IReadOnlyList<(int Number, Box Bounds)> marks) { if (marks.Count == 0) return; sheet.Marks = marks; Show(marks[0].Bounds); }
    public void Grid(Box area) { sheet.Grid = area; Show(area); }

    public void Highlight(Box? spot)
    {
        sheet.Ring = spot;
        if (spot is { } at) Show(at);
        else if (sheet.Marks.Count == 0 && sheet.Grid is null) Hide();
        else window.Dispatcher.Invoke(sheet.InvalidateVisual);
    }

    public void Hide() => window.Dispatcher.Invoke(() =>
    {
        (sheet.Marks, sheet.Grid, sheet.Ring) = ([], null, null);
        window.Hide();
    });
}
