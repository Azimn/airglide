using System.Windows.Automation;
using System.Windows.Input;
using Curve = System.Windows.Shapes.Path;
using Ellipse = System.Windows.Shapes.Ellipse;
using Drawing = System.Drawing;

namespace Airglide;

/// The reply bubble. It writes itself on from the left behind a moving dot, keeps its
/// text through every restyle and scales as one surface so letters never clip mid-zoom.
sealed class Bubble : Grid
{
    readonly Border body = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    readonly TextBlock label = new() { TextWrapping = TextWrapping.Wrap, FontFamily = new("Segoe UI") };
    readonly ScrollViewer scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
    readonly Grid dot = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        IsHitTestVisible = false, Opacity = 0 };
    readonly Ellipse dotFill = new(), dotInk = new() { Margin = new(3) };
    readonly Button close;
    readonly ScaleTransform zoom = new(1, 1);
    DateTimeOffset settled = DateTimeOffset.MinValue;
    int revealRun;

    public Reply? Reply { get; private set; }
    public string Words => Reply?.Text ?? "";
    public ReplyStyle StyleInfo => Reply?.Style ?? new();
    /// The laid out size of the pill, before any zoom in flight.
    public CGSize Surface { get; private set; }
    /// Raised when the person dismisses the reply from the bubble itself.
    public event Action? Dismissed;

    public Bubble()
    {
        Margin = new(13, 9, 13, 6);
        HorizontalAlignment = HorizontalAlignment.Center;
        RenderTransformOrigin = new(.5, 0);
        RenderTransform = zoom;
        scroll.Content = label;
        body.Child = scroll;
        dot.Children.Add(dotFill);
        dot.Children.Add(dotInk);
        close = CloseButton("Dismiss reply", () => Dismiss());
        Children.Add(body);
        Children.Add(dot);
        Children.Add(close);
        MouseEnter += (_, _) => Hover(true);
        MouseLeave += (_, _) => Hover(false);
        var menu = new ContextMenu();
        menu.Items.Add(MenuEntry("Copy reply", () => { try { Clipboard.SetText(Words); } catch (Exception) { } }));
        menu.Items.Add(MenuEntry("Dismiss", () => Dismiss()));
        ContextMenu = menu;
        Visibility = Visibility.Collapsed;
    }

    static MenuItem MenuEntry(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    /// The small dark circle with a white cross that appears while the pointer is over a reply or a note.
    internal static Button CloseButton(string name, Action action)
    {
        var cross = new Curve { Data = Geometry.Parse("M5,5 L11,11 M11,5 L5,11"), Stroke = Brushes.White,
            StrokeThickness = 1.8, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        var face = new Grid { Width = 16, Height = 16 };
        face.Children.Add(new Ellipse { Fill = new SolidColorBrush(Color.FromArgb(217, 0, 0, 0)) });
        face.Children.Add(cross);
        var template = new ControlTemplate(typeof(Button));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        var plate = new FrameworkElementFactory(typeof(Border));
        plate.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        plate.AppendChild(presenter);
        template.VisualTree = plate;
        var button = new Button { Content = face, Template = template, Width = 24, Height = 24, Margin = new(-8, -8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Cursor = Cursors.Hand, Focusable = false, Opacity = 0, IsHitTestVisible = false };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => action();
        return button;
    }

    internal static Color Tint(uint rgb, double opacity = 1) =>
        Color.FromArgb((byte)Math.Round(255 * opacity), (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    void Hover(bool over)
    {
        close.IsHitTestVisible = over;
        if (Animate) close.BeginAnimation(OpacityProperty, new DoubleAnimation(over ? 1 : 0, TimeSpan.FromMilliseconds(140))
            { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        else close.Opacity = over ? 1 : 0;
    }

    /// Removes the reply and tells whoever owns it.
    public void Dismiss()
    {
        Clear();
        Dismissed?.Invoke();
    }

    public void Clear()
    {
        revealRun++;
        Reply = null;
        settled = DateTimeOffset.MinValue;
        body.Clip = null;
        dot.BeginAnimation(OpacityProperty, null);
        dot.Opacity = 0;
        label.Text = "";
        Surface = CGSize.Zero;
        Visibility = Visibility.Collapsed;
    }

    /// Shows words in a style. The same words with another style restyle the reply that is
    /// already there, so its text and earlier edits stay. Empty words remove it.
    public void Write(string words, ReplyStyle? style = null)
    {
        if (words.Length == 0) { Clear(); return; }
        var wanted = style ?? new();
        if (Reply is Reply current && current.Text == words && current.Style != wanted) Show(current.Styled(wanted));
        else Show(new Reply(words).Styled(wanted));
    }

    /// Shows a reply as laid out for a display of this size, in device-independent units.
    public void Show(Reply reply, CGSize? screen = null)
    {
        var previous = Reply;
        Reply = reply;
        var display = screen ?? new CGSize(SystemParameters.WorkArea.Width, SystemParameters.WorkArea.Height);
        var style = reply.Style;
        double size = style.Size;
        var limit = ReplyBubble.TextLimit(reply, display);
        double width = limit.Width;
        if (!double.IsInfinity(MaxWidth)) width = Math.Max(40, Math.Min(width, MaxWidth - 30 * size));
        var fill = Tint(style.Fill);
        var ink = Tint(style.Ink);

        label.Text = reply.Text;
        label.FontSize = 19 * size;
        label.FontWeight = WindowsText.Weight(ReplyBubble.Weight(style));
        label.FontStyle = style.Italic == true ? FontStyles.Italic : FontStyles.Normal;
        label.TextDecorations = style.Underline == true ? TextDecorations.Underline : null;
        label.Foreground = new SolidColorBrush(ink);
        scroll.Width = width;
        scroll.MaxHeight = limit.Height;
        body.Background = new SolidColorBrush(fill);
        body.CornerRadius = new(21 * size);
        body.Padding = new(15 * size, 9 * size, 15 * size, 9 * size);
        double diameter = 16 * Math.Min(1.6, size);
        dot.Width = dot.Height = diameter;
        dotFill.Fill = body.Background;
        dotInk.Fill = label.Foreground;
        Visibility = Visibility.Visible;

        body.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Surface = new CGSize(body.DesiredSize.Width, body.DesiredSize.Height);
        dot.Margin = new(0, Math.Max(0, (Surface.Height - diameter) / 2), 0, 0);

        if (previous == null || previous.Reveal != reply.Reveal) WriteOn(diameter);
        else if (body.Clip != null) FinishWriteOn();
        if (settled != reply.ZoomStart)
        {
            settled = reply.ZoomStart;
            Zoom(reply.ZoomFrom / size);
        }
    }

    // The fill wipes in from the left while a dot leads the edge, then the dot shrinks away.
    void WriteOn(double diameter)
    {
        int run = ++revealRun;
        dot.BeginAnimation(OpacityProperty, null);
        dotInk.BeginAnimation(OpacityProperty, null);
        if (!Animate)
        {
            body.Clip = null;
            dot.Opacity = 0;
            return;
        }
        double width = Surface.Width, height = Surface.Height, radius = body.CornerRadius.TopLeft;
        var easeInOut = new KeySpline(.42, 0, .58, 1);
        var duration = TimeSpan.FromMilliseconds(420);
        var clip = new RectangleGeometry(new Rect(0, 0, 16, height), radius, radius);
        body.Clip = clip;
        var wipe = new RectAnimationUsingKeyFrames { Duration = duration };
        wipe.KeyFrames.Add(new DiscreteRectKeyFrame(new Rect(0, 0, 16, height), KeyTime.FromTimeSpan(TimeSpan.Zero)));
        wipe.KeyFrames.Add(new SplineRectKeyFrame(new Rect(0, 0, width, height), KeyTime.FromTimeSpan(duration), easeInOut));
        wipe.Completed += (_, _) => { if (body.Clip == clip) body.Clip = null; };
        clip.BeginAnimation(RectangleGeometry.RectProperty, wipe);

        var travel = new TranslateTransform();
        var shrink = new ScaleTransform(1, 1);
        var moves = new TransformGroup();
        moves.Children.Add(shrink);
        moves.Children.Add(travel);
        dot.RenderTransformOrigin = new(.5, .5);
        dot.RenderTransform = moves;
        dot.Opacity = 1;
        var slide = new DoubleAnimationUsingKeyFrames { Duration = duration };
        slide.KeyFrames.Add(new SplineDoubleKeyFrame(width + 4, KeyTime.FromTimeSpan(duration), easeInOut));
        travel.BeginAnimation(TranslateTransform.XProperty, slide);
        var fade = new DoubleAnimationUsingKeyFrames { Duration = duration };
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        fade.KeyFrames.Add(new SplineDoubleKeyFrame(0, KeyTime.FromTimeSpan(duration), easeInOut));
        dotInk.BeginAnimation(OpacityProperty, fade);
        var leave = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(140))
            { BeginTime = TimeSpan.FromMilliseconds(1650), EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
        leave.Completed += (_, _) => { if (run == revealRun) { dot.BeginAnimation(OpacityProperty, null); dot.Opacity = 0; } };
        shrink.BeginAnimation(ScaleTransform.ScaleXProperty, leave);
        shrink.BeginAnimation(ScaleTransform.ScaleYProperty, leave);
    }

    // A restyle that changes the layout while the fill is still wiping in shows the whole reply at once.
    void FinishWriteOn()
    {
        body.Clip = null;
        dotInk.BeginAnimation(OpacityProperty, null);
        dotInk.Opacity = 0;
        if (dot.RenderTransform is TransformGroup { Children: [_, TranslateTransform travel] })
        {
            travel.BeginAnimation(TranslateTransform.XProperty, null);
            travel.X = Surface.Width + 4;
        }
    }

    // Lay out the destination once, then scale the whole surface around its top center.
    // Interpolating the font and clip separately can clip letters during a large jump.
    void Zoom(double from)
    {
        zoom.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        zoom.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        zoom.ScaleX = zoom.ScaleY = 1;
        if (!Animate || Math.Abs(from - 1) < 0.001) return;
        var grow = new DoubleAnimation(from, 1, TimeSpan.FromMilliseconds(360)) { EasingFunction = new Smoothstep() };
        zoom.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        zoom.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
    }

    /// How long a size change takes to settle, with a little room for the last frame.
    public static readonly TimeSpan ZoomTime = TimeSpan.FromMilliseconds(390);

    public static CGSize EstimatedSize(Reply reply, CGSize screen) => ReplyBubble.EstimatedSize(reply, screen);

    sealed class Smoothstep : EasingFunctionBase
    {
        public Smoothstep() { EasingMode = EasingMode.EaseIn; }
        protected override double EaseInCore(double t) => t * t * (3 - 2 * t);
        protected override Freezable CreateInstanceCore() => new Smoothstep();
    }
}

/// A reply on its own small window, for replies that are asked to sit somewhere on the
/// display: "put it on the bottom", "top left". The window hugs the bubble, never takes
/// focus and stays out of captures.
sealed class ReplyOverlay
{
    const double padX = 32, padTop = 22, padBottom = 14;
    readonly Canvas canvas = new();
    OverlayWindow? window;
    int run;

    public Bubble Bubble { get; } = new() { Margin = new(0), HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top };
    public Reply? Reply => Bubble.Reply;
    public bool IsOpen => window != null;
    /// When set before the first reply, clicks fall through to whatever is underneath.
    public bool ClickThrough { get; init; }
    /// Where the bubble rests on the display, in device-independent units from the display's corner.
    public CGRect Frame { get; private set; }
    public nint Handle => window?.Handle ?? 0;
    public event Action? Dismissed;

    public ReplyOverlay()
    {
        canvas.Children.Add(Bubble);
        Bubble.Dismissed += () => { Close(); Dismissed?.Invoke(); };
    }

    /// Shows or restyles the reply on a display given in screen pixels.
    public void Show(Reply reply, Drawing.Rectangle display)
    {
        double scale = OverlayWindow.Scale;
        var screen = new CGSize(display.Width / scale, display.Height / scale);
        var origin = new CGPoint(display.Left / scale, display.Top / scale);
        Bubble.Show(reply, screen);
        var size = Bubble.Surface;
        var placement = reply.Style.Placement ?? ReplyPlacement.Top;
        Frame = AnnotationLayout.Clamped(AnnotationLayout.Origin(placement, size, screen), size, screen);

        // While a zoom is in flight the surface may be larger than where it settles.
        double from = Animate ? Math.Max(1, reply.ZoomFrom / reply.Style.Size) : 1;
        bool zooming = from > 1.001 && (DateTimeOffset.Now - reply.ZoomStart) < Bubble.ZoomTime;
        var reach = zooming
            ? new CGRect(Frame.MidX - Frame.Width * from / 2, Frame.Y, Frame.Width * from, Frame.Height * from).Union(Frame)
            : Frame;
        Place(reach, origin);
        if (window == null)
        {
            window = new OverlayWindow(canvas, ClickThrough);
            Place(reach, origin);
            window.Show();
        }
        int current = ++run;
        if (zooming) _ = Settle(current, origin);
    }

    async Task Settle(int current, CGPoint origin)
    {
        await Task.Delay(Bubble.ZoomTime);
        if (current == run && window != null) Place(Frame, origin);
    }

    void Place(CGRect reach, CGPoint origin)
    {
        var outer = new CGRect(origin.X + reach.X - padX, origin.Y + reach.Y - padTop,
            reach.Width + 2 * padX, reach.Height + padTop + padBottom);
        Canvas.SetLeft(Bubble, Frame.X - reach.X + padX);
        Canvas.SetTop(Bubble, Frame.Y - reach.Y + padTop);
        window?.Place(outer);
    }

    public void Close()
    {
        run++;
        var closing = window;
        window = null;
        if (closing == null) return;
        closing.Content = null;
        closing.Close();
        Bubble.Clear();
    }
}
