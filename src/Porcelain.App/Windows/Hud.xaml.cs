using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Porcelain.Core;

namespace Porcelain.App;

internal sealed record HudView(Mood Mood, string Caption, Notice? Notice = null, bool Visible = true);

/// <summary>The disc at the bottom of the screen, the line of words beside it, and the card above it. It never takes the focus.</summary>
internal sealed partial class Hud : Window
{
    private Disc? disc;
    private HudView view = new(Mood.Rest, "", Visible: false);
    private nint monitor;

    public event Action? OrbClicked, OrbMenu, Cancelled, Dismissed, Copied, Discarded;
    public event Action<Guid>? Approved;

    public Hud()
    {
        InitializeComponent();
        Floating.Prepare(this, clickThrough: false);
        Orb.ApplyTemplate();
        disc = Orb.Template.FindName("DiscPart", Orb) as Disc;
        Orb.Click += (_, _) => OrbClicked?.Invoke();
        Orb.MouseRightButtonUp += (_, _) => OrbMenu?.Invoke();
        CloseButton.Click += (_, _) => { if (view.Notice?.Kind is NoticeKind.Review or NoticeKind.Question) Cancelled?.Invoke(); else Dismissed?.Invoke(); };
        Main.Click += (_, _) =>
        {
            if (view.Notice is { Kind: NoticeKind.Review, Approval: { } id }) Approved?.Invoke(id);
            else if (view.Notice?.Kind == NoticeKind.Recovery) Copied?.Invoke();
        };
        Second.Click += (_, _) => { if (view.Notice?.Kind == NoticeKind.Recovery) Discarded?.Invoke(); else Cancelled?.Invoke(); };
        Deactivated += (_, _) => Native.SetWindowPos(new WindowInteropHelper(this).Handle, -1, 0, 0, 0, 0, 0x13);
    }

    public double Level { set { if (disc is not null) disc.Level = value; } }

    public void Show(HudView next)
    {
        bool appearing = next.Visible && !IsVisible;
        // While something is going on it stays where it is. At rest it follows the person to another monitor.
        if (next.Visible && (appearing || view.Mood == Mood.Rest && view.Notice is null)) Move();
        view = next;
        if (!next.Visible) { Hide(); return; }
        // The numbers and the grid are also always on top, and a card must not end up under them.
        if (appearing || next.Notice is not null) Native.SetWindowPos(new WindowInteropHelper(this).Handle, -1, 0, 0, 0, 0, 0x13);

        if (disc is not null) disc.Mood = next.Mood;
        Caption.Text = next.Caption;
        Caption.Visibility = next.Caption.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Pill.Opacity = next.Mood == Mood.Rest && next.Caption.Length == 0 ? 0.82 : 1;
        Orb.ToolTip = next.Mood == Mood.Rest ? "Click to talk hands-free. Right-click for more." : null;

        var notice = next.Notice;
        Card.Visibility = notice is null ? Visibility.Collapsed : Visibility.Visible;
        if (notice is null) return;
        bool longer = CardBody.Text != notice.Body;
        CardTitle.Text = notice.Title;
        CardTitle.Foreground = Look.Brush(notice.Kind == NoticeKind.Problem ? "Alarm" : "Ink");
        CardBody.Text = notice.Body;
        Scroll.Visibility = notice.Body.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (longer) { if (next.Mood == Mood.Listening) Scroll.ScrollToEnd(); else Scroll.ScrollToTop(); }
        (string? main, string? second) = notice.Kind switch
        {
            NoticeKind.Review => ("Allow", "Cancel"), NoticeKind.Recovery => ("Copy text", "Discard"), NoticeKind.Question => (null, "Cancel"), _ => ((string?)null, (string?)null),
        };
        Main.Content = main;
        Second.Content = second;
        Main.Visibility = main is null ? Visibility.Collapsed : Visibility.Visible;
        Second.Visibility = second is null ? Visibility.Collapsed : Visibility.Visible;
        Buttons.Visibility = main is null && second is null ? Visibility.Collapsed : Visibility.Visible;
        CloseButton.Visibility = main is null && second is null ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Goes to the bottom middle of the monitor the person is working on.</summary>
    private void Move()
    {
        nint at = Native.MonitorFromWindow(Front.Window, 1);
        if (IsVisible && at == monitor) return;
        monitor = at;
        var work = Native.MonitorAt(at).Work;
        nint handle = new WindowInteropHelper(this).Handle;
        if (!IsVisible) base.Show();
        for (int i = 0; i < 2; i++)
        {
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            int width = (int)(Width * scale), height = (int)Math.Min(Height * scale, work.Height);
            Native.SetWindowPos(handle, -1, (int)(work.X + (work.Width - width) / 2), (int)(work.Bottom - height), width, height, 0x10);
        }
    }
}
