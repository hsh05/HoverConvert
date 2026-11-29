using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace HoverConvert.UI;

public enum ToastKind { Progress, Success, Error, Info }

/// <summary>A small notification card in the bottom-right corner. Never takes focus.</summary>
public partial class ToastWindow : Window
{
    private readonly DispatcherTimer _timer = new();
    private bool _closing;
    private ToastKind _kind;

    /// <summary>Raised when the user dismisses the toast with the X button.</summary>
    public event Action? DismissedByUser;
    /// <summary>Raised once the toast is fully closed (used for re-stacking).</summary>
    public event Action<ToastWindow>? Gone;

    public ToastWindow()
    {
        InitializeComponent();
        Theme.Apply(Resources);

        SourceInitialized += (_, _) => Native.MakeNoActivate(new WindowInteropHelper(this).Handle);
        CloseBtn.Click += (_, _) => { DismissedByUser?.Invoke(); CloseAnimated(); };
        _timer.Tick += (_, _) => { _timer.Stop(); CloseAnimated(); };

        // Don't vanish while the user is reading or about to click.
        MouseEnter += (_, _) => _timer.Stop();
        MouseLeave += (_, _) => { if (_timer.Interval > TimeSpan.Zero && _kind != ToastKind.Progress) _timer.Start(); };

        Loaded += (_, _) =>
        {
            Card.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)));
            CardShift.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(0, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        };
    }

    public bool IsClosing => _closing;

    public ToastWindow Set(ToastKind kind, string title, string? message = null)
    {
        _kind = kind;
        TitleText.Text = title;
        MessageText.Text = message ?? "";
        MessageText.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;

        bool spinning = kind == ToastKind.Progress;
        SpinnerArc.Visibility = spinning ? Visibility.Visible : Visibility.Collapsed;
        IconDisc.Visibility = spinning ? Visibility.Collapsed : Visibility.Visible;
        if (spinning)
        {
            SpinnerRotate.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(900)) { RepeatBehavior = RepeatBehavior.Forever });
        }
        else
        {
            SpinnerRotate.BeginAnimation(RotateTransform.AngleProperty, null);
            IconDisc.Fill = (Brush)Resources[kind switch
            {
                ToastKind.Success => "SuccessBrush",
                ToastKind.Error => "ErrorBrush",
                _ => "AccentFillBrush"
            }];
            IconGlyph.Data = Geometry.Parse(kind switch
            {
                ToastKind.Success => "M0,5 L4,9 L12,1",
                ToastKind.Error => "M1,0 L1,7 M1,11 L1,11.2",
                _ => "M1,0 L1,0.2 M1,4 L1,11"
            });
            SetProgress(-1);
        }
        return this;
    }

    /// <summary>0..1 = determinate, null = indeterminate sweep, negative = hidden.</summary>
    public void SetProgress(double? value)
    {
        if (value is < 0)
        {
            ProgressTrack.Visibility = Visibility.Collapsed;
            SweepShift.BeginAnimation(TranslateTransform.XProperty, null);
            return;
        }
        ProgressTrack.Visibility = Visibility.Visible;
        if (value is null)
        {
            ProgressFill.Visibility = Visibility.Collapsed;
            ProgressSweep.Visibility = Visibility.Visible;
            SweepShift.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(-90, 300, TimeSpan.FromMilliseconds(1100))
                { RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
        }
        else
        {
            ProgressSweep.Visibility = Visibility.Collapsed;
            SweepShift.BeginAnimation(TranslateTransform.XProperty, null);
            ProgressFill.Visibility = Visibility.Visible;
            ProgressTrack.UpdateLayout();
            double w = Math.Max(0, ProgressTrack.ActualWidth * Math.Clamp(value.Value, 0, 1));
            ProgressFill.BeginAnimation(WidthProperty, new DoubleAnimation(w, TimeSpan.FromMilliseconds(200)));
        }
    }

    public ToastWindow SetActions(params (string label, Action action)[] actions)
    {
        Actions.Children.Clear();
        foreach (var (label, action) in actions)
        {
            var b = new Button { Content = label, Style = (Style)Resources["LinkButton"] };
            b.Click += (_, _) =>
            {
                try { action(); } catch (Exception ex) { Log.Error($"Toast action '{label}' failed", ex); }
                CloseAnimated();
            };
            Actions.Children.Add(b);
        }
        Actions.Visibility = actions.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        return this;
    }

    /// <summary>Closes automatically after a delay (paused while hovered). Zero disables.</summary>
    public ToastWindow AutoClose(TimeSpan after)
    {
        _timer.Stop();
        _timer.Interval = after;
        if (after > TimeSpan.Zero && !IsMouseOver) _timer.Start();
        return this;
    }

    public void CloseAnimated()
    {
        if (_closing) return;
        _closing = true;
        _timer.Stop();
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(160));
        fade.Completed += (_, _) => Close();
        CardShift.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(30, TimeSpan.FromMilliseconds(160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } });
        Card.BeginAnimation(OpacityProperty, fade);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closing = true;
        _timer.Stop();
        base.OnClosed(e);
        Gone?.Invoke(this);
    }
}

/// <summary>Stacks toasts in the bottom-right corner of the primary screen.</summary>
public static class Toasts
{
    private const int MaxVisible = 4;
    private static readonly List<ToastWindow> Open = new();

    public static ToastWindow Show(ToastKind kind, string title, string? message = null, TimeSpan? autoClose = null)
    {
        // Too many on screen: drop the oldest finished one.
        if (Open.Count >= MaxVisible)
            Open.FirstOrDefault(t => !t.IsClosing)?.CloseAnimated();

        var toast = new ToastWindow().Set(kind, title, message);
        toast.Gone += t => { Open.Remove(t); Restack(); };
        toast.SizeChanged += (_, _) => Restack();
        Open.Add(toast);

        var area = SystemParameters.WorkArea;
        toast.Left = area.Right - toast.Width;
        toast.Top = area.Bottom - 120;
        toast.Show();
        Restack();

        if (autoClose is { } d) toast.AutoClose(d);
        else if (kind != ToastKind.Progress) toast.AutoClose(TimeSpan.FromSeconds(kind == ToastKind.Error ? 12 : 6));
        return toast;
    }

    public static void Info(string title, string? message = null, params (string, Action)[] actions) =>
        Show(ToastKind.Info, title, message).SetActions(actions);

    private static void Restack()
    {
        var area = SystemParameters.WorkArea;
        double bottom = area.Bottom;
        for (int i = Open.Count - 1; i >= 0; i--)
        {
            var t = Open[i];
            double h = t.ActualHeight > 0 ? t.ActualHeight : 100;
            double top = bottom - h;
            t.Left = area.Right - t.Width;
            if (Math.Abs(t.Top - top) > 0.5)
            {
                t.BeginAnimation(TopProperty, new DoubleAnimation(top, TimeSpan.FromMilliseconds(180))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }
            bottom = top + 6; // cards overlap their transparent shadow margins
        }
    }

    private static readonly DependencyProperty TopProperty = Window.TopProperty;
}
