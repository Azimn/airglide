global using System;
global using System.Collections.Generic;
global using System.Diagnostics;
global using System.IO;
global using System.Linq;
global using System.Text.RegularExpressions;
global using System.Threading;
global using System.Threading.Tasks;
global using System.Windows;
global using System.Windows.Controls;
global using System.Windows.Media;
global using System.Windows.Media.Animation;
global using Forms = System.Windows.Forms;
global using static Airglide.UI;
using System.Globalization;
using System.Windows.Input;
using System.Windows.Shapes;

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

record ReplyStyle(string? Color = null, double? Scale = null, bool? Bold = null, bool? Underline = null, bool? Italic = null)
{
    public ReplyStyle Apply(ReplyStyle edit)
    {
        string? ink = Color;
        if (edit.Color != null)
        {
            try
            {
                var c = Ink(edit.Color).Color;
                ink = c.R+c.G+c.B < 120 ? "#FFFFFF" : $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            }
            catch (FormatException) { }
        }
        return new(ink, Math.Clamp(edit.Scale ?? Scale ?? 1,.75,4), edit.Bold ?? Bold,
            edit.Underline ?? Underline,edit.Italic ?? Italic);
    }

    public static ReplyStyle? Edit(string words)
    {
        var match = Regex.Match(words, @"^(?:(?:okay|ok|please|actually|can you|could you|would you|write|make|show|that|this|it|the|text|reply|answer|in|really|way|much|a lot|more|change|to|color|turn|say|draw|do) )*(red|blue|green|pink|purple|white|yellow|#[0-9a-f]{6}|big(?:ger)?|larger|huge|smaller|tiny|bold|underline[d]?|italic[s]?|normal|reset|3x)(?: please)?$");
        return match.Groups[1].Value switch
        {
            "" => null,
            "bigger" or "big" or "larger" or "huge" or "3x" => new(Scale:3),
            "smaller" or "tiny" => new(Scale:.8),
            "normal" or "reset" => new("white",1,false,false,false),
            "bold" => new(Bold:true),
            "underline" or "underlined" => new(Underline:true),
            "italics" or "italic" => new(Italic:true),
            "red" => new("#FF334F"),
            "blue" => new("#65BFFF"),
            "green" => new("#75F4AE"),
            var name => new(name)
        };
    }
}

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
