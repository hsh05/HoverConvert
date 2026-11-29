using System.Windows;
using System.Windows.Threading;
using HoverConvert.Conversion;
using HoverConvert.UI;

namespace HoverConvert;

public partial class App : Application
{
    private const string InstanceName = "HoverConvert-7f3c2a91-single-instance";

    private Mutex? _singleInstance;
    private EventWaitHandle? _activateSignal;
    private InputHook? _hook;
    private StaWorker? _explorerWorker;
    private TrayIcon? _tray;
    private RadialMenuWindow? _menu;
    private bool _lookupInFlight;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Second launch: poke the running instance (it shows a hint) and quit.
        _singleInstance = new Mutex(true, @"Local\" + InstanceName, out bool isFirst);
        _activateSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\" + InstanceName + "-activate");
        if (!isFirst)
        {
            _activateSignal.Set();
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, ev) =>
        {
            Log.Error("Unhandled UI exception", ev.Exception);
            ev.Handled = true; // stay alive in the tray; one bad file must not kill the app
        };
        TaskScheduler.UnobservedTaskException += (_, ev) => { Log.Error("Unobserved task exception", ev.Exception); ev.SetObserved(); };
        AppDomain.CurrentDomain.UnhandledException += (_, ev) => Log.Error("Fatal exception", ev.ExceptionObject as Exception);

        Log.Info($"HoverConvert {AppInfo.Version} starting.");
        Settings.RefreshStartupPath();

        _explorerWorker = new StaWorker("HoverConvert Explorer lookups");
        _tray = new TrayIcon(paused => { if (_hook != null) _hook.Enabled = !paused; }, () => Shutdown());

        _hook = new InputHook(Dispatcher);
        _hook.GestureDetected += OnGesture;
        _hook.MouseButtonDown += (x, y) => { if (_menu is { IsClosing: false } m && m.IsOutside(x, y)) m.CloseAnimated(); };
        _hook.EscapePressed += () => _menu?.CloseAnimated();
        _hook.Start();

        WatchForSecondInstance();
        Prewarm();

        var settings = Settings.Load();
        if (!settings.WelcomeShown)
        {
            settings.WelcomeShown = true;
            settings.Save();
            Dispatcher.BeginInvoke(ShowWelcome, DispatcherPriority.ApplicationIdle);
        }
    }

    private async void OnGesture(int x, int y)
    {
        // Gesture while the menu is open toggles it closed.
        if (_menu is { IsClosing: false })
        {
            _menu.CloseAnimated();
            return;
        }
        if (_lookupInFlight || _explorerWorker == null) return;

        _lookupInFlight = true;
        try
        {
            var result = await _explorerWorker.Run(() =>
            {
                var target = ExplorerHelper.GetHoveredItem(x, y);
                return target == null ? null : new { Target = target, Options = ConversionCatalog.GetOptions(target.Path) };
            });
            if (result == null) return;

            var b = result.Target.Bounds;
            bool hasBounds = b.Width > 0 && b.Height > 0 && !double.IsInfinity(b.Width);
            int cx = hasBounds ? (int)(b.Left + b.Width / 2) : x;
            int cy = hasBounds ? (int)(b.Top + b.Height / 2) : y;

            var menu = new RadialMenuWindow(result.Target, result.Options);
            menu.OptionChosen += (t, opt) => JobRunner.Start(t.Files, opt);
            menu.Closed += (_, _) => { if (_menu == menu) _menu = null; };
            _menu = menu;
            menu.ShowAt(cx, cy);
        }
        catch (Exception ex)
        {
            Log.Error("Opening the menu failed", ex);
        }
        finally
        {
            _lookupInFlight = false;
        }
    }

    /// <summary>Loads the menu's XAML, styles and fonts once so the first real pop-up is instant.</summary>
    private void Prewarm()
    {
        Dispatcher.BeginInvoke(() =>
        {
            try
            {
                var dummy = new RadialMenuWindow(
                    new HoverTarget { Path = "warmup.png", Bounds = Rect.Empty, Files = new[] { "warmup.png" } },
                    ConversionCatalog.GetOptions("warmup.png"));
                new System.Windows.Interop.WindowInteropHelper(dummy).EnsureHandle();
                dummy.Close();
                _ = _explorerWorker?.Run(() => { _ = System.Windows.Automation.AutomationElement.RootElement; return 0; });
            }
            catch (Exception ex) { Log.Error("Prewarm failed", ex); }
        }, DispatcherPriority.ApplicationIdle);
    }

    private void WatchForSecondInstance()
    {
        var signal = _activateSignal!;
        new Thread(() =>
        {
            while (signal.WaitOne())
                Dispatcher.BeginInvoke(() => Toasts.Info("HoverConvert is already running",
                    "Hold Ctrl and move the mouse over a file in File Explorer. Use the tray icon for options."));
        }) { IsBackground = true, Name = "HoverConvert instance watcher" }.Start();
    }

    private static void ShowWelcome()
    {
        Toasts.Show(ToastKind.Info, "HoverConvert is running",
                "Hold Ctrl and move the mouse a little over any file in File Explorer or on the desktop to open the convert menu.",
                TimeSpan.FromSeconds(25))
            .SetActions(("Start with Windows", () => Settings.StartWithWindows = true),
                        ("Check optional tools", TrayIcon.ShowToolStatus));
    }

    public static void ShowHowTo() =>
        Toasts.Show(ToastKind.Info, "How to use HoverConvert",
            "1. Hover a file in File Explorer or on the desktop.\n" +
            "2. Hold Ctrl and nudge the mouse — the menu opens.\n" +
            "3. Point toward a format and click (or press 1–9). Select several files first to convert them all.",
            TimeSpan.FromSeconds(20));

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Info("HoverConvert exiting.");
        _hook?.Dispose();
        _tray?.Dispose();
        _explorerWorker?.Dispose();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
