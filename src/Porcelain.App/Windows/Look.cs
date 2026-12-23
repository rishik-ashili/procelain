using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using Porcelain.Core;

namespace Porcelain.App;

/// <summary>The app's colours: white porcelain and cobalt glaze by day, the reverse at night.</summary>
internal static class Look
{
    private static readonly (string Name, string Light, string Dark)[] Colours =
    [
        ("Paper", "#FCFDFF", "#141B2E"), ("Ink", "#17213D", "#EEF2FC"), ("Muted", "#56627F", "#A3AFCB"), ("Line", "#D3DBEB", "#2E3A58"),
        ("Cobalt", "#1F4CAD", "#86AAFF"), ("OnCobalt", "#FFFFFF", "#0D1530"), ("Wash", "#E8EEFA", "#22304F"), ("Glaze", "#A9C0EE", "#3D5796"), ("Alarm", "#B3261E", "#FF9B92"),
    ];

    public static event Action? Changed;

    public static void Start()
    {
        Apply();
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.Accessibility) Application.Current?.Dispatcher.BeginInvoke(Apply);
        };
    }

    private static void Apply()
    {
        bool dark = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;
        // One answer for both, so the standard controls never end up light on light.
        Application.Current.ThemeMode = SystemParameters.HighContrast ? ThemeMode.System : dark ? ThemeMode.Dark : ThemeMode.Light;
        var resources = Application.Current.Resources;
        foreach (var (name, light, night) in Colours) resources[name] = Solid((Color)ColorConverter.ConvertFromString(dark ? night : light));
        if (SystemParameters.HighContrast)
        {
            resources["Paper"] = SystemColors.WindowBrush; resources["Wash"] = SystemColors.ControlBrush; resources["OnCobalt"] = SystemColors.HighlightTextBrush; resources["Cobalt"] = SystemColors.HighlightBrush;
            foreach (string name in (string[])["Ink", "Muted", "Line", "Glaze", "Alarm"]) resources[name] = SystemColors.WindowTextBrush;
        }
        // The standard Windows controls take their accent from these.
        foreach (string name in (string[])["AccentFillColorDefaultBrush", "AccentFillColorSecondaryBrush", "AccentFillColorTertiaryBrush", "AccentTextFillColorPrimaryBrush"]) resources[name] = resources["Cobalt"];
        foreach (string name in (string[])["TextOnAccentFillColorPrimaryBrush", "TextOnAccentFillColorSecondaryBrush"]) resources[name] = resources["OnCobalt"];
        Changed?.Invoke();
    }

    private static SolidColorBrush Solid(Color colour) { var b = new SolidColorBrush(colour); b.Freeze(); return b; }
    public static Brush Brush(string name) => (Brush)Application.Current.Resources[name];
    public static bool Still => !SystemParameters.ClientAreaAnimation;

    public static FormattedText Words(string text, double size, Brush brush, Visual on, bool bold = true) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal), size, brush, VisualTreeHelper.GetDpi(on).PixelsPerDip);
}

/// <summary>What the disc shows.</summary>
internal enum Mood { Rest, Listening, Working, Asking, Speaking }

/// <summary>
/// A white disc with a cobalt rim. The glaze line in the middle moves with the voice it hears, a bead runs
/// round the rim while it works, and three beads wait for an answer.
/// </summary>
internal sealed class Disc : FrameworkElement
{
    private Mood mood;
    private double level, shown, turn;
    private TimeSpan last;
    private bool running;

    public Mood Mood { get => mood; set { if (mood == value) return; mood = value; Animate(); InvalidateVisual(); } }
    public double Level { set => level = Math.Clamp(Math.Sqrt(value) * 3.2, 0, 1); }

    public Disc()
    {
        IsVisibleChanged += (_, _) => Animate();
        Look.Changed += InvalidateVisual;
    }

    private void Animate()
    {
        bool wanted = IsVisible && mood != Mood.Rest && !Look.Still;
        if (wanted == running) return;
        running = wanted;
        if (wanted) CompositionTarget.Rendering += Frame; else CompositionTarget.Rendering -= Frame;
    }

    private void Frame(object? sender, EventArgs e)
    {
        var at = ((RenderingEventArgs)e).RenderingTime;
        double step = Math.Min(0.1, (at - last).TotalSeconds);
        // Thirty pictures a second are enough here and leave the processor to the models.
        if (step < 0.03) return;
        last = at;
        turn += step;
        shown += (level - shown) * Math.Min(1, step * 14);
        level *= Math.Pow(0.05, step);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext d)
    {
        double size = Math.Min(ActualWidth, ActualHeight), r = size / 2 - 1.5;
        if (r <= 0) return;
        var middle = new Point(ActualWidth / 2, ActualHeight / 2);
        var cobalt = Look.Brush("Cobalt");
        d.DrawEllipse(Look.Brush("Paper"), new Pen(cobalt, size * 0.055), middle, r - size * 0.02, r - size * 0.02);
        d.DrawEllipse(null, new Pen(Look.Brush("Glaze"), Math.Max(0.75, size * 0.018)), middle, r * 0.82, r * 0.82);

        if (mood == Mood.Asking)
        {
            for (int i = -1; i <= 1; i++)
            {
                double lift = Look.Still ? 0 : Math.Max(0, Math.Sin(turn * 4 - i * 0.9)) * r * 0.14;
                d.DrawEllipse(cobalt, null, new(middle.X + i * r * 0.36, middle.Y - lift), r * 0.11, r * 0.11);
            }
            return;
        }

        double swing = mood switch { Mood.Listening => 0.10 + shown * 0.42, Mood.Speaking => 0.18 + 0.12 * Math.Sin(turn * 5), _ => 0.17 };
        if (Look.Still) swing = 0.2;
        var wave = new StreamGeometry();
        using (var g = wave.Open())
        {
            const int points = 28;
            for (int i = 0; i <= points; i++)
            {
                double t = i / (double)points, fade = Math.Sin(t * Math.PI);
                var p = new Point(middle.X + (t - 0.5) * r * 1.3, middle.Y + Math.Sin(t * Math.PI * 3 + (mood is Mood.Listening or Mood.Speaking ? turn * 9 : 0)) * fade * swing * r);
                if (i == 0) g.BeginFigure(p, false, false); else g.LineTo(p, true, true);
            }
        }
        wave.Freeze();
        d.DrawGeometry(null, new Pen(cobalt, size * 0.075) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, wave);

        if (mood == Mood.Working)
        {
            double angle = turn * 3.4;
            var bead = new Point(middle.X + Math.Cos(angle) * (r - size * 0.02), middle.Y + Math.Sin(angle) * (r - size * 0.02));
            d.DrawEllipse(Look.Brush("Paper"), new Pen(cobalt, size * 0.05), bead, size * 0.085, size * 0.085);
        }
    }
}
