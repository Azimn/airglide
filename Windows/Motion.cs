using System.Windows.Input;

namespace Airglide;

static class UI
{
    public static readonly bool Animate = SystemParameters.ClientAreaAnimation ||
        Environment.GetCommandLineArgs().Contains("--animate");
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
}

sealed class Mark : FrameworkElement
{
    readonly double phase = Random.Shared.NextDouble() * 6;
    Pen? outline;
    public double Level;
    public bool Busy;
    double amplitude, activity;
    public Mark(double side, bool outlined = false)
    {
        Width = Height = side;
        if (outlined) ShowFocus(false);
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && Animate) CompositionTarget.Rendering += Frame;
            else CompositionTarget.Rendering -= Frame;
        };
    }

    public void ShowFocus(bool focused)
    {
        // Trace the strokes instead of drawing a rectangular focus adorner.
        outline = new Pen(focused ? Brushes.White : Ink("#E0FFFFFF"),Width*.82*(focused ? .064 : .042));
        outline.Freeze();
        InvalidateVisual();
    }

    void Frame(object? sender, EventArgs args)
    {
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double t = Animate ? Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency + phase : 0;
        amplitude += (Level - amplitude) * (Level > amplitude ? .42 : .13);
        activity += ((Busy ? 1 : 0) - activity)*.14;
        double slow = Math.Sin(t*2.55);
        double wave = slow + (Math.Sin(t*5.2)-slow)*activity;
        double side = outline == null ? Width : Width*.82;
        double inset = (Width-side)/2;
        for (int sign=-1; sign<=1; sign+=2)
        {
            double stretch = 1 + .032 * slow * sign + .16 * amplitude;
            double flex = sign * (.016 * wave + .038 * amplitude);
            double offset = sign * wave * (.025 + .030 * activity);
            Point P(double u, double v) => new(inset+(u + (sign > 0 ? .322 : 0))*side,
                inset+((sign > 0 ? -.074 : 0) + .54 + (v-.54)*stretch + offset)*side);
            var shape = new StreamGeometry();
            using (var c = shape.Open())
            {
                c.BeginFigure(P(.52,.135),true,true);
                c.BezierTo(P(.586,.12),P(.646,.18),P(.635,.26),true,true);
                c.BezierTo(P(.616,.407),P(.443+flex,.442),P(.36+flex,.55),true,true);
                c.BezierTo(P(.277+flex,.658),P(.39,.932),P(.188,.94),true,true);
                c.BezierTo(P(.103,.945),P(.037,.88),P(.05,.794),true,true);
                c.BezierTo(P(.074,.64),P(.22+flex,.615),P(.302+flex,.51),true,true);
                c.BezierTo(P(.384+flex,.405),P(.318,.181),P(.52,.135),true,true);
            }
            if (outline != null) dc.DrawGeometry(null,outline,shape);
            dc.DrawGeometry(Brushes.Black,null,shape);
        }
    }
}
