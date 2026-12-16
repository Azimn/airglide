using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Input;

namespace Airglide;

class Program
{
    static readonly string[] Args = Environment.GetCommandLineArgs();
    public static string? Option(string key)
    {
        int i = Array.IndexOf(Args,key);
        return i >= 0 && i+1 < Args.Length ? Args[i+1] : null;
    }

    [STAThread]
    public static int Main()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
#if DEBUG
        if (Option("--test") is string report) return Checks.Run(app,report);
#endif
        using var instance = new Mutex(true,"Local\\Airglide.Desktop",out bool first);
        if (!first) { MessageBox.Show("Airglide is running. Press Ctrl+Alt+G to toggle it."); return 0; }
        try
        {
            var bar = new Bar(Preferences.Load(),Args.Contains("--local") ? Profile.Local : null);
            app.Exit += (_,_) => bar.Dispose();
            bar.Open(expand:false);
            if (Args.Contains("--demo")) bar.Submit("/demo");
            return app.Run();
        }
        catch (Exception e) { MessageBox.Show(e.Message,"Airglide"); return 1; }
    }
}

class Worker
{
    public string Prompt = "", Status = "";
    public List<string> History = new();
    public Tools Tools = new();
    public SideDesk? Side;
    public CancellationTokenSource? Job;
    public string Reply = "";
    public ReplyStyle Style = new();
    public bool Busy => Job != null;
    public Worker Fork() => new() { History = new(History), Tools = Tools.Fork(), Reply = Reply, Style = Style };
}

sealed partial class Bar : Window, IDisposable
{
    [DllImport("user32.dll")] static extern bool RegisterHotKey(nint h, int id, uint mod, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(nint h, int id);
    readonly Forms.NotifyIcon? tray;
    readonly TextBox draft = new() { FontSize = 17, Width = 320, Padding = new(6), MaxLength = 3000,
        Background = Brushes.Transparent, BorderThickness = new(0), VerticalContentAlignment = VerticalAlignment.Center };
    readonly TextBlock hint = new() { Text = "Ask Airglide", Foreground = Ink("#67717E"), FontSize = 17,
        Margin = new(8,0,0,0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
    readonly Mark logo = new(76,outlined:true);
    readonly Button launcher = new()
    {
        Template = new ControlTemplate(typeof(Button))
        {
            VisualTree = new FrameworkElementFactory(typeof(ContentPresenter))
        },
        Cursor = Cursors.Hand, FocusVisualStyle = null, RenderTransformOrigin = new(.5,.5),
        HorizontalAlignment = HorizontalAlignment.Center
    };
    readonly ScaleTransform logoScale = new();
    readonly TranslateTransform logoSlide = new();
    bool expanded;
    readonly Bubble answer = new();
    readonly StackPanel root = new();
    readonly Button stop;
    readonly TextBlock badge = new() { FontWeight = FontWeights.SemiBold, FontSize = 14,
        Margin = new(7,0,6,0), VerticalAlignment = VerticalAlignment.Center };
    readonly Border composer, status;
    readonly Button speak;
    readonly Preferences prefs;
    readonly Voice voice;
    readonly Studio studio;
    readonly Desktop desktop;
    readonly Bar primary;
    readonly List<Bar> agents;
    Worker worker;
    Profile? profile;
    CancellationTokenSource? mic;
    string notice = "";
    Settings? settings;
    nint handle;
    bool registered;
    public Bar(Preferences prefs, Profile? launch = null, Bar? source = null)
    {
        this.prefs = prefs;
        primary = source?.primary ?? this;
        agents = source?.agents ?? new();
        voice = source?.voice ?? new();
        studio = source?.studio ?? new();
        desktop = source?.desktop.Fork() ?? new();
        worker = source?.worker.Fork() ?? new();
        profile = source == null ? launch ?? prefs.Active : source.profile;
        ShowActivated = source == null;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        Title = "Airglide";
        SizeToContent = SizeToContent.Height;
        FontFamily = new("Segoe UI");
        Content = new ScrollViewer { Content = AgentSurface(), VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var field = new Grid();
        field.Children.Add(draft);
        field.Children.Add(hint);
        AutomationProperties.SetName(draft,"Ask Airglide");
        draft.TextChanged += (_,_) => hint.Visibility = draft.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        speak = Glyph("\uE767",ToggleVoice,"Toggle spoken replies");
        var models = Glyph("\uE8A9",Menu,"Switch models and settings");
        composer = Pill(Row(new Border { Width=32 },field,Glyph("\uE720",Listen,"Listen · Ctrl+D"),speak,models,
            Glyph("\uE898",() => Submit(draft.Text),"Send")),"#EEFAFCFF",12);
        composer.VerticalAlignment = VerticalAlignment.Center;
        composer.Visibility = Visibility.Hidden;
        composer.Opacity = 0;
        // A near-transparent hit surface covers the space between the two strokes
        // on a layered Windows desktop, including the exact center of the mark.
        launcher.Content = new Border { Child=logo, Background=Ink("#01000000") };
        launcher.IsKeyboardFocusedChanged += (_,_) => logo.ShowFocus(launcher.IsKeyboardFocused);
        launcher.RenderTransform = new TransformGroup { Children = { logoScale, logoSlide } };
        launcher.Click += (_,_) => SetExpanded(!expanded);
        AutomationProperties.SetName(launcher,"Open Airglide composer");
        if (source == null) AutomationProperties.SetAcceleratorKey(launcher,"Ctrl+Alt+G");
        var header = new Grid();
        header.Children.Add(composer);
        header.Children.Add(launcher);
        stop = Glyph("\uE71A",StopSelected,"Stop");
        status = Pill(Row(badge,stop));
        status.Padding = new(7,0,4,0);
        status.Margin = new(0,4,0,0);
        root.Children.Add(header);
        root.Children.Add(status);
        root.Children.Add(answer);
        root.Children.Add(desktop.Approval);
        PreviewKeyDown += (_,e) =>
        {
            if (e.Key == Key.Enter && draft.IsKeyboardFocused) Submit(draft.Text);
            else if (e.Key == Key.D && Keyboard.Modifiers == ModifierKeys.Control) Listen();
            else if (e.Key == Key.Escape)
            {
                if (expanded) SetExpanded(false);
                else if (worker.Busy || mic != null) StopSelected();
                else if (this != primary) Close();
                else if (answer.Words.Length > 0 || badge.Text.Length > 0)
                {
                    answer.Write("");
                    desktop.Clear();
                    StopSelected();
                }
                else if (agents.Count==1) Toggle();
            }
            else return;
            e.Handled = true;
        };
        SourceInitialized += (_,_) =>
        {
            handle = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(handle).AddHook(Hook);
            if (tray != null)
            {
                registered = RegisterHotKey(handle,1,0x4003,0x47);
                if (!registered) tray.Text = "Airglide · Ctrl+Alt+G in use. Double-click to toggle.";
            }
            Desktop.Exclude(handle);
        };
        agents.Add(this);
        if (source != null)
        {
            Closed += (_,_) =>
            {
                agents.Remove(this);
                Reset();
                if (!primary.resetting) primary.ArrangeAgents();
            };
            return;
        }
        tray = new Forms.NotifyIcon { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!),
            Text = "Airglide · Ctrl+Alt+G", Visible = true };
        Closing += (_,e) => { if (tray?.Visible == true) { e.Cancel = true; HideSession(); } };
        tray.DoubleClick += (_,_) => Toggle();
        tray.ContextMenuStrip = new Forms.ContextMenuStrip();
        tray.ContextMenuStrip.Opening += (_,_) =>
        {
            var items = tray.ContextMenuStrip.Items;
            items.Clear();
            items.Add("Show / Hide    Ctrl+Alt+G",null,(_,_)=>Toggle());
            items.Add("Models and voice…",null,(_,_)=>Configure());
            foreach (var p in prefs.Profiles.Prepend(Profile.Offline))
                items.Add((p == profile || profile == null && p == Profile.Offline ? "✓  " : "    ")+p.Title,null,(_,_)=>Switch(p));
            items.Add("Preview",null,(_,_)=>{ Open(); Submit("/demo"); });
            items.Add("Quit",null,(_,_)=>{ tray.Visible = false; Application.Current.Shutdown(); });
        };
        voice.Failure = msg => { notice = msg; Refresh(); };
    }

    nint Hook(nint hwnd, int msg, nint wParam,nint lParam, ref bool handled)
    {
        // WM_MOUSEACTIVATE arrives before Windows clears the other app's keyboard focus.
        if (msg == 0x21) desktop.Remember();
        if (msg == 6 && (wParam & 65535) != 0) desktop.Remember(lParam);
        if (msg == 0x312 && wParam == 1) { Toggle(); handled = true; }
        return 0;
    }
    void Toggle() { if (IsVisible) HideSession(); else Open(); }
    void HideSession()
    {
        SetExpanded(false);
        ResetSession();
        Hide();
    }
    public void Open(bool expand = true)
    {
        desktop.Remember();
        if (!IsVisible) desktop.Screen = Forms.Screen.FromPoint(Forms.Cursor.Position).Bounds;
        ArrangeAgents();
        Show();
        Refresh();
        Activate();
        if (expand) { SetExpanded(true); draft.Focus(); }
        else launcher.Focus();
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

    void Menu()
    {
        var menu = new ContextMenu();
        foreach (var p in prefs.Profiles.Prepend(Profile.Offline))
        {
            var item = new MenuItem { Header = p.Title, IsChecked = profile == p || profile == null && p == Profile.Offline };
            item.Click += (_,_)=>Switch(p);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var edit = new MenuItem { Header = "Manage models and voice…" };
        edit.Click += (_,_)=>Configure();
        menu.Items.Add(edit);
        menu.IsOpen = true;
    }

    void Configure(bool audio = false)
    {
        if (primary != this) { primary.Configure(audio); return; }
        if (settings != null) { settings.Activate(); return; }
        settings = new Settings(prefs,voice,audio);
        settings.Closed += (_,_) =>
        {
            if (settings.ModelChanged) { ResetSession(); profile = prefs.Active; }
            settings = null;
            foreach (var agent in agents) agent.Refresh();
        };
        settings.Show();
    }

    void Switch(Profile p)
    {
        try
        {
            if (this == primary) prefs.Select(p);
            Reset();
            profile = p == Profile.Offline ? null : p;
            if (!IsVisible) Open();
            Refresh();
        }
        catch (Exception e) { MessageBox.Show(e.Message); }
    }

    void ToggleVoice()
    {
        if (Vault.Read(Voice.Account).Length == 0) { Configure(true); return; }
        try
        {
            prefs.Voice.Enabled = !prefs.Voice.Enabled;
            if (!prefs.Voice.Enabled) voice.Stop();
            prefs.Save();
        }
        catch (Exception e) { notice=e.Message; }
        foreach (var agent in agents) agent.Refresh();
    }

    async void Listen()
    {
        if (mic != null) { StopMic(); return; }
        foreach (var agent in agents)
            if (agent.mic != null) agent.StopMic();
        voice.Stop();
        var run = mic = new();
        notice = "";
        SetExpanded(false);
        Refresh();
        try
        {
            await Speech.Listen(Program.Option("--voice-file"), () => voice.Playing,
                level => logo.Level = level, words => Submit(words,true),run.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (mic == run) notice = e.Message; }
        finally { if (mic == run) StopMic(); }
    }
    void StopMic() { mic?.Cancel(); mic = null; logo.Level = 0; Refresh(); }

    void StopSelected()
    {
        if (worker.Busy)
        {
            worker.Job!.Cancel();
            worker.Job = null;
            worker.Status = "Stopped";
            desktop.Clear();
        }
        else if (mic != null) StopMic();
        else if (this != primary) { Close(); return; }
        else
        {
            notice = worker.Status = worker.Reply = worker.Prompt = "";
            StopReply();
            answer.Write("");
            desktop.Clear();
        }
        Refresh();
    }

    void Reset()
    {
        StopReply();
        worker.Job?.Cancel();
        worker.Side?.Close();
        worker = new();
        notice = draft.Text = "";
        desktop.Clear();
        answer.Write("");
        StopMic();
    }

    bool resetting;
    void ResetSession()
    {
        resetting = true;
        try
        {
            foreach (var clone in agents.Skip(1).ToArray()) clone.Close();
            voice.Stop();
            Reset();
        }
        finally { resetting = false; }
        if (IsVisible) ArrangeAgents();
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

    public static (bool parallel,string text) Assignment(string request)
    {
        var clean = Regex.Replace(request, @"(?i)^(?:(?:hey|okay|ok|and)[,.\s]+)*(?:while (?:you(?:['’]re| are) (?:doing|working on)|you do|you work on) (?:that|this)|in parallel|meanwhile|also|at the same time|another task|new task|/parallel)\b[,.\s:–—-]*(?:(?:can|could|would) (?:you|u) (?:also )?)?", "");
        return clean.Length != 0 && clean != request ? (true,Regex.Replace(clean,@"(?i)[, ]+too[?!.]*$","")) : (false,request);
    }

    public void Submit(string input, bool spoken = false)
    {
        var (parallel,prompt) = Assignment(input.Trim());
        if (prompt.Length == 0) return;
        if (!spoken)
        {
            draft.Clear();
            SetExpanded(false);
        }
        notice = "";
        string words = Regex.Replace(prompt.ToLowerInvariant(),@"[,!?]","").Trim(' ','.');
        if (spoken && words is "stop" or "stop listening" or "disconnect") { StopMic(); return; }
        if (parallel || worker.Busy)
        {
            var clone = new Bar(prefs,source:this);
            primary.ArrangeAgents();
            clone.Show();
            clone.Appear();
            clone.RunPrompt(prompt,words,spoken,parallel);
            return;
        }
        if (worker is { Reply.Length: >0 } current)
        {
            if (Regex.IsMatch(words,@"^(?:(?:okay|ok|nice|um|please)[. ]+)*(get rid of that|dismiss( it| that)?|clear( it| that)?|remove (it|that))$"))
            {
                current.Reply = "";
                answer.Write("");
                StopReply();
                desktop.Clear();
                Refresh();
                return;
            }
            if (ReplyStyle.Edit(words) is ReplyStyle edit)
            {
                current.Style = current.Style.Apply(edit);
                answer.Write(current.Reply,current.Style);
                Refresh();
                return;
            }
        }

        RunPrompt(prompt,words,spoken,parallel);
    }

    CancellationTokenSource? narration;
    void StopReply()
    {
        narration?.Cancel();
        narration = null;
    }

    async void RunPrompt(string prompt,string words,bool spoken,bool parallel)
    {
        StopReply();
        desktop.Clear();
        var w = worker;
        string lastReply = w.Reply;
        string context = w.Reply + " " + Provider.Json(w.Style);
        var run = w.Job = new();
        var token = run.Token;
        w.Prompt = prompt;
        w.Reply = "";
        w.Status = "Working";
        answer.Write("");
        Refresh();
        try
        {
            Result result;
            var edit = Edit.Parse(words);
            if (SideDesk.Request(prompt) is string sidePrompt)
            {
                var other = desktop.Other();
                desktop.ReleaseBar();
                w.Side ??= new SideDesk(other);
                w.Status = "Working on other screen";
                Refresh();
                result = await w.Tools.OnSide(sidePrompt,lastReply,profile,w.Side,desktop,token);
            }
            else if (words is "can you hear me" or "hey airglide can you hear me" || parallel && words=="hear me")
                result = new(spoken ? "Yes, I can hear you" : "I can read your message");
            else if (words == "/demo")
            {
                await Task.Delay(550,token);
                desktop.Show(new("highlight","Start menu",.005,.948,.052,.05));
                await Task.Delay(3200,token);
                result = new("Ready when you are");
            }
            else if ((profile == null || profile.Kind == Profile.Tools) && Desktop.App(prompt) is string app)
                result = await desktop.OpenApp(app,token);
            else if (Desktop.NamedRequest.Parse(prompt) is { } named)
                result = await desktop.Named(profile,named,prompt,token);
            else if (edit != null)
            {
                w.Status = edit.Name == "export" ? "Exporting movie" : "Editing";
                Refresh();
                result = new(await studio.Run(edit,token));
            }
            else if (Tools.Direct(prompt) is Step direct)
                result = await w.Tools.Perform(direct,desktop,token);
            else if (profile == null)
                result = new("Choose a model, or try “calculate 84 × 36”.");
            else
            {
                string history = string.Join("\n",w.History.TakeLast(3));
                result = await desktop.Run(profile, w.Tools, prompt, history, context, token);
            }
            token.ThrowIfCancellationRequested();
            w.Reply = result.Message;
            w.Style = new ReplyStyle().Apply(result.Style ?? new());
            w.Status = "";
            w.History.Add(prompt+"\n"+w.Reply);
            if (w.History.Count > 3) w.History.RemoveAt(0);
            answer.Write(w.Reply,w.Style);
            if (prefs.Voice.Enabled && w.Reply != "")
            {
                narration = new();
                voice.Queue(w.Reply,prefs.Voice,cancel:narration.Token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e) { if (!token.IsCancellationRequested) w.Status = e.Message; }
        finally
        {
            if (worker == w && w.Job == run) { w.Job = null; Refresh(); }
            run.Dispose();
        }
    }

    public void Dispose()
    {
        if (this != primary) { Close(); return; }
        ResetSession();
        if (registered) UnregisterHotKey(handle,1);
        tray?.Dispose();
        studio.Dispose();
    }
}

record Result(string Message, ReplyStyle? Style = null);
