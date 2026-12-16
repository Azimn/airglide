using System.Windows.Automation;
using System.Windows.Shapes;

namespace Airglide;

partial class Bar
{
    // Each agent has a separate HWND. Only the original window owns the tray
    // and hotkey, and starting another request never activates the new window.
    void ArrangeAgents()
    {
        var screen = desktop.Screen;
        double scale = IsLoaded ? VisualTreeHelper.GetDpi(this).DpiScaleX :
            Forms.Screen.PrimaryScreen!.Bounds.Width / SystemParameters.PrimaryScreenWidth;
        double width = screen.Width / scale;
        double height = screen.Height / scale - 60;
        int columns = Math.Clamp((int)(width/410),1,agents.Count);
        int rows = (agents.Count+columns-1)/columns;
        double rowHeight = Math.Min(325,height/rows);
        for (int i=0; i<agents.Count; i++)
        {
            var agent = agents[i];
            int row = i/columns;
            int count = Math.Min(columns,agents.Count-row*columns);
            double cell = width/count;
            double center = screen.Left/scale + (i%columns+.5)*cell;
            double oldCenter = agent.Left + agent.Width/2;
            agent.Width = Math.Min(1100,cell);
            agent.MaxHeight = Math.Max(120,row == rows-1 ? height-row*rowHeight : rowHeight);
            agent.Left = center-agent.Width/2;
            agent.Top = screen.Top/scale+8+row*rowHeight;
            agent.draft.Width = Math.Clamp(agent.Width-235,80,340);
            agent.answer.MaxWidth = Math.Max(100,agent.Width-92);
            agent.desktop.Approval.MaxWidth = Math.Min(500,agent.Width-20);
            if (agent.expanded)
            {
                agent.composer.UpdateLayout();
                agent.logoSlide.BeginAnimation(TranslateTransform.XProperty,null);
                agent.logoSlide.X = 29-agent.composer.ActualWidth/2;
            }
            if (agent.IsVisible && Animate && oldCenter != center)
            {
                var slide = new TranslateTransform();
                agent.root.RenderTransform = slide;
                Ease(slide,TranslateTransform.XProperty,
                    Math.Clamp(oldCenter-center,-cell*.30,cell*.30),0,340);
            }
            agent.Refresh();
        }
    }

    void Appear()
    {
        if (!Animate) return;
        var grow = new ScaleTransform();
        root.RenderTransformOrigin = new(.5,0);
        root.RenderTransform = grow;
        Ease(grow,ScaleTransform.ScaleXProperty,.5,1,360);
        Ease(grow,ScaleTransform.ScaleYProperty,.5,1,360);
        root.BeginAnimation(OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(180)));
    }

    readonly System.Windows.Shapes.Path pointer = Desktop.Arrow();
    readonly TranslateTransform travel = new();
    readonly TranslateTransform drift = new();
    readonly double tempo = .55 + Random.Shared.NextDouble()*.35;
    bool moving;

    Grid AgentSurface()
    {
        var layer = new Canvas { IsHitTestVisible=false };
        layer.Children.Add(pointer);
        pointer.Visibility = Visibility.Collapsed;
        pointer.RenderTransform = new TransformGroup
        {
            Children = { new ScaleTransform(.8,.8),travel,drift }
        };
        root.SizeChanged += (_,_) => UpdatePointer();
        answer.SizeChanged += (_,_) => UpdatePointer();
        desktop.FlightChanged = UpdatePointer;
        desktop.Origin = () => new Point(Left+Width/2+40,Top+39);
        return new Grid { Children = {root,layer} };
    }

    void UpdatePointer()
    {
        bool working = worker.Busy || mic != null;
        bool result = answer.IsVisible && answer.Words.Length != 0;
        bool visible = agents.Count>1 && !desktop.Guiding && !expanded &&
            (working || result || worker.Prompt.Length>0);
        bool arriving = pointer.Visibility != Visibility.Visible;
        pointer.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible)
        {
            double x = Width/2+40, y = 39;
            if (result && !worker.Busy)
            {
                x = Math.Min(Width-32,Width/2+answer.ActualWidth/2+3);
                y = answer.TranslatePoint(new Point(0,answer.ActualHeight*.55),root).Y;
            }
            Ease(travel,TranslateTransform.XProperty,arriving ? Width/2 : travel.X,x,330);
            Ease(travel,TranslateTransform.YProperty,arriving ? 30 : travel.Y,y,330);
        }
        bool animate = visible && working && Animate;
        if (animate == moving) return;
        moving = animate;
        DoubleAnimation? Sway(double distance,double seconds) => !moving ? null :
            new DoubleAnimation(0,distance,TimeSpan.FromSeconds(seconds))
            {
                AutoReverse=true, RepeatBehavior=RepeatBehavior.Forever,
                EasingFunction=new SineEase { EasingMode=EasingMode.EaseInOut }
            };
        drift.BeginAnimation(TranslateTransform.XProperty,Sway(18,tempo));
        drift.BeginAnimation(TranslateTransform.YProperty,Sway(-16,tempo*1.43));
    }

    void SetExpanded(bool open)
    {
        if (expanded == open) return;
        expanded = open;
        AutomationProperties.SetName(launcher,open ? "Collapse Airglide composer" : "Open Airglide composer");
        composer.IsEnabled = open;
        composer.Visibility = Visibility.Visible;
        composer.UpdateLayout();
        double width = composer.ActualWidth, height = composer.ActualHeight;
        double scale = open ? .52 : 1;
        double x = open ? 29-width/2 : 0;
        double opacity = open ? 1 : 0;
        if (open) draft.Focus();
        else if (IsKeyboardFocusWithin) launcher.Focus();
        UpdatePointer();
        if (!Animate || !IsVisible || width == 0)
        {
            composer.Visibility = open ? Visibility.Visible : Visibility.Hidden;
            composer.Opacity = opacity;
            logoScale.ScaleX = logoScale.ScaleY = scale;
            logoSlide.X = x;
            return;
        }

        // Reveal the field at its real size so the text never stretches.
        var duration = TimeSpan.FromMilliseconds(open ? 300 : 230);
        var ease = new CubicEase { EasingMode=EasingMode.EaseInOut };
        DoubleAnimation Tween(double to) => new(to,duration) { EasingFunction=ease };
        logoScale.BeginAnimation(ScaleTransform.ScaleXProperty,Tween(scale));
        logoScale.BeginAnimation(ScaleTransform.ScaleYProperty,Tween(scale));
        logoSlide.BeginAnimation(TranslateTransform.XProperty,Tween(x));
        composer.BeginAnimation(OpacityProperty,Tween(opacity));
        var full = new Rect(0,0,width,height);
        var folded = new Rect((width-height)/2,0,height,height);
        var clip = new RectangleGeometry((composer.Clip as RectangleGeometry)?.Rect ?? (open ? folded : full),22,22);
        composer.Clip = clip;
        var reveal = new RectAnimation(open ? full : folded,duration) { EasingFunction=ease };
        reveal.Completed += (_,_) =>
        {
            if (composer.Clip != clip) return;
            if (!open) composer.Visibility = Visibility.Hidden;
            composer.Clip = null;
        };
        clip.BeginAnimation(RectangleGeometry.RectProperty,reveal);
    }

    void Refresh()
    {
        speak.Content = prefs.Voice.Enabled ? "\uE767" : "\uE74F";
        logo.Busy = mic != null || worker.Busy;
        string state = notice.Length > 0 ? notice : worker.Status;
        if (state == "" && mic != null) state = voice.Playing ? "Speaking" : "Listening";
        if (agents.Count > 1 && worker.Prompt.Length > 0)
        {
            string prompt = worker.Prompt.Length > 32 ? worker.Prompt[..32]+"…" : worker.Prompt;
            state = state.Length == 0 ? prompt : state+"  ·  "+prompt;
        }
        badge.Text = state;
        badge.MaxWidth = Math.Max(80,Width-140);
        badge.TextWrapping = TextWrapping.Wrap;
        stop.Content = logo.Busy ? "\uE71A" : "\uE711";
        stop.ToolTip = logo.Busy ? "Stop this task" : this == primary ? "Dismiss reply" : "Close this Airglide";
        AutomationProperties.SetName(stop,(string)stop.ToolTip);
        status.Visibility = state.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        UpdatePointer();
    }
}
