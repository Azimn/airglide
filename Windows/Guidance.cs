using System.Windows.Interop;
using Drawing = System.Drawing;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace Airglide;

// The drawn pointer, highlights and notes that guide the eye. They never send input.
sealed partial class Desktop
{
    Window? flight;
    public bool Guiding => flight != null;
    public Action? FlightChanged;
    public Func<Point>? Origin;

    public void Clear()
    {
        if (flight == null) return;
        flight.Close();
        flight = null;
        FlightChanged?.Invoke();
    }

    public static System.Windows.Shapes.Path Arrow() => new()
    {
        Data=Geometry.Parse("M1,6 Q0,0 6,1 L28,9 C33,12 31,16 27,18 L21,20 Q20,20 18,27 C16,31 12,33 9,28 Z"),
        Fill=Brushes.Black, Stroke=Brushes.White, StrokeThickness=2
    };

    public void Show(Step step)
    {
        Clear();
        double dpi = VisualTreeHelper.GetDpi(Approval).DpiScaleX;
        var canvas = new Canvas { IsHitTestVisible=false };
        var overlay = flight = new Window
        {
            Content=canvas, WindowStyle=WindowStyle.None, ResizeMode=ResizeMode.NoResize,
            AllowsTransparency=true, Background=Brushes.Transparent, ShowInTaskbar=false,
            ShowActivated=false, Topmost=true, Left=Screen.Left/dpi,Top=Screen.Top/dpi,
            Width=Screen.Width/dpi,Height=Screen.Height/dpi
        };
        overlay.SourceInitialized += (_,_) =>
        {
            var h = new WindowInteropHelper(overlay).Handle;
            SetWindowLong(h,-20,GetWindowLong(h,-20)|0x20|0x08000000|0x80);
            Exclude(h);
        };
        double x = (step.X ?? .5)*overlay.Width, y = (step.Y ?? .5)*overlay.Height;
        if (step.Action=="highlight")
        {
            double width = overlay.Width * step.Width!.Value,height = overlay.Height * step.Height!.Value;
            var rect = new Rectangle { Width=width, Height=height, RadiusX=10,RadiusY=10,
                Stroke=Ink("#30AFFD"),StrokeThickness=3,Fill=Ink("#3430AFFD") };
            Canvas.SetLeft(rect,x);
            Canvas.SetTop(rect,y);
            canvas.Children.Add(rect);
            var clip = new RectangleGeometry(new Rect(0,0,width,height));
            rect.Clip=clip;
            clip.BeginAnimation(RectangleGeometry.RectProperty,new RectAnimation(
                new Rect(0,0,0,height),new Rect(0,0,width,height),TimeSpan.FromMilliseconds(Animate?480:1)));
            x+=width*.5;
            y+=height*.5;
        }
        var arrow = Arrow();
        canvas.Children.Add(arrow);
        var move = new TranslateTransform();
        arrow.RenderTransform=move;
        var origin = Origin?.Invoke() ?? new Point(overlay.Left+overlay.Width/2,overlay.Top+70);
        double startY = origin.Y-overlay.Top;
        Ease(move,TranslateTransform.XProperty,origin.X-overlay.Left,x,300);
        var arc = new DoubleAnimationUsingKeyFrames();
        arc.KeyFrames.Add(new LinearDoubleKeyFrame(startY,TimeSpan.Zero));
        arc.KeyFrames.Add(new SplineDoubleKeyFrame((startY+y)/2-44,TimeSpan.FromMilliseconds(100),new KeySpline(.45,0,.8,.6)));
        arc.KeyFrames.Add(new SplineDoubleKeyFrame(y,TimeSpan.FromMilliseconds(300),new KeySpline(.15,.55,.25,1)));
        if (Animate) move.BeginAnimation(TranslateTransform.YProperty,arc);
        else move.Y=y;
        if (step.Message.Length>0)
        {
            var note = Pill(new TextBlock {Text=step.Message,TextWrapping=TextWrapping.Wrap,MaxWidth=300,
                FontSize=15,FontWeight=FontWeights.SemiBold,Margin=new(9,6,9,6)},"#FAFFFFFF");
            note.CornerRadius=new(18);
            note.Measure(new Size(350,overlay.Height));
            Canvas.SetLeft(note,Math.Clamp(x+32,4,overlay.Width-note.DesiredSize.Width-4));
            Canvas.SetTop(note,Math.Max(4,Math.Min(y+18,overlay.Height-note.DesiredSize.Height-8)));
            canvas.Children.Add(note);
            var grow = new ScaleTransform();
            note.RenderTransform=grow;
            Ease(grow,ScaleTransform.ScaleXProperty,0,1,510);
        }
        overlay.Show();
        FlightChanged?.Invoke();
        _ = Expire(overlay);
    }

    async Task Expire(Window overlay)
    {
        await Task.Delay(6500);
        if (flight==overlay) Clear();
    }

    public void MarkWindow(nint hwnd)
    {
        if (!GetWindowRect(hwnd,out var rect)) return;
        var clip = Drawing.Rectangle.Intersect(Screen,Drawing.Rectangle.FromLTRB(rect.L,rect.T,rect.R,rect.B));
        if (clip.Width < 60 || clip.Height < 60) return;
        Show(new("highlight","",(clip.X-Screen.X+4.0)/Screen.Width,(clip.Y-Screen.Y+4.0)/Screen.Height,
            (clip.Width-8.0)/Screen.Width,(clip.Height-8.0)/Screen.Height));
    }
}
