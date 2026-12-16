using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Threading;
using Curve = System.Windows.Shapes.Path;
using Drawing = System.Drawing;
using Ellipse = System.Windows.Shapes.Ellipse;
using Stroked = System.Windows.Shapes.Shape;

namespace Airglide;

/// Measures reply and coaching text with the fonts the views draw with.
sealed class WindowsText : TextMeasuring
{
    static readonly FontFamily family = new("Segoe UI");

    [ModuleInitializer]
    internal static void Install() => ReplyBubble.Text = new WindowsText();

    public static FontWeight Weight(int weight) =>
        weight >= 700 ? FontWeights.Bold : weight >= 500 ? FontWeights.SemiBold : FontWeights.Normal;

    public CGSize Measure(string text, double fontSize, int weight, double maxWidth)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(family, FontStyles.Normal, Weight(weight), FontStretches.Normal), fontSize, Brushes.Black, 1.0);
        if (!double.IsInfinity(maxWidth)) formatted.MaxTextWidth = Math.Clamp(maxWidth, 1, 3000000);
        return new CGSize(formatted.WidthIncludingTrailingWhitespace, formatted.Height);
    }
}

partial record struct ControlSnapshot
{
    internal ControlSnapshot(Desktop.Landmark control)
        : this(control.Name, control.Role, new CGRect(control.Bounds.X, control.Bounds.Y, control.Bounds.Width, control.Bounds.Height)) { }
}

partial record ControlAnchor
{
    internal ControlAnchor Resolved(IEnumerable<Desktop.Landmark> against, CGRect display,
        string? frontmostBundleID, bool accessGranted = true) =>
        Resolved(against.Select(control => new ControlSnapshot(control)).ToList(), display, frontmostBundleID, accessGranted);
}

partial class AnnotationStore
{
    internal void ReconcileAnchors(IEnumerable<Desktop.Landmark> controls, CGRect display,
        string? frontmostBundleID, bool accessGranted = true) =>
        ReconcileAnchors(controls.Select(control => new ControlSnapshot(control)).ToList(), display, frontmostBundleID, accessGranted);
}

/// A small transparent window that floats above other apps without ever taking focus.
/// It hugs what it shows, so moving it costs little, and it stays out of captures
/// unless Airglide runs with --recordable.
sealed class OverlayWindow : Window
{
    static double? scale;
    /// Screen pixels per device-independent unit.
    public static double Scale
    {
        get
        {
            if (scale is double known) return known;
            using var g = Drawing.Graphics.FromHwnd(0);
            return (scale = g.DpiX / 96.0).Value;
        }
    }

    public bool ClickThrough { get; }
    public nint Handle { get; private set; }

    public OverlayWindow(UIElement content, bool clickThrough)
    {
        ClickThrough = clickThrough;
        Content = content;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = !clickThrough;
        SourceInitialized += (_, _) =>
        {
            Handle = new WindowInteropHelper(this).Handle;
            // Never activate, stay out of Alt+Tab and, when asked, let every click fall through.
            int style = GetWindowLong(Handle, -20) | 0x08000000 | 0x80 | (clickThrough ? 0x20 | 0x80000 : 0);
            SetWindowLong(Handle, -20, style);
            Desktop.Exclude(Handle);
        };
    }

    /// Moves and sizes the window, in device-independent units on the virtual desktop.
    public void Place(CGRect frame)
    {
        Left = frame.X;
        Top = frame.Y;
        Width = Math.Max(1, frame.Width);
        Height = Math.Max(1, frame.Height);
    }

    public int ExtendedStyle => Handle == 0 ? 0 : GetWindowLong(Handle, -20);

    /// Where the window really is, in screen pixels.
    public Drawing.Rectangle PixelFrame => Handle != 0 && GetWindowRect(Handle, out var r)
        ? Drawing.Rectangle.FromLTRB(r.L, r.T, r.R, r.B) : Drawing.Rectangle.Empty;

    [StructLayout(LayoutKind.Sequential)] internal struct Edges { public int L, T, R, B; }
    [DllImport("user32")] static extern int GetWindowLong(nint window, int index);
    [DllImport("user32")] static extern int SetWindowLong(nint window, int index, int value);
    [DllImport("user32")] internal static extern bool GetWindowRect(nint window, out Edges rect);
    [DllImport("user32")] internal static extern bool IsWindow(nint window);
    [DllImport("user32")] internal static extern nint GetForegroundWindow();
    [DllImport("user32")] internal static extern uint GetWindowThreadProcessId(nint window, out int process);
    [DllImport("user32")] internal static extern nint WindowFromPoint(Drawing.Point point);
    [DllImport("user32")] internal static extern nint GetAncestor(nint window, int mode);
}

/// Shows every annotation in a store over one display: callouts with arrows to real
/// controls, checklists that update and staged drawings. Each part is its own small
/// click-through window. Nothing here ever touches the app or document underneath.
sealed class CoachingOverlayView : IDisposable
{
    readonly AnnotationStore store;
    readonly Func<Drawing.Rectangle> display;
    readonly Action<Guid>? onDismiss;
    readonly bool allowsHitTesting;
    readonly Dictionary<Guid, SingleAnnotationOverlay> overlays = new();
    readonly DispatcherTimer reconcile = new() { Interval = TimeSpan.FromMilliseconds(700) };
    readonly DispatcherTimer follow = new() { Interval = TimeSpan.FromMilliseconds(33) };
    readonly CancellationTokenSource life = new();
    Func<nint>? chosen;
    bool following, scanning, disposed;
    nint tracked;
    OverlayWindow.Edges baseline;
    CGPoint drift;

    /// The display is given in screen pixels each time it is needed, so the overlay follows a display change.
    public CoachingOverlayView(AnnotationStore store, Func<Drawing.Rectangle> display, Action<Guid>? onDismiss = null,
        bool allowsHitTesting = false)
    {
        this.store = store;
        this.display = display;
        this.onDismiss = onDismiss;
        this.allowsHitTesting = allowsHitTesting;
        reconcile.Tick += async (_, _) => await Reconcile();
        follow.Tick += (_, _) => Follow();
        store.Changed += Sync;
        Sync();
    }

    /// Keeps control-linked annotations on their controls: a light poll moves them with the
    /// window, and every 700 ms the controls are read again. Without a window of its own to
    /// watch, it follows the app in front.
    public void FollowControls(Func<nint>? window = null)
    {
        chosen = window;
        following = true;
        Sync();
    }

    public int WindowCount => overlays.Values.Sum(overlay => overlay.Windows.Count());
    public IEnumerable<OverlayWindow> Windows => overlays.Values.SelectMany(overlay => overlay.Windows);
    /// The card of one annotation on the display, in device-independent units from the display's corner.
    public CGRect? CardFrame(Guid id) => overlays.TryGetValue(id, out var overlay) ? overlay.CardFrame : null;
    /// Where one annotation's arrow points on the display, in device-independent units.
    public CGPoint? ArrowTarget(Guid id) => overlays.TryGetValue(id, out var overlay) ? overlay.ArrowTarget : null;
    public OverlayWindow? CardWindow(Guid id) => overlays.TryGetValue(id, out var overlay) ? overlay.CardWindow : null;
    public FrameworkElement? Card(Guid id) => overlays.TryGetValue(id, out var overlay) ? overlay.Card : null;

    void Sync()
    {
        if (disposed) return;
        var bounds = display();
        double scale = OverlayWindow.Scale;
        var screen = new CGSize(bounds.Width / scale, bounds.Height / scale);
        var origin = new CGPoint(bounds.Left / scale, bounds.Top / scale);
        var live = new HashSet<Guid>();
        foreach (var annotation in store.Annotations.ToList())
        {
            var id = annotation.Id;
            live.Add(id);
            if (!overlays.TryGetValue(id, out var overlay))
                overlays[id] = overlay = new SingleAnnotationOverlay(allowsHitTesting, () =>
                {
                    store.Dismiss(id);
                    onDismiss?.Invoke(id);
                });
            overlay.Update(Drifted(annotation, screen), screen, origin);
        }
        foreach (var id in overlays.Keys.Where(id => !live.Contains(id)).ToList())
        {
            overlays[id].Close();
            overlays.Remove(id);
        }
        bool linked = following && store.Annotations.Any(Linked);
        if (linked && tracked == 0) Track(Front());
        if (!linked) { tracked = 0; drift = CGPoint.Zero; }
        reconcile.IsEnabled = linked;
        follow.IsEnabled = linked && tracked != 0;
    }

    static bool Linked(AnchoredAnnotation annotation) => annotation.Anchor?.ControlName is { Length: > 0 };

    // Until the controls are read again, a linked annotation moves by as much as its window has.
    AnchoredAnnotation Drifted(AnchoredAnnotation annotation, CGSize screen)
    {
        if (drift == CGPoint.Zero || !Linked(annotation) || annotation.Anchor is not ControlAnchor anchor) return annotation;
        double dx = drift.X / screen.Width, dy = drift.Y / screen.Height;
        return annotation with
        {
            Anchor = anchor with
            {
                Point = new CGPoint(anchor.Point.X + dx, anchor.Point.Y + dy),
                TargetRect = anchor.TargetRect?.OffsetBy(dx, dy)
            }
        };
    }

    nint Front()
    {
        if (chosen != null) return chosen();
        nint front = OverlayWindow.GetForegroundWindow();
        if (front != 0)
        {
            OverlayWindow.GetWindowThreadProcessId(front, out int process);
            if (process != Environment.ProcessId) return front;
        }
        return tracked != 0 && OverlayWindow.IsWindow(tracked) ? tracked : 0;
    }

    void Track(nint window)
    {
        if (window == 0 || !OverlayWindow.GetWindowRect(window, out var rect)) return;
        tracked = window;
        baseline = rect;
        drift = CGPoint.Zero;
    }

    void Follow()
    {
        if (tracked == 0 || !OverlayWindow.IsWindow(tracked) || !OverlayWindow.GetWindowRect(tracked, out var now)) return;
        double scale = OverlayWindow.Scale;
        var moved = new CGPoint((now.L - baseline.L) / scale, (now.T - baseline.T) / scale);
        if (moved == drift) return;
        drift = moved;
        Sync();
    }

    /// Reads the controls of the watched window again and settles every anchor on what is really there.
    public async Task Reconcile()
    {
        if (scanning || disposed || !store.Annotations.Any(annotation => annotation.Anchor != null)) return;
        nint window = Front();
        if (window == 0 || !OverlayWindow.GetWindowRect(window, out var before)) return;
        scanning = true;
        try
        {
            var bounds = display();
            List<Desktop.Landmark> controls;
            bool accessGranted = true;
            try { controls = await Desktop.Landmarks(Desktop.Target.Read(window, bounds, 0), true, life.Token); }
            catch (OperationCanceledException) { return; }
            catch (Exception e) when (e.InnerException is UnauthorizedAccessException)
            {
                controls = new();
                accessGranted = false;
            }
            catch (Exception) { return; }
            // A window that moved during the read would leave the anchors behind it.
            if (disposed || !OverlayWindow.GetWindowRect(window, out var after) ||
                after.L != before.L || after.T != before.T) return;
            OverlayWindow.GetWindowThreadProcessId(window, out int process);
            string? front = null;
            try { front = Process.GetProcessById(process).ProcessName; } catch (Exception) { }
            tracked = window;
            baseline = after;
            drift = CGPoint.Zero;
            store.ReconcileAnchors(controls, new CGRect(bounds.X, bounds.Y, bounds.Width, bounds.Height), front, accessGranted);
            Sync();
        }
        finally { scanning = false; }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        store.Changed -= Sync;
        life.Cancel();
        reconcile.Stop();
        follow.Stop();
        foreach (var overlay in overlays.Values) overlay.Close();
        overlays.Clear();
    }

    sealed class SingleAnnotationOverlay
    {
        const double pad = 12;
        readonly bool hitTesting;
        readonly Action dismiss;
        readonly Canvas cardCanvas = new(), arrowCanvas = new(), shapesCanvas = new();
        OverlayWindow? cardWindow, arrowWindow, shapesWindow;
        AnchoredAnnotation? cardKey;
        IReadOnlyList<AnnotationShape>? shapesKey;
        (CGPoint Start, CGPoint Control, CGPoint Tip, uint Color, bool Stale)? arrowKey;
        CGSize cardSize, lastScreen;
        CGRect shapesBounds;
        Guid reveal;
        bool shown;

        public CGRect? CardFrame { get; private set; }
        public CGPoint? ArrowTarget { get; private set; }
        public FrameworkElement? Card { get; private set; }
        public OverlayWindow? CardWindow => cardWindow;
        public IEnumerable<OverlayWindow> Windows =>
            new[] { cardWindow, arrowWindow, shapesWindow }.Where(window => window != null)!;

        public SingleAnnotationOverlay(bool hitTesting, Action dismiss)
        {
            this.hitTesting = hitTesting;
            this.dismiss = dismiss;
        }

        public void Update(AnchoredAnnotation annotation, CGSize screen, CGPoint origin)
        {
            bool fresh = !shown || reveal != annotation.Reveal;
            shown = true;
            reveal = annotation.Reveal;
            bool resized = screen != lastScreen;
            lastScreen = screen;
            var frame = AnnotationLayout.CalloutFrame(annotation, screen);
            bool hasCard = !string.IsNullOrEmpty(annotation.Title) || annotation.Text.Length != 0 || annotation.Checklist.Count != 0;

            var visible = annotation.VisibleShapes;
            if (visible.Count == 0)
            {
                Close(ref shapesWindow);
                shapesKey = null;
            }
            else
            {
                if (fresh || resized || shapesKey == null || !shapesKey.SequenceEqual(visible))
                {
                    shapesKey = visible.ToList();
                    shapesBounds = AnnotationShapesLayer.Build(shapesCanvas, visible, screen, fresh);
                }
                Show(ref shapesWindow, shapesCanvas, shapesBounds.OffsetBy(origin.X, origin.Y), true);
            }

            if (!hasCard)
            {
                Close(ref cardWindow);
                Close(ref arrowWindow);
                cardKey = null;
                arrowKey = null;
                Card = null;
                CardFrame = null;
                ArrowTarget = null;
                return;
            }

            var key = annotation with { Anchor = null, Shapes = Array.Empty<AnnotationShape>(), VisibleStage = null };
            if (fresh || resized || Card == null || key != cardKey)
            {
                cardKey = key;
                Card = AnnotationCardView.Build(annotation, frame.Width, screen, hitTesting, dismiss, out cardSize);
                cardCanvas.Children.Clear();
                Canvas.SetLeft(Card, pad);
                Canvas.SetTop(Card, pad);
                cardCanvas.Children.Add(Card);
                if (fresh) AnnotationCardView.Appear(Card);
            }
            // The card keeps its natural size, centered where the layout put it and kept on the display.
            double left = Math.Clamp(frame.MidX - cardSize.Width / 2, 0, Math.Max(0, screen.Width - cardSize.Width));
            double top = Math.Clamp(frame.MidY - cardSize.Height / 2, 0, Math.Max(0, screen.Height - cardSize.Height));
            var card = new CGRect(left, top, cardSize.Width, cardSize.Height);
            CardFrame = card;
            Show(ref cardWindow, cardCanvas, card.InsetBy(-pad, -pad).OffsetBy(origin.X, origin.Y), !hitTesting);

            if (annotation.Anchor is not ControlAnchor anchor)
            {
                Close(ref arrowWindow);
                arrowKey = null;
                ArrowTarget = null;
                return;
            }
            var target = new CGPoint(anchor.Point.X * screen.Width, anchor.Point.Y * screen.Height);
            ArrowTarget = target;
            var curve = AnnotationLayout.ArrowGeometry(from: card, to: target);
            var (wingLeft, wingRight) = AnchoredArrowShape.Wings(curve.Control, curve.Tip);
            var points = new[] { curve.Start, curve.Control, curve.Tip, wingLeft, wingRight };
            double minX = Math.Floor(points.Min(p => p.X) - pad), minY = Math.Floor(points.Min(p => p.Y) - pad);
            var bounds = new CGRect(minX, minY, Math.Ceiling(points.Max(p => p.X) + pad) - minX, Math.Ceiling(points.Max(p => p.Y) + pad) - minY);
            CGPoint Local(CGPoint p) => new(Math.Round(p.X - minX, 1), Math.Round(p.Y - minY, 1));
            bool stale = anchor.Status == AnchorStatus.Stale;
            var shape = (Local(curve.Start), Local(curve.Control), Local(curve.Tip), annotation.ResolvedArrowRGB, stale);
            if (fresh || shape != arrowKey)
            {
                arrowKey = shape;
                AnchoredArrowShape.Build(arrowCanvas, shape.Item1, shape.Item2, shape.Item3, annotation.ResolvedArrowRGB,
                    stale ? 0.45 : 0.96, 3.5, stale, fresh);
            }
            Show(ref arrowWindow, arrowCanvas, bounds.OffsetBy(origin.X, origin.Y), true);
        }

        static void Show(ref OverlayWindow? window, Canvas canvas, CGRect frame, bool clickThrough)
        {
            if (window == null)
            {
                window = new OverlayWindow(canvas, clickThrough);
                window.Place(frame);
                window.Show();
            }
            else if (window.Left != frame.X || window.Top != frame.Y ||
                window.Width != Math.Max(1, frame.Width) || window.Height != Math.Max(1, frame.Height))
                window.Place(frame);
        }

        static void Close(ref OverlayWindow? window)
        {
            if (window == null) return;
            window.Content = null;
            window.Close();
            window = null;
        }

        public void Close()
        {
            Close(ref cardWindow);
            Close(ref arrowWindow);
            Close(ref shapesWindow);
        }
    }

    // Reveals a stroke from its start, the way a pen would draw it. Only how the stroke
    // is painted changes, never the layout.
    static void Trim(Stroked shape, TimeSpan begin, TimeSpan duration)
    {
        double length = 0;
        foreach (var figure in shape.RenderedGeometry.GetFlattenedPathGeometry().Figures)
        {
            var from = figure.StartPoint;
            foreach (var segment in figure.Segments)
            {
                var points = segment switch
                {
                    PolyLineSegment many => many.Points.ToArray(),
                    LineSegment one => new[] { one.Point },
                    _ => Array.Empty<Point>()
                };
                foreach (var to in points) { length += (to - from).Length; from = to; }
            }
            if (figure.IsClosed) length += (figure.StartPoint - from).Length;
        }
        double units = length / Math.Max(0.5, shape.StrokeThickness) + 2;
        shape.StrokeDashCap = PenLineCap.Flat;
        shape.StrokeDashArray = new DoubleCollection { units, units };
        shape.StrokeDashOffset = units;
        var draw = new DoubleAnimation(units, 0, duration) { BeginTime = begin };
        draw.Completed += (_, _) =>
        {
            shape.StrokeDashArray = null;
            shape.BeginAnimation(Stroked.StrokeDashOffsetProperty, null);
            shape.StrokeDashOffset = 0;
        };
        shape.BeginAnimation(Stroked.StrokeDashOffsetProperty, draw);
    }

    static Curve Stroke(Geometry data, Color color, double width) => new()
    {
        Data = data, Stroke = new SolidColorBrush(color), StrokeThickness = width,
        StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
    };

    static class AnchoredArrowShape
    {
        public static (CGPoint Left, CGPoint Right) Wings(CGPoint control, CGPoint tip)
        {
            double angle = Math.Atan2(tip.Y - control.Y, tip.X - control.X);
            const double wing = 13, spread = 0.52;
            return (new CGPoint(tip.X - wing * Math.Cos(angle - spread), tip.Y - wing * Math.Sin(angle - spread)),
                new CGPoint(tip.X - wing * Math.Cos(angle + spread), tip.Y - wing * Math.Sin(angle + spread)));
        }

        public static (Geometry Shaft, Geometry Head) Geometries(CGPoint start, CGPoint control, CGPoint tip)
        {
            static Point P(CGPoint p) => new(p.X, p.Y);
            var (left, right) = Wings(control, tip);
            var shaft = new PathGeometry();
            var line = new PathFigure { StartPoint = P(start), IsFilled = false };
            line.Segments.Add(new QuadraticBezierSegment(P(control), P(tip), true));
            shaft.Figures.Add(line);
            var head = new PathGeometry();
            var wings = new PathFigure { StartPoint = P(left), IsFilled = false };
            wings.Segments.Add(new PolyLineSegment(new[] { P(tip), P(right) }, true));
            head.Figures.Add(wings);
            return (shaft, head);
        }

        /// Draws an arrow into a canvas: the shaft first, then the head.
        public static void Build(Canvas canvas, CGPoint start, CGPoint control, CGPoint tip, uint rgb,
            double opacity, double width, bool dashed, bool reveal)
        {
            canvas.Children.Clear();
            canvas.IsHitTestVisible = false;
            foreach (var part in Parts(start, control, tip, Bubble.Tint(rgb, opacity), width, dashed, reveal)) canvas.Children.Add(part);
        }

        public static IEnumerable<UIElement> Parts(CGPoint start, CGPoint control, CGPoint tip, Color color,
            double width, bool dashed, bool reveal)
        {
            var (shaftData, headData) = Geometries(start, control, tip);
            var shaft = Stroke(shaftData, color, width);
            var head = Stroke(headData, color, width);
            if (dashed)
            {
                shaft.StrokeDashArray = new DoubleCollection { 6 / width, 5 / width };
                shaft.StrokeDashCap = PenLineCap.Round;
            }
            if (reveal && Animate)
            {
                if (dashed)
                {
                    foreach (var part in new[] { shaft, head })
                        part.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(300)));
                }
                else
                {
                    Trim(shaft, TimeSpan.Zero, TimeSpan.FromMilliseconds(240));
                    Trim(head, TimeSpan.FromMilliseconds(240), TimeSpan.FromMilliseconds(60));
                }
            }
            return new UIElement[] { shaft, head };
        }
    }

    static class AnnotationShapesLayer
    {
        /// Draws the shapes into a canvas and returns the part of the display they cover.
        public static CGRect Build(Canvas canvas, IReadOnlyList<AnnotationShape> shapes, CGSize screen, bool reveal)
        {
            canvas.Children.Clear();
            canvas.IsHitTestVisible = false;
            Point Pt(CGPoint p) => new(p.X * screen.Width, p.Y * screen.Height);
            Rect Box(CGRect r) => new(r.MinX * screen.Width, r.MinY * screen.Height, r.Width * screen.Width, r.Height * screen.Height);
            CGPoint At(Point p) => new(p.X, p.Y);
            var drawn = new List<(UIElement Element, Rect Bounds)>();
            var draw = TimeSpan.FromMilliseconds(300);
            foreach (var shape in shapes)
            {
                var color = Bubble.Tint(shape.StrokeRGB);
                Geometry? data = null;
                switch (shape.Shape)
                {
                    case AnnotationShape.Geometry.Circle circle:
                        double radius = circle.Radius * Math.Min(screen.Width, screen.Height);
                        data = new EllipseGeometry(Pt(circle.Center), radius, radius);
                        break;
                    case AnnotationShape.Geometry.Ellipse ellipse:
                        data = new EllipseGeometry(Box(ellipse.Rect));
                        break;
                    case AnnotationShape.Geometry.Rectangle rectangle:
                        data = new RectangleGeometry(Box(rectangle.Rect), rectangle.CornerRadius, rectangle.CornerRadius);
                        break;
                    case AnnotationShape.Geometry.Line line:
                        data = new LineGeometry(Pt(line.From), Pt(line.To));
                        break;
                    case AnnotationShape.Geometry.Arrow arrow:
                    {
                        Point a = Pt(arrow.From), b = Pt(arrow.To);
                        var mid = new CGPoint((a.X + b.X) / 2, (a.Y + b.Y) / 2 + (arrow.Curved ? -24 : 0));
                        var (shaft, head) = AnchoredArrowShape.Geometries(At(a), mid, At(b));
                        var bounds = Rect.Union(shaft.Bounds, head.Bounds);
                        foreach (var part in AnchoredArrowShape.Parts(At(a), mid, At(b), color, shape.LineWidth, false, reveal))
                            drawn.Add((part, bounds));
                        break;
                    }
                    case AnnotationShape.Geometry.Polyline polyline when polyline.Points.Count > 0:
                    {
                        var path = new PathGeometry();
                        var figure = new PathFigure { StartPoint = Pt(polyline.Points[0]), IsClosed = polyline.Closed, IsFilled = false };
                        figure.Segments.Add(new PolyLineSegment(polyline.Points.Skip(1).Select(Pt), true));
                        path.Figures.Add(figure);
                        data = path;
                        break;
                    }
                    case AnnotationShape.Geometry.Label label:
                    {
                        var text = new TextBlock { Text = label.Text, FontFamily = new("Segoe UI"), FontSize = 13,
                            FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(color) };
                        Speak(text, label.Language);
                        var capsule = new Border { Child = text, Padding = new(8, 4, 8, 4), CornerRadius = new(12),
                            Background = new SolidColorBrush(Color.FromArgb(184, 0, 0, 0)) };
                        capsule.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        var at = Pt(label.At);
                        var size = capsule.DesiredSize;
                        var bounds = new Rect(at.X - size.Width / 2, at.Y - size.Height / 2, size.Width, size.Height);
                        if (reveal && Animate) capsule.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, draw));
                        drawn.Add((capsule, bounds));
                        break;
                    }
                }
                if (data == null) continue;
                var stroke = Stroke(data, color, shape.LineWidth);
                if (reveal && Animate) Trim(stroke, TimeSpan.Zero, draw);
                drawn.Add((stroke, data.Bounds));
            }
            if (drawn.Count == 0) return CGRect.Zero;
            var all = drawn.Select(item => item.Bounds).Aggregate(Rect.Union);
            double inset = shapes.Max(shape => shape.LineWidth) / 2 + 4;
            double left = Math.Floor(all.Left - inset), top = Math.Floor(all.Top - inset);
            foreach (var (element, bounds) in drawn)
            {
                // Strokes keep display coordinates and are shifted as a whole. Labels sit at their own corner.
                bool text = element is Border;
                Canvas.SetLeft(element, text ? bounds.Left - left : -left);
                Canvas.SetTop(element, text ? bounds.Top - top : -top);
                canvas.Children.Add(element);
            }
            return new CGRect(left, top, Math.Ceiling(all.Right + inset) - left, Math.Ceiling(all.Bottom + inset) - top);
        }
    }

    // Lets Windows pick the right fonts and direction for the language a label is written in.
    static void Speak(FrameworkElement element, string? language)
    {
        if (string.IsNullOrWhiteSpace(language)) return;
        try { element.Language = XmlLanguage.GetLanguage(language); }
        catch (Exception) { return; }
        string primary = language.Split('-', '_')[0].ToLowerInvariant();
        if (primary is "ar" or "he" or "fa" or "ur") element.FlowDirection = FlowDirection.RightToLeft;
    }

    static class AnnotationCardView
    {
        public static FrameworkElement Build(AnchoredAnnotation annotation, double width, CGSize screen,
            bool hitTesting, Action dismiss, out CGSize size)
        {
            var style = annotation.Style;
            double scale = style.Size;
            uint inkRGB = style.Ink;
            Brush fill = new SolidColorBrush(Bubble.Tint(style.Fill));
            Brush ink = new SolidColorBrush(Bubble.Tint(inkRGB));
            Brush Faded(double opacity) => new SolidColorBrush(Bubble.Tint(inkRGB, opacity));
            var font = new FontFamily("Segoe UI");
            double inner = Math.Max(40, width - 28 * scale);
            TextBlock Words(string text, double points, FontWeight weight, Brush brush) => new()
            {
                Text = text, FontFamily = font, FontSize = points * scale, FontWeight = weight, Foreground = brush,
                TextWrapping = TextWrapping.Wrap
            };

            var stack = new StackPanel { Width = inner };
            void Add(FrameworkElement element, double gap)
            {
                if (stack.Children.Count > 0) element.Margin = new(0, gap, 0, 0);
                stack.Children.Add(element);
            }

            if (annotation.StepNumber != null || annotation.Title != null || annotation.Shortcut != null)
            {
                var row = new DockPanel { LastChildFill = false };
                double used = 0;
                if (annotation.StepNumber is int step)
                {
                    var number = Words(step.ToString(CultureInfo.CurrentCulture), 12, FontWeights.Bold, fill);
                    number.HorizontalAlignment = HorizontalAlignment.Center;
                    number.VerticalAlignment = VerticalAlignment.Center;
                    var badge = new Grid { Width = 22 * scale, Height = 22 * scale, Margin = new(0, 0, 8 * scale, 0),
                        VerticalAlignment = VerticalAlignment.Top };
                    badge.Children.Add(new Ellipse { Fill = ink });
                    badge.Children.Add(number);
                    row.Children.Add(badge);
                    used += 30 * scale;
                }
                Border? keys = null;
                if (annotation.Shortcut is string shortcut)
                {
                    var key = Words(shortcut, 12, FontWeights.Bold, ink);
                    key.FontFamily = new FontFamily("Consolas");
                    key.TextWrapping = TextWrapping.NoWrap;
                    keys = new Border { Child = key, Padding = new(6 * scale, 2 * scale, 6 * scale, 2 * scale),
                        CornerRadius = new(5 * scale), BorderBrush = Faded(0.65), BorderThickness = new(1),
                        VerticalAlignment = VerticalAlignment.Top };
                    keys.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    used += keys.DesiredSize.Width + 8 * scale;
                }
                if (annotation.Title is string title)
                {
                    var heading = Words(title, 16, FontWeights.SemiBold, ink);
                    heading.MaxWidth = Math.Max(40, inner - used);
                    heading.Margin = new(0, 0, keys != null ? 8 * scale : 0, 0);
                    row.Children.Add(heading);
                }
                if (keys != null) row.Children.Add(keys);
                Add(row, 0);
            }

            if (annotation.SourceLabel is { Length: > 0 } source)
            {
                // The original name of a setting stays in the language of the interface it came from.
                var origin = Words($"UI row: {source}", 11.5, FontWeights.SemiBold, Faded(0.72));
                origin.FlowDirection = FlowDirection.LeftToRight;
                Add(origin, 6 * scale);
            }

            if (annotation.Text.Length != 0)
            {
                var body = Words(annotation.Text, 15, WindowsText.Weight(style.Bold == true ? 700 : 500), ink);
                body.FontStyle = style.Italic == true ? FontStyles.Italic : FontStyles.Normal;
                body.TextDecorations = style.Underline == true ? TextDecorations.Underline : null;
                Add(body, 6 * scale);
            }

            bool first = true;
            foreach (var item in annotation.Checklist)
            {
                var lines = new StackPanel();
                lines.Children.Add(Words(item.Title, 14, FontWeights.SemiBold, ink));
                if (item.Detail is { Length: > 0 } detail)
                    lines.Children.Add(Words(detail, 12, FontWeights.Normal, Faded(0.78)));
                if (item.State.FailureReason is string reason)
                    lines.Children.Add(Words(reason, 11.5, FontWeights.SemiBold, new SolidColorBrush(Bubble.Tint(0xFF334F))));
                else if (item.Evidence is { Length: > 0 } evidence)
                    lines.Children.Add(Words(evidence, 11.5, FontWeights.Normal, Faded(0.70)));
                foreach (FrameworkElement line in lines.Children)
                    if (line != lines.Children[0]) line.Margin = new(0, 2, 0, 0);
                var icon = ChecklistIcon(item.State, scale, inkRGB);
                icon.Margin = new(0, 2 * scale, 8 * scale, 0);
                DockPanel.SetDock(icon, Dock.Left);
                var entry = new DockPanel();
                entry.Children.Add(icon);
                entry.Children.Add(lines);
                Add(entry, first ? 8 * scale : 6 * scale);
                first = false;
            }

            var card = new Border { Child = stack, Background = fill, CornerRadius = new(14 * scale),
                Padding = new(14 * scale, 11 * scale, 14 * scale, 11 * scale) };
            Speak(card, annotation.Language);
            FrameworkElement surface = card;
            if (hitTesting)
            {
                var close = Bubble.CloseButton("Dismiss annotation", dismiss);
                var holder = new Grid { Background = Brushes.Transparent };
                holder.Children.Add(card);
                holder.Children.Add(close);
                holder.MouseEnter += (_, _) => { close.Opacity = 1; close.IsHitTestVisible = true; };
                holder.MouseLeave += (_, _) => { close.Opacity = 0; close.IsHitTestVisible = false; };
                var menu = new ContextMenu();
                if (annotation.Text.Length != 0)
                {
                    var copy = new MenuItem { Header = "Copy text" };
                    copy.Click += (_, _) => { try { Clipboard.SetText(annotation.Text); } catch (Exception) { } };
                    menu.Items.Add(copy);
                }
                var remove = new MenuItem { Header = "Dismiss" };
                remove.Click += (_, _) => dismiss();
                menu.Items.Add(remove);
                holder.ContextMenu = menu;
                surface = holder;
            }
            else surface.IsHitTestVisible = false;

            // A card taller than the display is scaled down as a whole, so no line is ever cut off.
            surface.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double natural = surface.DesiredSize.Height, limit = Math.Max(44, screen.Height - 2 * AnnotationLayout.Margin);
            double fit = natural > limit ? limit / natural : 1;
            if (fit < 1) surface.LayoutTransform = new ScaleTransform(fit, fit);
            size = new CGSize(surface.DesiredSize.Width * fit, natural * fit);
            return surface;
        }

        // The card fades in and settles from slightly smaller, a moment after its arrow starts.
        public static void Appear(FrameworkElement card)
        {
            if (!Animate) return;
            var grow = new ScaleTransform(0.94, 0.94);
            card.RenderTransformOrigin = new(0, 0);
            card.RenderTransform = grow;
            card.Opacity = 0;
            var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
            var begin = TimeSpan.FromMilliseconds(90);
            var time = TimeSpan.FromMilliseconds(240);
            card.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, time) { BeginTime = begin, EasingFunction = ease });
            var settle = new DoubleAnimation(0.94, 1, time) { BeginTime = begin, EasingFunction = ease };
            grow.BeginAnimation(ScaleTransform.ScaleXProperty, settle);
            grow.BeginAnimation(ScaleTransform.ScaleYProperty, settle);
        }

        static FrameworkElement ChecklistIcon(ChecklistItem.Status status, double scale, uint ink)
        {
            double side = 16 * scale;
            var icon = new Grid { Width = side, Height = side, VerticalAlignment = VerticalAlignment.Top };
            Curve Mark(string data, Brush brush, double thickness) => new()
            {
                Data = Geometry.Parse(data), Stroke = brush, StrokeThickness = thickness, Stretch = Stretch.Uniform,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
            };
            switch (status)
            {
                case ChecklistItem.Status.Verified:
                    icon.Children.Add(new Ellipse { Fill = new SolidColorBrush(Bubble.Tint(0x38DB79)) });
                    var check = Mark("M4,8.4 L7,11.2 L12,5.2", Brushes.White, 1.8 * scale);
                    check.Margin = new(side * .24);
                    icon.Children.Add(check);
                    break;
                case ChecklistItem.Status.Failed:
                    icon.Children.Add(new Curve { Data = Geometry.Parse("M8,1.5 L15,14 L1,14 Z"), Stretch = Stretch.Uniform,
                        Fill = new SolidColorBrush(Bubble.Tint(0xFF334F)), StrokeLineJoin = PenLineJoin.Round });
                    var bang = Mark("M8,6 L8,9.6 M8,11.9 L8,12", Brushes.White, 1.6 * scale);
                    bang.Margin = new(side * .42, side * .36, side * .42, side * .16);
                    icon.Children.Add(bang);
                    break;
                case ChecklistItem.Status.InProgress:
                    icon.Children.Add(new Ellipse { Stroke = new SolidColorBrush(Bubble.Tint(ink, 0.85)), StrokeThickness = 1.6 * scale,
                        StrokeDashArray = new DoubleCollection { 0.1, 2.2 }, StrokeDashCap = PenLineCap.Round, Margin = new(scale) });
                    break;
                default:
                    icon.Children.Add(new Ellipse { Stroke = new SolidColorBrush(Bubble.Tint(ink, 0.55)), StrokeThickness = 1.4 * scale,
                        Margin = new(scale) });
                    break;
            }
            return icon;
        }
    }
}
