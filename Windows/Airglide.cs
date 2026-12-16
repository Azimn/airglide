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
sealed partial class Bar : Window, IDisposable, ISessionView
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
    readonly Session.Assistant assistant;
    readonly Preferences prefs;
    readonly Voice voice;
    readonly Studio studio;
    readonly Desktop desktop;
    readonly BarDesktop work;
    readonly Bar primary;
    readonly List<Bar> agents;
    Worker worker => ((BarWorker)assistant.Worker).State;
    Profile? profile => assistant.Profile;
    CancellationTokenSource? mic => assistant.Mic;
    string notice { get => assistant.Notice; set => assistant.Notice = value; }
    Settings? settings;
    nint handle;
    bool registered;
    public Session Session => session;

    public Bar(Preferences prefs, Profile? launch = null) :
        this(new Session(prefs,new BarSpeech(new Voice()),launch),null,null) { }

    Bar(Session session, Bar? source, Session.Assistant? forked)
    {
        this.session = session;
        prefs = session.Models;
        primary = source?.primary ?? this;
        agents = source?.agents ?? new();
        voice = ((BarSpeech)session.Speech).Voice;
        studio = source?.studio ?? new();
        desktop = source?.desktop.Fork() ?? new();
        work = new(desktop,studio);
        assistant = forked ?? session.Attach(this);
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
                session.Remove(assistant);
                if (!session.Resetting) primary.ArrangeAgents();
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
            if (settings.ModelChanged)
            {
                session.ApplyModels();
                if (IsVisible) ArrangeAgents();
            }
            settings = null;
            foreach (var agent in agents) agent.Refresh();
        };
        settings.Show();
    }

    void Switch(Profile p)
    {
        try
        {
            session.SwitchModel(assistant,p);
            if (!IsVisible) Open();
            Refresh();
        }
        catch (Exception e) { MessageBox.Show(e.Message); }
    }

    void ToggleVoice() => session.ToggleOutput(assistant);
    void Listen() => session.ToggleMic(assistant);
    void StopSelected() => session.StopSelected(assistant);
    void Reset() => session.Reset(assistant);

    void ResetSession()
    {
        session.Stop();
        if (IsVisible) ArrangeAgents();
    }

    public static (bool parallel,string text) Assignment(string request) => Session.Assignment(request);

    public void Submit(string input, bool spoken = false) => session.Submit(assistant,input,spoken);

    ISessionDesktop ISessionView.Desktop => work;
    ISessionWorker ISessionView.NewWorker() => new BarWorker(new Worker());
    ISessionView ISessionView.Spawn(Session.Assistant forked)
    {
        var clone = new Bar(session,this,forked);
        primary.ArrangeAgents();
        clone.Show();
        clone.Appear();
        return clone;
    }
    void ISessionView.ClearDraft() => draft.Clear();
    void ISessionView.Fold() => SetExpanded(false);
    void ISessionView.Write(string words, ReplyStyle? style) => answer.Write(words,style);
    void ISessionView.Level(double level) => logo.Level = level;
    void ISessionView.Refresh() => Refresh();
    void ISessionView.OpenVoice() => Configure(true);

    public void Dispose()
    {
        if (this != primary) { Close(); return; }
        ResetSession();
        if (registered) UnregisterHotKey(handle,1);
        tray?.Dispose();
        studio.Dispose();
    }
}
