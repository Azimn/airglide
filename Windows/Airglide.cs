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

// One bar window draws one assistant. The session behind it owns the requests,
// the team, the models and the microphone.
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
    readonly Session session;
    // The worker this bar draws. The first bar follows the first assistant of the session.
    Airglide.Worker assistant;
    readonly Shown worker;
    readonly Preferences prefs;
    readonly Voice voice;
    readonly Studio studio;
    readonly Desktop desktop;
    readonly Bar primary;
    readonly List<Bar> agents;
    readonly Border review, usage;
    Profile? profile => session.Settings;
    // Set while this bar is the one listening. The visuals only ask whether it is there.
    static readonly CancellationTokenSource hearing = new();
    CancellationTokenSource? shownMic;
    CancellationTokenSource? mic
    {
        get => shownMic ?? (session.Listening && session.Current == assistant ? hearing : null);
        set => shownMic = value;
    }
    string notice
    {
        get => session.Current == assistant ? session.Status : "";
        set => session.Status = value;
    }
    Reply? shownReply;
    Flight? shownFlight;
    bool syncing, released;
    Settings? settings;
    RulesView? rules;
    nint handle;
    bool registered;
    public Session Session => session;

    public Bar(Preferences prefs, Profile? launch = null) : this(null,null,prefs,launch) { }

    Bar(Bar? source, Airglide.Worker? forked, Preferences prefs, Profile? launch = null)
    {
        this.prefs = prefs;
        primary = source?.primary ?? this;
        agents = source?.agents ?? new();
        voice = source?.voice ?? new();
        studio = source?.studio ?? new();
        desktop = source?.desktop.Fork() ?? new();
        if (source != null) session = source.session;
        else
        {
            var sounds = new SoundMonitor();
            session = new Session(new Host(this),new Speech(sounds),prefs,sounds: sounds,
                inputLane: Desktop.Lane,takeover: Desktop.Takeover) { LaunchSettings = launch };
        }
        assistant = forked ?? session.Current;
        worker = new(this);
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
        draft.TextChanged += (_,_) =>
        {
            hint.Visibility = draft.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
            if (!syncing) assistant.Draft = draft.Text;
        };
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
        launcher.Click += (_,_) =>
        {
            if (expanded) { session.Fold(); return; }
            session.Select(assistant);
            session.Expand();
            SetExpanded(true);
        };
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
        // Every bar can show the one open review. Only the bar of the worker that asked does.
        review = new Border { Child = new ReviewPanel(session.ReviewGate), Visibility = Visibility.Collapsed };
        root.Children.Add(review);
        usage = Pill(Row(
            Btn("Continue",() => session.ResumeUsage(assistant,UsageRecoveryAction.ContinueWork)),
            Btn("Continue with voice",() => session.ResumeUsage(assistant,UsageRecoveryAction.ResumeVoice))));
        usage.Margin = new(0,4,0,0);
        usage.Visibility = Visibility.Collapsed;
        root.Children.Add(usage);
        root.Children.Add(desktop.Approval);
        PreviewKeyDown += (_,e) =>
        {
            if (e.Key == Key.Enter && draft.IsKeyboardFocused) Submit(draft.Text);
            else if (e.Key == Key.D && Keyboard.Modifiers == ModifierKeys.Control) Listen();
            else if (e.Key == Key.Escape)
            {
                if (expanded) session.Fold();
                else if (worker.Busy || mic != null) StopSelected();
                else if (this != primary) Close();
                else if (answer.Words.Length > 0 || badge.Text.Length > 0) StopSelected();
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
        assistant.Changed += Redraw;
        if (source != null)
        {
            Closed += (_,_) =>
            {
                agents.Remove(this);
                assistant.Changed -= Redraw;
                desktop.Clear();
                if (released) return;
                if (session.Workers.Contains(assistant)) session.Remove(assistant);
                primary.ArrangeAgents();
            };
            return;
        }
        WatchApps();
        session.Display = SystemDisplays.Display(Forms.Screen.PrimaryScreen!);
        session.UpdatePanels = LayoutPanels;
        session.ReleaseBar = () => { foreach (var agent in agents.ToArray()) agent.SetExpanded(false); };
        session.FocusBar = () => agents.Find(agent => agent.assistant == session.Current)?.SetExpanded(true);
        session.OpenSettings = () => Configure();
        session.OpenVoice = () => Configure(true);
        session.OpenRules = ShowRules;
        coaching = new CoachingOverlayView(session.Annotations,() => desktop.Screen,
            id => session.Annotations.Dismiss(id));
        session.Changed += () =>
        {
            // The older settings window and the speaker button read the voice from the preferences.
            if (settings == null) prefs.Voice = session.Output;
            foreach (var agent in agents.ToArray()) agent.Redraw();
        };
        session.Meter.Changed += () =>
        {
            foreach (var agent in agents) agent.logo.Level = agent.mic != null ? session.Meter.Level : 0;
        };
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
            items.Add("Stop All",null,(_,_)=>ResetSession());
            items.Add("Rules…",null,(_,_)=>ShowRules());
            items.Add("Preview",null,(_,_)=>{ Open(); Submit("/demo"); });
            items.Add("Quit",null,(_,_)=>{ tray.Visible = false; Application.Current.Shutdown(); });
        };
        voice.Failure = msg => notice = msg;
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
        if (this == primary) session.Display = SystemDisplays.Display(Forms.Screen.FromRectangle(desktop.Screen));
        ArrangeAgents();
        Show();
        Refresh();
        Activate();
        if (expand)
        {
            session.Select(assistant);
            session.Expand();
            SetExpanded(true);
            draft.Focus();
        }
        else launcher.Focus();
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
            session.SetOutput(prefs.Voice);
            if (settings.ModelChanged)
            {
                session.ApplyModels();
                if (IsVisible) ArrangeAgents();
            }
            settings = null;
            foreach (var agent in agents.ToArray()) agent.Refresh();
        };
        settings.Show();
    }

    void ShowRules()
    {
        if (rules != null) { rules.Activate(); return; }
        rules = new RulesView(session.RuleStore,saveRule: session.SaveRule,removeRule: session.RemoveRule);
        rules.Closed += (_,_) => rules = null;
        rules.Show();
        rules.Activate();
    }

    void Switch(Profile p)
    {
        session.SwitchModel(p == Profile.Offline ? null : p);
        if (!primary.IsVisible) primary.Open();
        Refresh();
    }

    void ToggleVoice() => session.ToggleOutput();

    void Listen()
    {
        session.Select(assistant);
        session.ToggleMic();
    }

    // Stops this bar's task. When it is idle, stops listening, and when it is not
    // listening either, dismisses its reply or closes its bar.
    void StopSelected()
    {
        if (assistant.Running) session.CancelTask(assistant);
        else if (mic != null) session.StopVoice();
        else if (this != primary) Close();
        else
        {
            session.DismissReply(assistant);
            assistant.Error = null;
            assistant.Progress = "";
            session.Status = "";
            desktop.Clear();
        }
    }

    void Reset()
    {
        if (this == primary) session.Stop();
        else Close();
    }

    void ResetSession()
    {
        session.Stop();
        if (IsVisible) ArrangeAgents();
    }

    public static (bool parallel,string text) Assignment(string request)
    {
        var assignment = new Assignment(request);
        return (assignment.Parallel,assignment.Prompt);
    }

    public void Submit(string input, bool spoken = false)
    {
        session.Select(assistant);
        session.Submit(input,spoken);
    }

    // Keeps one bar per assistant: the first bar follows the first assistant and every
    // other assistant gets a bar of its own for as long as it lives.
    void LayoutPanels()
    {
        var live = session.Assistants;
        bool changed = false;
        foreach (var clone in agents.Skip(1).ToArray())
        {
            if (live.Skip(1).Contains(clone.assistant)) continue;
            clone.released = true;
            clone.Close();
            changed = true;
        }
        if (assistant != live[0]) Bind(live[0]);
        var added = new List<Bar>();
        foreach (var next in live.Skip(1))
            if (!agents.Exists(agent => agent.assistant == next))
                added.Add(new Bar(agents.Find(agent => agent.assistant == session.Selected) ?? this,next,prefs));
        if (added.Count == 0 && !changed) return;
        ArrangeAgents();
        foreach (var clone in added)
        {
            clone.Show();
            clone.Appear();
        }
    }

    void Bind(Airglide.Worker next)
    {
        assistant.Changed -= Redraw;
        assistant = next;
        assistant.Changed += Redraw;
        Redraw();
    }

    // Draws whatever changed in this bar's worker or in the session.
    void Redraw()
    {
        if (!ReferenceEquals(shownReply,assistant.Result))
        {
            shownReply = assistant.Result;
            answer.Write(shownReply?.Text ?? "",shownReply?.Style);
        }
        if (!ReferenceEquals(shownFlight,assistant.Flight))
        {
            shownFlight = assistant.Flight;
            if (shownFlight == null) desktop.Clear();
            else desktop.Show(Guide(shownFlight));
        }
        if (draft.Text != assistant.Draft)
        {
            syncing = true;
            draft.Text = assistant.Draft;
            syncing = false;
        }
        bool asking = session.PendingWorker == assistant && session.Pending != null;
        review.Visibility = asking ? Visibility.Visible : Visibility.Collapsed;
        usage.Visibility = assistant.Status == WorkerStatus.Paused && assistant.UsageResume != null
            ? Visibility.Visible : Visibility.Collapsed;
        Refresh();
    }

    // A worker's pointer in the fractions of the display the overlay draws with.
    Step Guide(Flight flight)
    {
        double width = Math.Max(1,desktop.Screen.Width), height = Math.Max(1,desktop.Screen.Height);
        double x = Math.Clamp(flight.Target.X/width,0,1), y = Math.Clamp(flight.Target.Y/height,0,1);
        if (flight.Highlight is { } area)
            return new("highlight",flight.Callout ?? "",x,y,Math.Min(1-x,area.Width/width),Math.Min(1-y,area.Height/height));
        return new("point",flight.Callout ?? "",x,y);
    }

    public void Dispose()
    {
        if (this != primary) { Close(); return; }
        ResetSession();
        UnwatchApps();
        rules?.Close();
        if (registered) UnregisterHotKey(handle,1);
        tray?.Dispose();
        coaching?.Dispose();
        studio.Dispose();
    }
    CoachingOverlayView? coaching;
}
