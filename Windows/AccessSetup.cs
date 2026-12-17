using System.Windows.Automation;
using System.Windows.Interop;

namespace Airglide;

// The first-run window: what works now, what Windows allows, and a model as an option. Later launches
// show it again only for a microphone Windows keeps switched off, and then only that row.
sealed partial class AccessSetup : Window
{
    readonly Action close;
    readonly Action addModel;
    readonly Func<string?> model;
    readonly UserDefaults defaults;
    readonly PermissionsCoordinator coordinator;
    readonly StackPanel body = new();
    readonly bool firstRun, atLaunch;
    bool finished;
    (PermissionSnapshot snapshot,string status,string? model,bool installing)? drawn;

    public PermissionsCoordinator Coordinator => coordinator;
    /// Only the microphone row: a later launch, or the microphone button pressed while Windows keeps it off.
    public bool Compact { get; }
    /// Whether the window was closed with Start or Close rather than its title bar.
    public bool Started { get; private set; }

    public AccessSetup(Action close, PermissionsCoordinator? coordinator = null, UserDefaults? defaults = null,
        Action? addModel = null, Func<string?>? model = null, bool compact = false, bool atLaunch = false)
    {
        this.close = close;
        this.addModel = addModel ?? (() => { });
        this.model = model ?? (() => null);
        this.defaults = defaults ?? UserDefaults.Standard;
        this.coordinator = coordinator ?? new PermissionsCoordinator(defaults: this.defaults);
        firstRun = NeedsSetup(this.defaults);
        Compact = compact;
        this.atLaunch = atLaunch;
        Title = compact ? "Airglide microphone" : FirstRun.Title;
        Width = compact ? 520 : 640;
        SizeToContent = SizeToContent.Height;
        MaxHeight = Math.Max(420,SystemParameters.WorkArea.Height-40);
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Brushes.White;
        FontFamily = new("Segoe UI");
        FontSize = 14;
        Content = new ScrollViewer { Content = body, Padding = new(24,20,24,18), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        SourceInitialized += (_,_) => Desktop.Exclude(new WindowInteropHelper(this).Handle);
        // Coming back from Settings or from an installer is the moment to look again.
        Activated += (_,_) => this.coordinator.Refresh();
        Action refreshed = () => this.coordinator.Refresh();
        LivePermissionClient.Updated += refreshed;
        Closed += (_,_) => LivePermissionClient.Updated -= refreshed;
        this.coordinator.Changed += Render;
        Closed += (_,_) =>
        {
            this.coordinator.Changed -= Render;
            // Seen is enough: closing it however counts, so it does not come back on the next launch.
            if (!finished) this.defaults.Set(true,CompletedKey);
        };
        Render();
    }

    static AccessSetup? presented;

    /// Opens the window the way the app does at first launch and from the tray. A model is only ever offered.
    public static AccessSetup Present(Preferences models, Action configure, UserDefaults? defaults = null,
        PermissionsCoordinator? coordinator = null, bool compact = false, bool atLaunch = false)
    {
        if (presented != null && (compact || !presented.Compact)) { presented.Activate(); return presented; }
        // The whole window replaces the microphone note.
        presented?.Close();
        AccessSetup? window = null;
        window = new AccessSetup(() => window!.Close(),coordinator,defaults,configure,() => models.Active?.Title,compact,atLaunch);
        window.Closed += (_,_) => { if (presented == window) presented = null; };
        presented = window;
        window.Show();
        window.Activate();
        return window;
    }

    static TextBlock Words(string text,double size = 14,string color = "#171A20",FontWeight? weight = null) =>
        new() { Text = text, FontSize = size, Foreground = Ink(color), FontWeight = weight ?? FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };

    static Button Push(string text,Action action,string? name = null,bool prominent = false)
    {
        var button = Btn(text,action);
        button.BorderThickness = new(1);
        button.BorderBrush = Ink(prominent ? "#15171C" : "#C9D1DB");
        button.Padding = new(12,5,12,5);
        button.Margin = new(8,0,0,0);
        button.VerticalAlignment = VerticalAlignment.Center;
        if (prominent) { button.Background = Ink("#15171C"); button.Foreground = Brushes.White; }
        AutomationProperties.SetName(button,name ?? text);
        return button;
    }

    // A caption on the left and its buttons on the right, in reading order, which is also the Tab order.
    static DockPanel Line(UIElement caption,params UIElement[] actions)
    {
        var dock = new DockPanel { LastChildFill = true };
        if (actions.Length > 0)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            foreach (var action in actions) row.Children.Add(action);
            DockPanel.SetDock(row,Dock.Right);
            dock.Children.Add(row);
        }
        dock.Children.Add(caption);
        return dock;
    }

    static Separator Divider() => new() { Margin = new(0,14,0,10), Background = Ink("#E3E8EE") };

    static UIElement Heading(string text)
    {
        var heading = Words(text,15,weight:FontWeights.SemiBold);
        heading.Margin = new(0,0,0,4);
        AutomationProperties.SetHeadingLevel(heading,AutomationHeadingLevel.Level2);
        return heading;
    }

    // While the speech files install, the button shows it and cannot start a second download.
    async Task Install(PermissionKind kind)
    {
        var request = coordinator.Request(kind);
        drawn = null;
        Render();
        await request;
        drawn = null;
        Render();
    }

    void Render()
    {
        var state = (coordinator.Snapshot,coordinator.StatusMessage,model(),LivePermissionClient.Installing);
        if (drawn == state) return;
        drawn = state;
        body.Children.Clear();
        body.Children.Add(Header());
        if (Compact) body.Children.Add(Row(PermissionKind.Microphone));
        else
        {
            var how = Words(FirstRun.HowTo,13,"#5C6573");
            how.Margin = new(0,12,0,6);
            body.Children.Add(how);
            var examples = new StackPanel { Margin = new(4,0,0,0) };
            AutomationProperties.SetName(examples,"Try these");
            foreach (var example in FirstRun.Examples)
            {
                var line = Words("•  "+FirstRun.Line(example));
                line.Margin = new(0,2,0,2);
                examples.Children.Add(line);
            }
            body.Children.Add(examples);
            body.Children.Add(Divider());
            body.Children.Add(Heading(FirstRun.WindowsHeading));
            foreach (var kind in new[]{ PermissionKind.Microphone, PermissionKind.SpeechRecognition, PermissionKind.ScreenRecording,
                         PermissionKind.Accessibility, PermissionKind.Shortcut })
                body.Children.Add(Row(kind));
            body.Children.Add(Divider());
            body.Children.Add(ModelSection());
        }

        if (coordinator.StatusMessage.Length != 0)
        {
            var status = Words(coordinator.StatusMessage,13,"#5C6573");
            status.Margin = new(0,10,0,0);
            AutomationProperties.SetName(status,"Setup status");
            body.Children.Add(status);
        }
        body.Children.Add(Divider());
        body.Children.Add(Footer());
        if (!Compact) body.Children.Add(MoreOptions());
    }

    UIElement Header()
    {
        bool on = coordinator.Snapshot.Microphone.IsGranted;
        string heading = !Compact ? FirstRun.Heading : on ? "The microphone is on" : "Voice needs the microphone";
        string subheading = !Compact ? FirstRun.Subheading : on ? "Press Ctrl+D or the microphone button to talk." :
            "Windows keeps it off for Airglide. Typing works without it.";
        var title = new StackPanel { Margin = new(14,0,0,0), VerticalAlignment = VerticalAlignment.Center };
        var big = Words(heading,Compact ? 19 : 24,weight:FontWeights.Bold);
        AutomationProperties.SetHeadingLevel(big,AutomationHeadingLevel.Level1);
        title.Children.Add(big);
        title.Children.Add(Words(subheading,14,"#5C6573"));
        var dock = new DockPanel { LastChildFill = true, Margin = new(0,0,0,4) };
        var mark = new Mark(Compact ? 40 : 52);
        DockPanel.SetDock(mark,Dock.Left);
        dock.Children.Add(mark);
        dock.Children.Add(title);
        return dock;
    }

    /// The state shown beside a gate, and its color.
    (string text,string color) State(PermissionKind kind,PermissionItemStatus status)
    {
        if (status.Grant.IsGranted) return (kind == PermissionKind.SpeechRecognition ? "✓  Installed" : "✓  On","#1B7F3B");
        if (kind == PermissionKind.Microphone)
            return status.Grant == PermissionGrant.NeedsSettings && !coordinator.Snapshot.InputDevice ? ("No microphone found","#B26A00") :
                status.Grant == PermissionGrant.NeedsSettings ? ("Could not open","#B26A00") : ("Off","#B26A00");
        if (kind == PermissionKind.SpeechRecognition) return (status.Grant == PermissionGrant.Restricted ? "Restricted" : "Not installed","#B26A00");
        if (kind == PermissionKind.Shortcut) return ("In use by another app","#B26A00");
        return ("Off","#B26A00");
    }

    static string Gate(PermissionKind kind) =>
        kind == PermissionKind.SpeechRecognition ? "Speech files" :
        kind == PermissionKind.ScreenRecording ? "Screen capture" :
        kind == PermissionKind.Accessibility ? "Desktop control" :
        kind == PermissionKind.Shortcut ? "Ctrl+Alt+G" : "Microphone";

    static string Purpose(PermissionKind kind) =>
        kind == PermissionKind.Microphone ? "For voice. Desktop apps need it allowed in Settings." :
        kind == PermissionKind.SpeechRecognition ? "Whisper turns speech into text on this PC." :
        kind == PermissionKind.ScreenRecording ? "Lets a model see the screen. Windows allows it without asking." :
        kind == PermissionKind.Accessibility ? "Clicks and typing after Allow once. Windows allows it without asking." :
        "Shows or hides Airglide from any app. The tray icon works without it.";

    /// One gate: what it is for, its state, and one button that fixes it or opens its page of Settings.
    UIElement Row(PermissionKind kind)
    {
        var status = coordinator.Snapshot.Status(kind);
        var (text,color) = State(kind,status);
        var actions = new List<UIElement>();
        var state = Words(text,13,color,FontWeights.SemiBold);
        state.Margin = new(10,0,0,0);
        actions.Add(state);
        if (kind == PermissionKind.Microphone)
            actions.Add(Push("Microphone settings",() => coordinator.OpenSettings(kind),"Open microphone settings"));
        else if (status.Grant.IsGranted)
        {
            if (status.CanElevate) actions.Add(Push("Run as administrator",coordinator.RelaunchElevated,$"Run Airglide as administrator for {Gate(kind)}"));
        }
        else if (kind == PermissionKind.SpeechRecognition)
        {
            var install = Push(LivePermissionClient.Installing ? "Installing…" : "Install",() => _ = Install(kind),"Install the speech files");
            install.IsEnabled = !LivePermissionClient.Installing;
            actions.Add(install);
        }
        else if (status.CanElevate) actions.Add(Push("Run as administrator",coordinator.RelaunchElevated,$"Run Airglide as administrator for {Gate(kind)}"));
        else if (status.NeedsRelaunch) actions.Add(Push("Relaunch",coordinator.RelaunchApp,$"Relaunch Airglide for {Gate(kind)}"));
        else if (status.Grant != PermissionGrant.Restricted) actions.Add(Push("Try again",() => _ = coordinator.Request(kind),$"Try {Gate(kind)} again"));

        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(Words(Gate(kind),14,weight:FontWeights.SemiBold));
        words.Children.Add(Words(Purpose(kind),12,"#5C6573"));
        var icon = new TextBlock { Text = kind.Icon, FontFamily = new("Segoe MDL2 Assets"), FontSize = 18, Width = 26,
            Margin = new(0,0,10,0), VerticalAlignment = VerticalAlignment.Center, Foreground = Ink("#28303C") };
        var caption = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(icon,Dock.Left);
        caption.Children.Add(icon);
        caption.Children.Add(words);

        var row = new StackPanel { Margin = new(0,5,0,5) };
        AutomationProperties.SetName(row,$"{Gate(kind)}: {text.TrimStart('✓',' ')}");
        row.Children.Add(Line(caption,actions.ToArray()));
        if (status.RecoveryHint is string hint)
        {
            var note = Words(hint,12,"#5C6573");
            note.Margin = new(36,4,0,0);
            row.Children.Add(note);
        }
        return row;
    }

    UIElement ModelSection()
    {
        var panel = new StackPanel();
        string? active = model();
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(Heading(active == null ? FirstRun.ModelHeading : "Model"));
        words.Children.Add(Words(active == null ? FirstRun.ModelNote : $"✓  Using {active}. {FirstRun.ModelNote}",12,"#5C6573"));
        panel.Children.Add(Line(words,Push(active == null ? "Add a model…" : "Models…",addModel,
            active == null ? "Add a model" : "Manage models")));
        return panel;
    }

    UIElement Footer()
    {
        var actions = new List<UIElement>();
        if (Compact && atLaunch && !coordinator.Snapshot.Microphone.IsGranted)
            actions.Add(Push("Don’t remind me",() => { defaults.Set(true,FirstRun.RemindersOffKey); Finish(); },"Don’t remind me at launch"));
        var proceed = Push(firstRun || atLaunch ? "Start" : "Close",Finish,prominent:true);
        proceed.IsDefault = true;
        proceed.FontSize = 15;
        actions.Add(proceed);
        return Line(Words(Compact ? "Settings opens on the microphone page. Come back here when it is on." : FirstRun.Again,12,"#5C6573"),actions.ToArray());
    }

    UIElement MoreOptions()
    {
        var options = new StackPanel { Margin = new(0,6,0,0) };
        var automatic = new CheckBox { Content = "Run desktop actions without asking each time",
            IsChecked = Automatic(defaults), Margin = new(0,4,0,4), VerticalContentAlignment = VerticalAlignment.Center };
        automatic.Click += (_,_) => defaults.Set(automatic.IsChecked == true,AutomaticKey);
        options.Children.Add(automatic);
        options.Children.Add(Words("Applies to every model with desktop actions enabled. It can open apps, click, scroll and type in your active window. Use Stop to cancel.",12,"#5C6573"));
        var more = new Expander { Header = "More options", Content = options, IsExpanded = Automatic(defaults), Margin = new(0,10,0,0) };
        return more;
    }

    void Finish()
    {
        finished = true;
        Started = true;
        defaults.Set(true,CompletedKey);
        close();
    }
}
