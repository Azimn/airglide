using System.Windows.Automation;
using System.Windows.Interop;

namespace Airglide;

// First-run setup: every gate between Airglide and the desktop in one window, each with its
// status and its fix. Nothing here is required to continue with typed prompts.
sealed partial class AccessSetup : Window
{
    readonly Action close;
    readonly UserDefaults defaults;
    readonly PermissionsCoordinator coordinator;
    readonly StackPanel body = new();
    bool showWalkthrough, finished;
    (PermissionSnapshot snapshot,bool setupAll,bool waiting,string status)? drawn;

    public PermissionsCoordinator Coordinator => coordinator;

    public AccessSetup(Action close, PermissionsCoordinator? coordinator = null, UserDefaults? defaults = null)
    {
        this.close = close;
        this.defaults = defaults ?? UserDefaults.Standard;
        this.coordinator = coordinator ?? new PermissionsCoordinator(defaults: this.defaults);
        Title = "Airglide Permissions";
        Width = 660;
        SizeToContent = SizeToContent.Height;
        MaxHeight = Math.Max(420,SystemParameters.WorkArea.Height-40);
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Brushes.White;
        FontFamily = new("Segoe UI");
        FontSize = 14;
        Content = new ScrollViewer { Content = body, Padding = new(24), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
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
            if (!finished) this.coordinator.CancelSetupAll();
        };
        Render();
    }

    static AccessSetup? presented;

    /// Opens setup the way the app does at first launch and from the tray. When nothing is set up yet and no
    /// model exists, `configure` runs after setup closes so the person goes straight on to the model page.
    public static AccessSetup Present(Preferences models, Profile? launchSettings, Action configure,
        UserDefaults? defaults = null, PermissionsCoordinator? coordinator = null)
    {
        if (presented != null) { presented.Activate(); return presented; }
        var store = defaults ?? UserDefaults.Standard;
        bool connect = NeedsSetup(store) && models.Profiles.Count == 0 && launchSettings == null;
        AccessSetup? window = null;
        window = new AccessSetup(() =>
        {
            window!.Close();
            if (connect) window.Dispatcher.BeginInvoke(configure);
        },coordinator,store);
        window.Closed += (_,_) => presented = null;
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
        button.Margin = new(4,0,0,0);
        button.VerticalAlignment = VerticalAlignment.Center;
        if (prominent) { button.Background = Ink("#15171C"); button.Foreground = Brushes.White; }
        AutomationProperties.SetName(button,name ?? text);
        return button;
    }

    static Border Banner(string color,params UIElement[] items)
    {
        // The caption fills the left; the rest sit at the right in reading order, which is also the Tab order.
        var dock = new DockPanel { LastChildFill = true };
        if (items.Length > 1)
        {
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            foreach (var item in items.Skip(1)) actions.Children.Add(item);
            DockPanel.SetDock(actions,Dock.Right);
            dock.Children.Add(actions);
        }
        dock.Children.Add(items[0]);
        return new Border { Background = Ink(color), CornerRadius = new(8), Padding = new(10), Margin = new(0,8,0,0), Child = dock };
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

    static Separator Divider() => new() { Margin = new(0,14,0,6), Background = Ink("#E3E8EE") };

    void Render()
    {
        var state = (coordinator.Snapshot,coordinator.SetupAll,coordinator.WaitingForSettings,coordinator.StatusMessage);
        if (drawn == state) return;
        drawn = state;
        var snapshot = coordinator.Snapshot;
        body.Children.Clear();
        body.Children.Add(Header(snapshot));
        body.Children.Add(Banner("#F1F4F8",
            Words((snapshot.AllGranted ? "✓  " : "ⓘ  ")+snapshot.ReadinessSummary,14,snapshot.AllGranted ? "#1B7F3B" : "#171A20")));
        body.Children.Add(Divider());

        var rows = new StackPanel { IsEnabled = !coordinator.SetupAll };
        rows.Children.Add(SectionHeader("Desktop visibility and control",
            "Windows grants these without a prompt. Airglide checks that they work."));
        rows.Children.Add(PermissionRow(PermissionKind.ScreenRecording));
        rows.Children.Add(PermissionRow(PermissionKind.Accessibility));
        rows.Children.Add(Divider());
        rows.Children.Add(SectionHeader("Voice input (optional)","Skip voice to use typed prompts immediately."));
        rows.Children.Add(PermissionRow(PermissionKind.Microphone));
        rows.Children.Add(PermissionRow(PermissionKind.SpeechRecognition));
        rows.Children.Add(Divider());
        rows.Children.Add(SectionHeader("Summon from anywhere (optional)","The tray icon shows Airglide without the shortcut."));
        rows.Children.Add(PermissionRow(PermissionKind.Shortcut));
        body.Children.Add(rows);

        if (coordinator.SetupAll && coordinator.WaitingForSettings)
            body.Children.Add(Banner("#EEF1F5",
                Words("Follow the Desktop Control hint, then return here."),
                Push("Reveal App",coordinator.RevealAppInExplorer),
                Push("Next",coordinator.AdvanceFromSettingsWait)));

        if (coordinator.StatusMessage.Length != 0)
        {
            var status = Words(coordinator.StatusMessage,14,"#5C6573");
            status.Margin = new(0,10,0,0);
            AutomationProperties.SetName(status,"Setup status");
            body.Children.Add(status);
        }

        if (snapshot.NeedsRelaunchHint)
            body.Children.Add(Banner("#FFF3E0",
                Words("↻  Screen capture changes on Windows may require relaunching Airglide to take effect."),
                Push("Relaunch",coordinator.RelaunchApp)));

        body.Children.Add(Divider());
        var automatic = new CheckBox { Content = "Run desktop actions without asking each time",
            IsChecked = Automatic(defaults), Margin = new(0,4,0,4), VerticalContentAlignment = VerticalAlignment.Center };
        automatic.Click += (_,_) => defaults.Set(automatic.IsChecked == true,AutomaticKey);
        body.Children.Add(automatic);
        body.Children.Add(Words("Applies to every model with desktop actions enabled. It can open apps, click, scroll and type in your active window. Use Stop to cancel.",13,"#5C6573"));

        var walkthrough = new StackPanel { Margin = new(0,6,0,0) };
        foreach (string line in new[]
        {
            "• Press Ctrl+Alt+G from any app to show or fold the compact mark; press Ctrl+D to toggle the mic.",
            "• Start with a typed prompt (for example, \"Open Notepad\" or \"Design a prop plane\"), switch to voice for follow-ups, or use Stop anytime.",
            "• Choose \"Preview\" in the tray menu to watch the silent visual walkthrough without an API key or microphone."
        })
        {
            var item = Words(line,13,"#5C6573");
            item.Margin = new(0,0,0,4);
            walkthrough.Children.Add(item);
        }
        var disclosure = new Expander { Header = "Quick walkthrough & shortcuts", Content = walkthrough,
            IsExpanded = showWalkthrough, Margin = new(0,10,0,0) };
        disclosure.Expanded += (_,_) => showWalkthrough = true;
        disclosure.Collapsed += (_,_) => showWalkthrough = false;
        body.Children.Add(disclosure);

        body.Children.Add(Divider());
        var footer = new List<UIElement> { Words("Revisit from the tray icon → Permissions.",13,"#5C6573"), Push("Refresh",coordinator.Refresh) };
        if (!snapshot.AllGranted) footer.Add(Push("Skip for now",Finish));
        var proceed = Push("Continue",Finish,prominent:true);
        proceed.IsDefault = true;
        proceed.FontSize = 15;
        footer.Add(proceed);
        var bar = Banner("#00FFFFFF",footer.ToArray());
        bar.Padding = new(0);
        body.Children.Add(bar);
    }

    UIElement Header(PermissionSnapshot snapshot)
    {
        var title = new StackPanel { Margin = new(14,0,0,0), VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(Words("Set up Airglide",26,weight:FontWeights.Bold));
        title.Children.Add(Words("Grant only what you need now, or skip and continue with typed commands.",14,"#5C6573"));
        var items = new List<UIElement> { title };
        if (!coordinator.SetupAll && !snapshot.AllGranted) items.Add(Push("Set up all",coordinator.StartSetupAll,prominent:true));
        else if (coordinator.SetupAll) items.Add(Push("Stop setup",coordinator.CancelSetupAll));
        var dock = new DockPanel { LastChildFill = true, Margin = new(0,0,0,6) };
        var mark = new Mark(56);
        DockPanel.SetDock(mark,Dock.Left);
        dock.Children.Add(mark);
        foreach (var item in items.Skip(1))
        {
            DockPanel.SetDock(item,Dock.Right);
            dock.Children.Add(item);
        }
        dock.Children.Add(title);
        return dock;
    }

    static UIElement SectionHeader(string title,string subtitle)
    {
        var panel = new StackPanel { Margin = new(0,6,0,2) };
        panel.Children.Add(Words(title,14,weight:FontWeights.SemiBold));
        panel.Children.Add(Words(subtitle,12,"#5C6573"));
        return panel;
    }

    UIElement PermissionRow(PermissionKind kind)
    {
        var status = coordinator.Snapshot.Status(kind);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Words(kind.Title,15,weight:FontWeights.SemiBold));
        text.Children.Add(Words(kind.Detail,13,"#5C6573"));

        var actions = new List<UIElement>();
        void Elevate() { if (status.CanElevate) actions.Add(Push("Run as Administrator",coordinator.RelaunchElevated,$"Run Airglide as administrator for {kind.Title}")); }
        if (status.Grant == PermissionGrant.Granted)
        {
            var enabled = Words("✓  Enabled",14,"#1B7F3B",FontWeights.SemiBold);
            AutomationProperties.SetName(enabled,$"{kind.Title} enabled");
            actions.Add(enabled);
            Elevate();
        }
        else if (status.Grant == PermissionGrant.NotDetermined)
            actions.Add(Push(kind == PermissionKind.SpeechRecognition ? "Install" : "Enable",
                () => _ = coordinator.Request(kind),$"Enable {kind.Title}"));
        else if (status.Grant == PermissionGrant.Restricted)
            actions.Add(Words("🔒  Restricted",14,"#5C6573"));
        else
        {
            if (status.CanRevealApp)
            {
                var reveal = Push("Reveal App",coordinator.RevealAppInExplorer);
                reveal.ToolTip = "Show Airglide in File Explorer to run it as administrator";
                actions.Add(reveal);
            }
            Elevate();
            // A microphone Windows allows but that could not be opened is tried again, not sent to Settings.
            if (kind == PermissionKind.Shortcut || (kind == PermissionKind.Microphone && coordinator.Snapshot.InputDevice &&
                status.Grant == PermissionGrant.NeedsSettings))
                actions.Add(Push("Try Again",() => _ = coordinator.Request(kind),$"Enable {kind.Title}"));
            else if (kind == PermissionKind.SpeechRecognition)
            {
                var install = Push(LivePermissionClient.Installing ? "Installing…" : "Install",() => _ = Install(kind),$"Enable {kind.Title}");
                install.IsEnabled = !LivePermissionClient.Installing;
                actions.Add(install);
                actions.Add(Push("Open Folder",() => coordinator.OpenSettings(kind),$"Open the runtime folder for {kind.Title}"));
            }
            // No page of Settings lifts a refusal of desktop control. Its fixes are the two buttons above.
            else if (kind != PermissionKind.Accessibility)
                actions.Add(Push("Open Settings",() => coordinator.OpenSettings(kind),$"Open Settings for {kind.Title}"));
        }

        var line = new DockPanel { LastChildFill = true };
        var icon = new TextBlock { Text = kind.Icon, FontFamily = new("Segoe MDL2 Assets"), FontSize = 22, Width = 30,
            Margin = new(0,0,14,0), VerticalAlignment = VerticalAlignment.Center, Foreground = Ink("#28303C") };
        DockPanel.SetDock(icon,Dock.Left);
        line.Children.Add(icon);
        var buttons = Row(actions.ToArray());
        buttons.Margin = new(10,0,0,0);
        DockPanel.SetDock(buttons,Dock.Right);
        line.Children.Add(buttons);
        line.Children.Add(text);

        var row = new StackPanel { Margin = new(0,8,0,4) };
        AutomationProperties.SetName(row,kind.Title);
        row.Children.Add(line);
        if (status.RecoveryHint is string hint)
        {
            var note = Words(hint,12,"#5C6573");
            note.Margin = new(44,6,0,0);
            row.Children.Add(note);
        }
        return row;
    }

    void Finish()
    {
        finished = true;
        coordinator.CancelSetupAll();
        defaults.Set(true,CompletedKey);
        close();
    }
}
