using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Porcelain.App;

internal sealed partial class App : Application
{
    private const string Name = @"Local\Porcelain";
    private static Mutex? single;
    private Controller? controller;
    private SettingsWindow? settings;
    private Forms.NotifyIcon? tray;

    /// <summary>Read once in the background, because asking Windows for devices can take a second.</summary>
    public static IReadOnlyList<(string Id, string Name)> Microphones { get; private set; } = [];

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        single = new Mutex(false, Name);
        bool first;
        try { first = single.WaitOne(e.Args.Contains("--wait") ? 8000 : 0); } catch (AbandonedMutexException) { first = true; }
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, Name + ".Show");
        if (!first) { show.Set(); Shutdown(); return; }

        DispatcherUnhandledException += (_, problem) =>
        {
            Log.Problem(problem.Exception);
            problem.Handled = controller is not null;
            controller?.StopEverything();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, problem) => { if (problem.ExceptionObject is Exception fatal) Log.Problem(fatal); };
        Log.Start();
        Look.Start();
        controller = new();
        Log.Write(controller.CanHear ? "Started" : "Started without a speech model");
        controller.NeedsSetup += () => OpenSettings("Start");
        Tray();
        controller.OrbMenu += () => { tray!.ContextMenuStrip!.Show(Forms.Cursor.Position); };
        new Thread(() => { while (true) { show.WaitOne(); Dispatcher.BeginInvoke(() => OpenSettings("Start")); } }) { IsBackground = true, Name = "Second start" }.Start();
        Task.Run(() => Microphones = Microphone.Devices());
        if (!e.Args.Contains("--quiet") || !controller.CanHear) OpenSettings(controller.CanHear && controller.Settings.SetupDone ? "What to say" : "Start");
    }

    private void OpenSettings(string? page = null)
    {
        if (settings is null)
        {
            settings = new(controller!);
            settings.Closed += (_, _) => settings = null;
        }
        if (page is not null) settings.Go(page);
        settings.Show();
        if (settings.WindowState == WindowState.Minimized) settings.WindowState = WindowState.Normal;
        settings.Activate();
    }

    private void Tray()
    {
        using var icon = GetResourceStream(new Uri("/Porcelain.ico", UriKind.Relative)).Stream;
        var menu = new Forms.ContextMenuStrip();
        var listen = menu.Items.Add("Talk hands-free", null, (_, _) => controller!.ToggleHandsFree());
        menu.Items.Add("Type a command…", null, (_, _) => controller!.OpenCommandBox());
        menu.Items.Add("Stop everything", null, (_, _) => controller!.StopEverything());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("What to say", null, (_, _) => OpenSettings("What to say"));
        menu.Items.Add("Settings…", null, (_, _) => OpenSettings("Voice"));
        if (!Environment.IsPrivilegedProcess) menu.Items.Add("Restart as administrator", null, (_, _) => RestartElevated());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Quit Porcelain", null, (_, _) => Shutdown());
        menu.Opening += (_, _) => listen.Text = controller!.Assistant.HandsFree ? "Stop listening" : "Talk hands-free";
        tray = new() { Icon = new(icon), Text = "Porcelain", ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += (_, click) => { if (click.Button == Forms.MouseButtons.Left) OpenSettings(); };
    }

    public static void RestartElevated()
    {
        try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--wait --quiet") { UseShellExecute = true, Verb = "runas" })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { return; }
        Current.Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        tray?.Dispose();
        controller?.Dispose();
        base.OnExit(e);
    }
}
