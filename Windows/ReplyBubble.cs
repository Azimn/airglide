using System.Windows.Shapes;

namespace Airglide;

sealed class Bubble : Grid
{
    readonly Border body;
    readonly TextBlock label = new() { TextWrapping = TextWrapping.Wrap, FontFamily = new("Segoe UI") };
    readonly Ellipse dot = new() { Fill = Brushes.Black, Width = 14, Height = 14,
        HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false };
    public string Words => label.Text;
    public ReplyStyle StyleInfo { get; private set; } = new();

    public Bubble()
    {
        Margin = new(13,9,13,6);
        HorizontalAlignment = HorizontalAlignment.Center;
        body = Pill(label,"#FF000000");
        body.BorderThickness = new(0);
        Children.Add(body);
        Children.Add(dot);
        Visibility = Visibility.Collapsed;
    }

    public void Write(string words, ReplyStyle? style = null)
    {
        body.Clip = null;
        dot.BeginAnimation(OpacityProperty,null);
        dot.Opacity = 0;
        if (words.Length == 0) { Visibility = Visibility.Collapsed; label.Text = ""; return; }
        StyleInfo = new ReplyStyle().Apply(style ?? new());
        label.Text = words;
        label.FontWeight = StyleInfo.Bold == true ? FontWeights.Bold : FontWeights.SemiBold;
        label.FontStyle = StyleInfo.Italic == true ? FontStyles.Italic : FontStyles.Normal;
        label.TextDecorations = StyleInfo.Underline == true ? TextDecorations.Underline : null;
        label.Foreground = Ink(StyleInfo.Color ?? "white");
        double scale = StyleInfo.Scale ?? 1;
        label.FontSize = 19*scale;
        body.Padding = new(17*scale,7*scale,17*scale,7*scale);
        body.CornerRadius = new(22*scale);
        Visibility = Visibility.Visible;
        if (!Animate) return;
        label.InvalidateMeasure();
        body.InvalidateMeasure();
        body.Measure(new Size(MaxWidth, double.PositiveInfinity));
        var size = body.DesiredSize;
        var clip = new RectangleGeometry(new Rect(size));
        body.Clip = clip;
        int ms = Math.Clamp(words.Length*19,280,1250);
        var wipe = new RectAnimation(new Rect(0,0,0,size.Height),new Rect(size),TimeSpan.FromMilliseconds(ms));
        wipe.Completed += (_,_) => { if (body.Clip == clip) body.Clip = null; };
        clip.BeginAnimation(RectangleGeometry.RectProperty,wipe);
        var move = new TranslateTransform();
        dot.RenderTransform = move;
        move.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(0,size.Width+4,TimeSpan.FromMilliseconds(ms)));
        dot.Opacity = 1;
        dot.BeginAnimation(OpacityProperty,new DoubleAnimation(1,0,TimeSpan.FromMilliseconds(120))
            { BeginTime = TimeSpan.FromMilliseconds(ms) });
    }
}
