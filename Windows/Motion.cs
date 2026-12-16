using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace Airglide;

static class UI
{
    static readonly bool forced = Environment.GetCommandLineArgs().Contains("--animate");
    static bool? reduceOverride;

    /// False when Windows has animation effects turned off. The interface then shows
    /// each change at once, the way the Mac honors Reduce Motion. --animate overrides it.
    public static bool Animate => !Reduce;
    public static bool Reduce => reduceOverride ?? !(forced || SystemParameters.ClientAreaAnimation);
    /// Raised when the setting changes while Airglide runs.
    public static event Action? MotionChanged;
    /// Forces reduced or full motion, or follows Windows again with null.
    public static void SetReduce(bool? reduce)
    {
        if (reduceOverride == reduce) return;
        reduceOverride = reduce;
        MotionChanged?.Invoke();
    }

    static UI()
    {
        SystemParameters.StaticPropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation)) MotionChanged?.Invoke();
        };
    }

    public static SolidColorBrush Ink(string hex) => new((Color)ColorConverter.ConvertFromString(hex));
    public static Border Pill(UIElement child, string color = "#EBF9FBFE", double pad = 8) =>
        new() { Child = child, Background = Ink(color), CornerRadius = new(22),
            Padding = new(pad,4,pad,4), HorizontalAlignment = HorizontalAlignment.Center,
            BorderBrush = Ink("#88FFFFFF"), BorderThickness = new(1) };
    public static StackPanel Row(params UIElement[] items)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var item in items) panel.Children.Add(item);
        return panel;
    }

    public static Button Btn(string text, Action action, string? tip = null)
    {
        var button = new Button { Content = text, ToolTip = tip, Cursor = Cursors.Hand,
            Padding = new(8,5,8,5), Margin = new(2), Background = Brushes.Transparent,
            BorderThickness = new(0), FontWeight = FontWeights.SemiBold, FontSize = 14,
            Foreground = Ink("#171A20") };
        button.Click += (_, _) => action();
        return button;
    }

    public static Button Glyph(string code, Action action, string tip)
    {
        var button = Btn(code, action, tip);
        button.FontFamily = new("Segoe MDL2 Assets");
        button.FontSize = 17;
        System.Windows.Automation.AutomationProperties.SetName(button,tip);
        return button;
    }

    public static void Ease(Animatable obj, DependencyProperty prop, double from, double to, int ms)
    {
        obj.BeginAnimation(prop, new DoubleAnimation(from,to,TimeSpan.FromMilliseconds(
            Animate ? ms : 1)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    /// Moves a value to `to` on a spring. With reduced motion it is a 0.1 second linear change.
    /// Only use it on transforms, opacity and clips, which never trigger layout.
    public static void Glide(IAnimatable obj, DependencyProperty prop, double to, Spring spring, double? from = null, Action? done = null)
    {
        var animation = Reduce
            ? new DoubleAnimation(to, TimeSpan.FromSeconds(Motion.ReducedDuration))
            : new DoubleAnimation(to, TimeSpan.FromSeconds(spring.SettlingDuration())) { EasingFunction = new SpringEase(spring) };
        if (from is double start) animation.From = start;
        if (done != null) animation.Completed += (_, _) => done();
        animation.Freeze();
        obj.BeginAnimation(prop, animation);
    }

    /// Fades or moves a value on the ease-out curve, optionally after a delay. Reduced motion shows the end at once.
    public static void EaseOut(IAnimatable obj, DependencyProperty prop, double to, double seconds, double delay = 0, double? from = null)
    {
        if (Reduce)
        {
            obj.BeginAnimation(prop, null);
            ((DependencyObject)obj).SetValue(prop, to);
            return;
        }
        var (x1, y1, x2, y2) = Motion.EaseOut;
        var animation = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(seconds), BeginTime = TimeSpan.FromSeconds(delay) };
        if (from is double start) animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(start, KeyTime.FromPercent(0)));
        animation.KeyFrames.Add(new SplineDoubleKeyFrame(to, KeyTime.FromPercent(1), new KeySpline(x1, y1, x2, y2)));
        animation.Freeze();
        obj.BeginAnimation(prop, animation);
    }
}

/// Lets a WPF animation follow one of the Core springs.
sealed class SpringEase : EasingFunctionBase
{
    readonly Spring spring;
    public SpringEase(Spring spring)
    {
        this.spring = spring;
        EasingMode = EasingMode.EaseIn;
    }
    protected override double EaseInCore(double normalizedTime) => spring.Ease(normalizedTime);
    protected override Freezable CreateInstanceCore() => new SpringEase(spring);
}

// The paired mark. Its two strokes are redrawn into one retained visual from the display
// clock, so a frame costs two small paths and never a layout pass or a window resize.
sealed class Mark : FrameworkElement
{
    static readonly DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
    static readonly Brush shade = Frozen(new SolidColorBrush(Color.FromArgb(22,0,0,0)));
    readonly DrawingVisual strokes = new();
    readonly MarkClock clock;
    readonly double side;
    readonly bool outlined;
    Pen? outline, shadow;
    bool ticking;
    (double phase, double level, double activity, MarkState state)? drawn;

    /// The sound level from the microphone, 0 to 1. It bends the waists while listening.
    public double Level;
    /// True while this assistant has work running. Used when no state has been set.
    public bool Busy;
    /// What the mark shows. Null derives it from Busy and Level.
    public MarkState? State;
    /// The offset that makes this mark move unlike its neighbors.
    public double Phase { get; }
    public FramePacingMetrics Metrics => clock.Metrics;
    public MarkState Shown => State ?? (Busy ? MarkState.Working : Level > 0 ? MarkState.Listening : MarkState.Idle);

    public Mark(double side, bool outlined = false) : this(side, outlined, Random.Shared.NextDouble() * 2.5) { }

    public Mark(double side, bool outlined, double phase)
    {
        this.side = side;
        this.outlined = outlined;
        Phase = phase;
        clock = new(phase);
        Width = Height = side;
        AddVisualChild(strokes);
        if (outlined) ShowFocus(false);
        IsVisibleChanged += (_, _) => Follow();
        Loaded += (_, _) => { MotionChanged += Follow; Follow(); };
        Unloaded += (_, _) => { MotionChanged -= Follow; Follow(); };
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => strokes;

    public void ShowFocus(bool focused)
    {
        // Trace the strokes instead of drawing a rectangular focus adorner.
        double width = side * MarkStroke.OutlineScale;
        outline = Frozen(new Pen(focused ? Brushes.White : Ink("#E0FFFFFF"), width * (focused ? .064 : MarkStroke.OutlineWidth)));
        shadow = Frozen(new Pen(shade, width * .11) { LineJoin = PenLineJoin.Round });
        drawn = null;
        Draw();
    }

    // Follow the display clock only while the mark is on screen and motion is allowed.
    void Follow()
    {
        bool follow = IsVisible && IsLoaded && Animate;
        if (follow != ticking)
        {
            ticking = follow;
            if (follow) CompositionTarget.Rendering += Frame;
            else CompositionTarget.Rendering -= Frame;
        }
        if (!follow) { drawn = null; Draw(); }
    }

    void Frame(object? sender, EventArgs args)
    {
        clock.Advance(epoch + ((RenderingEventArgs)args).RenderingTime, Shown, Level, false);
        Draw();
    }

    void Draw()
    {
        var state = Shown;
        // Without motion the mark holds its resting shape, whatever the clock last said.
        bool still = !ticking;
        double level = still ? 0 : clock.SmoothedLevel, activity = still ? state.ReduceMotionActivity : clock.SmoothedActivity;
        var pose = (still ? 0 : clock.Phase, Rounded(level), Rounded(activity), state);
        // A still mark, such as an error or reduced motion, costs nothing after its first frame.
        if (drawn == pose) return;
        drawn = pose;
        double scale = outlined ? MarkStroke.OutlineScale : 1, inset = outlined ? side * MarkStroke.OutlineInset : 0;
        using var dc = strokes.RenderOpen();
        var shapes = new[] { false, true }.Select(right =>
        {
            var p = MarkStroke.Points(right, side * scale, pose.Item1, level, activity, state);
            var shape = new StreamGeometry();
            using (var c = shape.Open())
            {
                c.BeginFigure(At(p[0], inset), true, true);
                for (int i = 1; i < p.Length; i += 3)
                    c.BezierTo(At(p[i], inset), At(p[i + 1], inset), At(p[i + 2], inset), true, true);
            }
            shape.Freeze();
            return shape;
        }).ToArray();
        if (shadow != null)
        {
            // A wide faint stroke stands in for a blurred shadow, which would be redrawn in software every frame.
            dc.PushTransform(new TranslateTransform(0, side * .03));
            foreach (var shape in shapes) dc.DrawGeometry(null, shadow, shape);
            dc.Pop();
        }
        foreach (var shape in shapes)
        {
            if (outline != null) dc.DrawGeometry(null, outline, shape);
            dc.DrawGeometry(Brushes.Black, null, shape);
        }
    }

    static double Rounded(double value) => Math.Round(value, 4);
    static Point At(CGPoint p, double inset) => new(p.X + inset, p.Y + inset);
    static T Frozen<T>(T value) where T : Freezable { value.Freeze(); return value; }

    /// The mark without an outline, as a still image for a tray or menu icon.
    public static BitmapSource MenuImage(int side = 18, int scale = 3)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            foreach (bool right in new[] { false, true })
            {
                var p = MarkStroke.Points(right, side, 0, 0, 0, MarkState.Idle);
                var shape = new StreamGeometry();
                using (var c = shape.Open())
                {
                    c.BeginFigure(At(p[0], 0), true, true);
                    for (int i = 1; i < p.Length; i += 3) c.BezierTo(At(p[i], 0), At(p[i + 1], 0), At(p[i + 2], 0), true, true);
                }
                dc.DrawGeometry(Brushes.Black, null, shape);
            }
        }
        var image = new RenderTargetBitmap(side * scale, side * scale, 96.0 * scale, 96.0 * scale, PixelFormats.Pbgra32);
        image.Render(visual);
        image.Freeze();
        return image;
    }
}
