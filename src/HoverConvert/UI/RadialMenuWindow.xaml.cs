using System.IO;
using Path = System.IO.Path;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using HoverConvert.Conversion;

namespace HoverConvert.UI;

/// <summary>
/// The radial menu. Options sit on a ring around the hovered file; the disc is split into sectors,
/// so moving the mouse roughly toward an option is enough to select it.
/// Keyboard: 1-9 pick, arrows/Tab move, Enter confirms, Esc closes.
/// </summary>
public partial class RadialMenuWindow : Window
{
    private const double Center = 160;
    private const double ItemRadius = 100;
    private const double ItemSize = 58;
    private const double InnerDeadZone = 48;   // inside the center badge nothing is selected
    private const double OuterRadius = 142;

    private readonly HoverTarget _target;
    private readonly List<ConversionOption> _options;
    private readonly List<ItemVisual> _items = new();
    private int _highlighted = -1;
    private bool _closing;
    private bool _opened;   // false while ShowAt is still taking the focus
    private int _anchorX, _anchorY;
    private IntPtr _previousWindow;

    /// <summary>Raised when the user picks an option (the menu closes itself).</summary>
    public event Action<HoverTarget, ConversionOption>? OptionChosen;

    private sealed record ItemVisual(Grid Root, Ellipse Disc, TextBlock Label, ScaleTransform Scale, ConversionOption Option, double AngleDeg);

    public RadialMenuWindow(HoverTarget target, List<ConversionOption> options)
    {
        InitializeComponent();
        Theme.Apply(Resources);
        _target = target;
        _options = options;

        BuildItems();
        ShowDefaultCenter();

        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Reposition); // after WPF applies the new size
        // Forcing the focus in ShowAt can deactivate the window for a moment before activating it again.
        // Only a deactivation after that means the user went elsewhere.
        Deactivated += (_, _) => { if (_opened) CloseAnimated(); };
        KeyDown += OnKeyDown;
        MouseMove += (_, e) => HighlightFromPoint(e.GetPosition(Root));
        MouseLeftButtonUp += OnClick;
        MouseRightButtonUp += (_, _) => CloseAnimated();
    }

    public bool IsClosing => _closing;

    /// <summary>Shows the menu centered on a point given in physical screen pixels.</summary>
    public void ShowAt(int x, int y)
    {
        _anchorX = x; _anchorY = y;
        new WindowInteropHelper(this).EnsureHandle();
        Reposition();
        _previousWindow = Native.GetForegroundWindow();
        Show();
        Reposition(); // the first Show can trigger a DPI change when the monitor differs
        try { Native.ForceForeground(new WindowInteropHelper(this).Handle); } catch { }
        Activate();
        Focus();
        _opened = true;
        PlayOpenAnimation();
    }

    /// <summary>True if a physical screen point is outside the visible disc.</summary>
    public bool IsOutside(int x, int y)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !Native.GetWindowRect(hwnd, out var r)) return true;
        double scale = (r.Right - r.Left) / Width;
        double dx = (x - (r.Left + r.Right) / 2.0) / scale, dy = (y - (r.Top + r.Bottom) / 2.0) / scale;
        return dx * dx + dy * dy > OuterRadius * OuterRadius;
    }

    private void Reposition()
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var (scale, work) = Native.GetMonitorAt(_anchorX, _anchorY);
        int size = (int)Math.Round(Width * scale);
        int margin = (int)Math.Round((Center - OuterRadius) * scale);
        int left = Math.Clamp(_anchorX - size / 2, work.Left - margin, Math.Max(work.Left - margin, work.Right - size + margin));
        int top = Math.Clamp(_anchorY - size / 2, work.Top - margin, Math.Max(work.Top - margin, work.Bottom - size + margin));
        Native.SetWindowPos(hwnd, IntPtr.Zero, left, top, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    // ------------------------------------------------------------------ build

    private void BuildItems()
    {
        int n = _options.Count;
        if (n == 0) return;
        double step = 360.0 / n;
        Wedge.Data = SectorGeometry(Math.Min(step, 120) - 4);

        for (int i = 0; i < n; i++)
        {
            var opt = _options[i];
            double angle = -90 + i * step; // first option at 12 o'clock, clockwise
            double rad = angle * Math.PI / 180;
            Color cat = Theme.CategoryColor(opt.Category);

            var disc = new Ellipse
            {
                Fill = (Brush)Resources["SurfaceAltBrush"],
                Stroke = new SolidColorBrush(cat),
                StrokeThickness = 2,
            };
            if (!opt.IsAvailable) disc.StrokeDashArray = new DoubleCollection { 2, 2 };

            var label = new TextBlock
            {
                Text = opt.IsCompress ? "Compress" : opt.TargetExt.ToUpperInvariant(),
                FontSize = opt.IsCompress ? 10 : opt.TargetExt.Length > 3 ? 12 : 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)Resources["TextBrush"],
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };

            var scale = new ScaleTransform(1, 1);
            var root = new Grid
            {
                Width = ItemSize, Height = ItemSize,
                RenderTransformOrigin = new Point(0.5, 0.5),
                Opacity = 0,
                IsHitTestVisible = false, // selection is by sector, see HighlightFromPoint
            };
            var translate = new TranslateTransform(-Math.Cos(rad) * ItemRadius * 0.6, -Math.Sin(rad) * ItemRadius * 0.6);
            root.RenderTransform = new TransformGroup { Children = { scale, translate } };
            root.Children.Add(disc);
            root.Children.Add(label);

            Canvas.SetLeft(root, Center + Math.Cos(rad) * ItemRadius - ItemSize / 2);
            Canvas.SetTop(root, Center + Math.Sin(rad) * ItemRadius - ItemSize / 2);
            ItemsCanvas.Children.Add(root);

            _items.Add(new ItemVisual(root, disc, label, scale, opt, angle));
        }
    }

    /// <summary>An annulus sector centered on 12 o'clock, spanning <paramref name="spanDeg"/> degrees.</summary>
    private static Geometry SectorGeometry(double spanDeg)
    {
        double r1 = InnerDeadZone + 4, r2 = OuterRadius - 2;
        double a0 = (-90 - spanDeg / 2) * Math.PI / 180, a1 = (-90 + spanDeg / 2) * Math.PI / 180;
        Point P(double r, double a) => new(Center + r * Math.Cos(a), Center + r * Math.Sin(a));
        bool large = spanDeg > 180;
        var fig = new PathFigure { StartPoint = P(r1, a0), IsClosed = true };
        fig.Segments.Add(new LineSegment(P(r2, a0), true));
        fig.Segments.Add(new ArcSegment(P(r2, a1), new Size(r2, r2), 0, large, SweepDirection.Clockwise, true));
        fig.Segments.Add(new LineSegment(P(r1, a1), true));
        fig.Segments.Add(new ArcSegment(P(r1, a0), new Size(r1, r1), 0, large, SweepDirection.Counterclockwise, true));
        var g = new PathGeometry(new[] { fig });
        g.Freeze();
        return g;
    }

    // ------------------------------------------------------------------ animation

    private static readonly IEasingFunction EaseOut = new CubicEase { EasingMode = EasingMode.EaseOut };
    private static readonly IEasingFunction Spring = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 };

    private static DoubleAnimation Anim(double to, int ms, IEasingFunction? ease = null, int delayMs = 0) =>
        new(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease ?? EaseOut, BeginTime = TimeSpan.FromMilliseconds(delayMs) };

    private void PlayOpenAnimation()
    {
        Root.BeginAnimation(OpacityProperty, Anim(1, 120));
        RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, Anim(1, 200, Spring));
        RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, Anim(1, 200, Spring));

        for (int i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            int delay = 30 + i * 18;
            it.Root.BeginAnimation(OpacityProperty, Anim(it.Option.IsAvailable ? 1 : 0.5, 160, null, delay));
            var tr = (TranslateTransform)((TransformGroup)it.Root.RenderTransform).Children[1];
            tr.BeginAnimation(TranslateTransform.XProperty, Anim(0, 240, Spring, delay));
            tr.BeginAnimation(TranslateTransform.YProperty, Anim(0, 240, Spring, delay));
        }
    }

    public void CloseAnimated()
    {
        if (_closing) return;
        _closing = true;
        GiveFocusBack();
        var fade = Anim(0, 110);
        fade.Completed += (_, _) => { try { Close(); } catch (InvalidOperationException) { } };
        RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, Anim(0.92, 110));
        RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, Anim(0.92, 110));
        Root.BeginAnimation(OpacityProperty, fade);
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _closing = true;
        GiveFocusBack();
        base.OnClosing(e);
    }

    /// <summary>
    /// If a window closes while it has the focus, Windows picks the next one itself, and that can be another app
    /// that covers Explorer. Does nothing if the user has already switched to a different window.
    /// </summary>
    private void GiveFocusBack()
    {
        IntPtr own = new WindowInteropHelper(this).Handle, previous = _previousWindow;
        if (own == IntPtr.Zero || previous == IntPtr.Zero || previous == own || Native.GetForegroundWindow() != own) return;
        if (Native.IsWindowVisible(previous) && !Native.IsIconic(previous)) Native.SetForegroundWindow(previous);
    }

    // ------------------------------------------------------------------ selection

    private void HighlightFromPoint(Point p)
    {
        if (_closing || _items.Count == 0) return;
        double dx = p.X - Center, dy = p.Y - Center;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist < InnerDeadZone) { SetHighlight(-1); return; }

        double angle = Math.Atan2(dy, dx) * 180 / Math.PI;      // -180..180, 0 = 3 o'clock
        double fromTop = (angle + 90 + 360) % 360;               // 0 = 12 o'clock, clockwise
        double step = 360.0 / _items.Count;
        SetHighlight((int)Math.Round(fromTop / step) % _items.Count);
    }

    private void SetHighlight(int index)
    {
        if (index == _highlighted) return;

        if (_highlighted >= 0) StyleItem(_items[_highlighted], false);
        _highlighted = index;

        if (index < 0)
        {
            Wedge.BeginAnimation(OpacityProperty, Anim(0, 120));
            ShowDefaultCenter();
            return;
        }

        var it = _items[index];
        StyleItem(it, true);

        Color cat = Theme.CategoryColor(it.Option.Category);
        Wedge.Fill = Theme.Frozen(Color.FromArgb(0x30, cat.R, cat.G, cat.B));
        double targetAngle = it.AngleDeg + 90;
        double current = WedgeRotate.Angle;
        if (Wedge.Opacity < 0.05) current = targetAngle;                   // first highlight: no spin-in
        double delta = ((targetAngle - current) % 360 + 540) % 360 - 180;  // shortest way round
        WedgeRotate.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(current, current + delta, TimeSpan.FromMilliseconds(140)) { EasingFunction = EaseOut });
        Wedge.BeginAnimation(OpacityProperty, Anim(1, 120));

        CenterTitle.Text = it.Option.IsCompress ? "Smaller" : "→ " + it.Option.TargetExt.ToUpperInvariant();
        CenterTitle.Foreground = new SolidColorBrush(cat);
        CenterSub.Text = it.Option.IsAvailable ? (it.Option.IsCompress ? "Same format" : "Convert") : "Needs " + Tools.DisplayName(it.Option.RequiredTool);
    }

    private void StyleItem(ItemVisual it, bool on)
    {
        Color cat = Theme.CategoryColor(it.Option.Category);
        it.Disc.Fill = on ? new SolidColorBrush(cat) : (Brush)Resources["SurfaceAltBrush"];
        it.Label.Foreground = on ? Brushes.White : (Brush)Resources["TextBrush"];
        double s = on ? 1.14 : 1.0;
        it.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, Anim(s, 140, on ? Spring : EaseOut));
        it.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, Anim(s, 140, on ? Spring : EaseOut));
        if (!it.Option.IsAvailable) it.Root.BeginAnimation(OpacityProperty, Anim(on ? 0.85 : 0.5, 120));
    }

    private void ShowDefaultCenter()
    {
        string ext = Path.GetExtension(_target.Path).TrimStart('.').ToUpperInvariant();
        CenterTitle.Text = _options.Count == 0 ? "—" : (ext.Length == 0 ? "FILE" : ext);
        CenterTitle.Foreground = (Brush)Resources["TextBrush"];
        CenterSub.Text = _options.Count == 0 ? "No conversions"
            : _target.Files.Count > 1 ? $"{_target.Files.Count} files"
            : Path.GetFileNameWithoutExtension(_target.Path);
    }

    private void OnClick(object sender, MouseButtonEventArgs e)
    {
        var p = e.GetPosition(Root);
        double dx = p.X - Center, dy = p.Y - Center;
        if (dx * dx + dy * dy > OuterRadius * OuterRadius) { CloseAnimated(); return; }
        HighlightFromPoint(p);
        if (_highlighted >= 0) Choose(_highlighted);
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        int n = _items.Count;
        switch (e.Key)
        {
            case Key.Escape:
                CloseAnimated();
                break;
            case >= Key.D1 and <= Key.D9 when e.Key - Key.D1 < n:
                Choose(e.Key - Key.D1);
                break;
            case >= Key.NumPad1 and <= Key.NumPad9 when e.Key - Key.NumPad1 < n:
                Choose(e.Key - Key.NumPad1);
                break;
            case Key.Right or Key.Down or Key.Tab when n > 0:
                SetHighlight((_highlighted + 1 + n) % n);
                break;
            case Key.Left or Key.Up when n > 0:
                SetHighlight(_highlighted < 0 ? n - 1 : (_highlighted - 1 + n) % n);
                break;
            case Key.Enter or Key.Space when _highlighted >= 0:
                Choose(_highlighted);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void Choose(int index)
    {
        if (_closing) return;
        SetHighlight(index);
        var it = _items[index];

        // Quick "press" pulse on the chosen item, then close.
        it.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.92, 1.14, TimeSpan.FromMilliseconds(120)) { EasingFunction = EaseOut });
        it.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.92, 1.14, TimeSpan.FromMilliseconds(120)) { EasingFunction = EaseOut });

        OptionChosen?.Invoke(_target, it.Option);
        CloseAnimated();
    }
}
