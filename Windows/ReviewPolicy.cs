using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Threading;

namespace Airglide;

static partial class ReviewPolicy
{
    /// Reviews a click on a control found by name.
    public static ReviewDecision Evaluate(Desktop.NamedRequest namedClick, string? resolvedControlName,
        ReviewContext context) =>
        Evaluate(namedClick.Label, namedClick.App, resolvedControlName, context);
}

/// The review the bar shows before anything consequential: what would happen, where,
/// and two choices. It resolves only on a click, a key or clear words, never on hover.
sealed class ReviewPanel : Border
{
    public ReviewGate Gate { get; }

    readonly DispatcherTimer watch = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly TextBlock note = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13, Margin = new(4, 6, 4, 0),
        Foreground = Ink("#9A3B00"), Visibility = Visibility.Collapsed };
    Func<TargetFingerprint?>? currentTarget;
    Guid? watching;
    Guid? shown;

    public ReviewPanel(ReviewGate? gate = null)
    {
        Gate = gate ?? new ReviewGate();
        Visibility = Visibility.Collapsed;
        CornerRadius = new(18);
        Padding = new(18);
        Background = Brushes.White;
        MaxWidth = 500;
        Margin = new(8);
        AutomationProperties.SetName(this, "Review");
        AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Assertive);
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        Gate.Changed += Changed;
        PreviewKeyDown += (_, e) => HandleKey(e);
        watch.Tick += (_, _) => CheckTarget();
    }

    /// The app and control a request is about, such as Mail · “Send”.
    public static string? TargetText(ReviewRequest request)
    {
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(request.AppName)) parts.Add(request.AppName);
        if (!string.IsNullOrEmpty(request.TargetFingerprint?.ControlName))
            parts.Add($"“{request.TargetFingerprint.ControlName}”");
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    /// Identifies the window, its process and the control an approval is given for.
    public static TargetFingerprint Fingerprint(Desktop.Target target, Desktop.Landmark? control = null) => new(
        Pid: target.Process,
        AppBundle: AppName(target.Process),
        WindowID: target.Window,
        ControlName: control?.Name,
        ControlFrame: control == null ? null
            : new CGRect(control.Bounds.X, control.Bounds.Y, control.Bounds.Width, control.Bounds.Height));

    static PermissionsCoordinator? permissions;

    /// Describes the target of a step for the policy. A profile's Control setting allows desktop input.
    /// Desktop Control is read live, and so is the automatic approval switch unless the step requires review.
    public static ReviewContext Context(Desktop.Target target, Desktop.Landmark? control, string prompt,
        Profile? profile, bool required = false, bool draftOnly = false)
    {
        permissions ??= new PermissionsCoordinator();
        permissions.Refresh();
        string? app = AppName(target.Process);
        var title = new StringBuilder(256);
        GetWindowText(target.Window, title, title.Capacity);
        var type = new StringBuilder(256);
        GetClassName(target.Window, type, type.Capacity);
        return new ReviewContext(
            Prompt: prompt,
            Provider: profile == null || ReferenceEquals(profile, Profile.Offline) ? ReviewPolicy.Demo : profile.Kind,
            AppName: app,
            BundleIdentifier: app,
            WindowTitle: title.Length == 0 ? null : title.ToString(),
            TargetFingerprint: Fingerprint(target, control),
            AutomaticActionsEnabled: !required && AccessSetup.Automatic(),
            DraftOnly: draftOnly,
            HasAccessibility: permissions.Snapshot.CanControlDesktop,
            HasScreenRecording: permissions.Snapshot.CanCaptureScreen,
            AllowActionsSetting: profile?.Control == true,
            WindowClass: type.Length == 0 ? null : type.ToString());
    }

    /// Shows a request and waits for the decision. While it waits, a target that no longer
    /// matches what currentTarget reads ends the review as invalidated.
    public async Task<ApprovalResolution> Review(ReviewRequest request, Guid? workerID = null,
        Func<TargetFingerprint?>? currentTarget = null, CancellationToken token = default)
    {
        var wait = Gate.RequestApproval(request, workerID, token);
        if (Gate.ActiveRequest?.Id == request.Id)
        {
            watching = request.Id;
            this.currentTarget = currentTarget;
            if (currentTarget != null && request.TargetFingerprint != null) watch.Start();
        }
        try { return await wait; }
        finally
        {
            if (watching == request.Id)
            {
                watch.Stop();
                watching = null;
                this.currentTarget = null;
            }
        }
    }

    /// Decides whether a step may run, asking when the policy says so. Returns when it may run
    /// and throws a UserIssue otherwise. An approval is spent here against the target as it is now.
    public async Task Confirm(Step step, string? controlName, ReviewContext context,
        Func<TargetFingerprint> fingerprint, Guid? workerID = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ReviewRequest request;
        if (step.Input)
        {
            if (context.TargetFingerprint == null) context = context with { TargetFingerprint = fingerprint() };
            switch (ReviewPolicy.Evaluate(step, controlName, context))
            {
                case ReviewDecision.Allow: return;
                case ReviewDecision.MissingConsent missing: throw new UserIssue(missing.Message);
                case ReviewDecision.Block block: throw new UserIssue(block.Message);
                case ReviewDecision.RequireReview review: request = review.Request; break;
                default: throw new UserIssue("Review dismissed.");
            }
        }
        else
        {
            if (context.AutomaticActionsEnabled) return;
            string label = ReviewPolicy.Label(step);
            request = new ReviewRequest(ConsequenceCategory.SystemOrExportEffect, "Review action", label, label,
                DataBoundaryNotice.ActionableReview(provider: context.Provider),
                AppName: context.AppName, TargetFingerprint: context.TargetFingerprint ?? fingerprint());
        }
        var resolution = await Review(request, workerID, () => fingerprint(), token);
        token.ThrowIfCancellationRequested();
        if (resolution is ApprovalResolution.Invalidated invalidated) throw new UserIssue(invalidated.Reason);
        if (resolution is not ApprovalResolution.Approved approved) throw new UserIssue("Review dismissed.");
        Gate.Consume(approved.Ticket, fingerprint());
    }

    public bool Approve(ApprovalSource source = ApprovalSource.ButtonClick) =>
        Gate.ActiveRequest is { } request && Gate.Resolve(request.Id, new ReviewResolutionInput.ExplicitApprove(source));

    public bool Decline() =>
        Gate.ActiveRequest is { } request && Gate.Resolve(request.Id, new ReviewResolutionInput.Deny());

    public bool DenyReview() =>
        Gate.ActiveRequest is { } request && Gate.Resolve(request.Id, new ReviewResolutionInput.Cancel());

    /// Words heard while a review is open. Only clear approval, denial or cancellation resolves it.
    public bool Hear(string utterance) =>
        Gate.ActiveRequest is { } request && Gate.Resolve(request.Id, new ReviewResolutionInput.SpokenUtterance(utterance));

    /// Alt+A allows once, Alt+D declines and Esc cancels while a review is open.
    public bool HandleKey(KeyEventArgs e)
    {
        bool handled = HandleKey(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers);
        if (handled) e.Handled = true;
        return handled;
    }

    internal bool HandleKey(Key key, ModifierKeys modifiers)
    {
        if (Gate.ActiveRequest == null) return false;
        if (key == Key.Escape && modifiers == ModifierKeys.None) return DenyReview();
        if (key == Key.A && modifiers == ModifierKeys.Alt) return Approve(ApprovalSource.KeyboardShortcut);
        if (key == Key.D && modifiers == ModifierKeys.Alt) return Decline();
        return false;
    }

    void Changed()
    {
        if (Dispatcher.CheckAccess()) Render();
        else Dispatcher.BeginInvoke(Render);
    }

    void Render()
    {
        var request = Gate.ActiveRequest;
        if (request == null)
        {
            shown = null;
            Child = null;
            Visibility = Visibility.Collapsed;
            return;
        }
        note.Text = Gate.StatusNote ?? "";
        note.Visibility = Gate.StatusNote == null ? Visibility.Collapsed : Visibility.Visible;
        if (shown == request.Id) return;
        shown = request.Id;

        TextBlock Line(string text, double size, string color, FontWeight weight) => new()
            { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = size, Foreground = Ink(color),
              FontWeight = weight, Margin = new(4, 1, 4, 1) };

        var panel = new StackPanel();
        panel.Children.Add(Line(request.Title, 16, "#171A20", FontWeights.SemiBold));
        if (TargetText(request) is { } target) panel.Children.Add(Line(target, 14, "#171A20", FontWeights.Normal));
        panel.Children.Add(Line(request.Summary, 14, "#171A20", FontWeights.Normal));
        if (request.ActionLabel != request.Summary)
            panel.Children.Add(Line(request.ActionLabel, 14, "#171A20", FontWeights.Normal));
        panel.Children.Add(Line(request.DataBoundary.LocalRetentionNote, 12, "#566678", FontWeights.Normal));
        if (request.ShortcutHint != null) panel.Children.Add(Line(request.ShortcutHint, 12, "#566678", FontWeights.Normal));
        if (note.Parent is Panel previous) previous.Children.Remove(note);
        panel.Children.Add(note);

        // Decline comes first so that it takes the keyboard focus.
        var buttons = new List<UIElement>();
        Button? decline = null;
        foreach (var option in request.Options.OrderBy(option => option is ReviewOption.ApproveOnce ? 2 :
            option is ReviewOption.Dismiss ? 0 : 1))
        {
            Button button = option switch
            {
                ReviewOption.ApproveOnce => Choice("Allow once", 'A', () => Approve()),
                ReviewOption.Dismiss => decline = Choice("Decline", 'D', () => Decline()),
                ReviewOption.UseNarrowerScope narrower => Choice(narrower.Label, null, () => Gate.Resolve(request.Id,
                    new ReviewResolutionInput.SelectNarrowerOption(narrower.Label))),
                _ => Choice(option.Title, null, () => { })
            };
            buttons.Add(button);
        }
        var row = Row(buttons.ToArray());
        row.Margin = new(0, 8, 0, 0);
        panel.Children.Add(row);

        AutomationProperties.SetHelpText(this, request.Title + ". " + request.Summary);
        Child = panel;
        Visibility = Visibility.Visible;
        BringIntoView();
        // A stray Enter must never allow anything, so the safe choice gets the focus.
        if (decline != null && Window.GetWindow(this)?.IsActive == true)
            Dispatcher.BeginInvoke(() => { if (shown == request.Id) decline.Focus(); }, DispatcherPriority.Input);
    }

    Button Choice(string text, char? access, Action action)
    {
        var button = Btn(text, action);
        if (access is char key)
        {
            // WPF fires an access key on a bare letter while focus sits on a button, so a stray "a"
            // would approve. Allowing has no access key of its own: only HandleKey's Alt+A approves.
            if (key != 'A') button.Content = new AccessText { Text = "_" + text };
            AutomationProperties.SetAccessKey(button, "Alt+" + key);
        }
        button.Focusable = true;
        button.IsTabStop = true;
        AutomationProperties.SetName(button, text);
        // The pointer passing over a choice is reported and never resolves anything.
        button.MouseEnter += (_, _) =>
        {
            if (Gate.ActiveRequest is { } request) Gate.Resolve(request.Id, new ReviewResolutionInput.PointerHover());
        };
        return button;
    }

    void CheckTarget()
    {
        if (Gate.ActiveRequest?.Id != watching || currentTarget == null) return;
        TargetFingerprint? now;
        try { now = currentTarget(); }
        catch (Exception) { now = new TargetFingerprint(-1); }
        if (now != null) Gate.InvalidateIfTargetChanged(now);
    }

    static string? AppName(int process)
    {
        try
        {
            using var found = Process.GetProcessById(process);
            return found.ProcessName;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return null; }
    }

    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowText(nint window, StringBuilder text, int count);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassName(nint window, StringBuilder text, int count);
}

#if DEBUG
static class ReviewChecks
{
    static async Task<ApprovalResolution?> Within(Task<ApprovalResolution> wait)
    {
        var done = await Task.WhenAny(wait, Task.Delay(5000));
        return done == wait ? await wait : null;
    }

    static string Words(DependencyObject root)
    {
        var words = new StringBuilder();
        void Visit(object node)
        {
            if (node is TextBlock text) words.Append(text.Text).Append('\n');
            if (node is AccessText access) words.Append(access.Text).Append('\n');
            if (node is DependencyObject parent)
                foreach (object child in LogicalTreeHelper.GetChildren(parent)) Visit(child);
        }
        Visit(root);
        return words.ToString();
    }

    static Button Choice(DependencyObject root, string name)
    {
        Button? found = null;
        void Visit(object node)
        {
            if (node is Button button && AutomationProperties.GetName(button) == name) found = button;
            if (node is DependencyObject parent)
                foreach (object child in LogicalTreeHelper.GetChildren(parent)) Visit(child);
        }
        Visit(root);
        return found ?? throw new Exception("The review has no " + name + " choice.");
    }

    // A refusal comes back at once. A review opened instead would wait for ever, so it is cancelled and reported.
    static async Task<string> Refusal(ReviewPanel panel, Task step)
    {
        if (await Task.WhenAny(step, Task.Delay(5000)) != step)
        {
            panel.Gate.CancelPending();
            throw new Exception("A review was opened instead of a refusal");
        }
        try { await step; }
        catch (UserIssue issue) { return issue.Message; }
        return "";
    }

    static string Rejected(Action action)
    {
        try { action(); }
        catch (UserIssue issue) { return issue.Message; }
        return "";
    }

    // Saves a picture of the panel beside the check report, at twice its size.
    static void Save(FrameworkElement view, string name)
    {
        view.UpdateLayout();
        int width = (int)Math.Ceiling(view.ActualWidth * 2), height = (int)Math.Ceiling(view.ActualHeight * 2);
        if (width <= 0 || height <= 0) throw new Exception("The review has no size to draw.");
        var picture = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 192, 192, PixelFormats.Pbgra32);
        picture.Render(view);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(picture));
        string folder = Path.Combine(Environment.CurrentDirectory, "artifacts");
        Directory.CreateDirectory(folder);
        using var file = File.Create(Path.Combine(folder, name));
        png.Save(file);
    }

    [Check]
    static async Task ApprovalIsForOneUseOnOneTarget()
    {
        var send = Btn("Send", () => { });
        var mail = new Window { Title = "Compose - Skydive", Content = send, Width = 320, Height = 160, Left = 80, Top = 80,
            ShowActivated = false };
        var other = new Window { Title = "Notes", Content = Btn("Send", () => { }), Width = 320, Height = 160, Left = 440,
            Top = 80, ShowActivated = false };
        var panel = new ReviewPanel();
        var host = new Window { Content = panel, Width = 560, Height = 360, Left = 80, Top = 280, ShowActivated = false };
        mail.Show();
        other.Show();
        host.Show();
        try
        {
            await Task.Delay(200);
            Desktop.Target Read(Window window)
            {
                nint handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
                return Desktop.Target.Read(handle, Forms.Screen.FromHandle(handle).Bounds, 0);
            }
            var control = new Desktop.Landmark("Send", "Button", "", Environment.ProcessId,
                new Rect(send.PointToScreen(new Point(0, 0)), send.RenderSize));
            var target = Read(mail);
            Window live = mail;
            TargetFingerprint Now() => ReviewPanel.Fingerprint(Read(live), control);
            var profile = new Profile { Model = "vision", Control = true };
            var context = ReviewPanel.Context(target, control, "Press Send", profile) with
                { Recipient = "andrew@example.com", AutomaticActionsEnabled = true, HasAccessibility = true };
            var live0 = ReviewPanel.Context(target, control, "Press Send", profile);
            var required = ReviewPanel.Context(target, control, "Press Send", profile, required: true);
            Checks.Check(live0.AutomaticActionsEnabled == AccessSetup.Automatic() && !required.AutomaticActionsEnabled &&
                live0.HasAccessibility == new PermissionsCoordinator().Snapshot.CanControlDesktop,
                "A review context reads Desktop Control and the automatic switch as they are now");
            Checks.Check(context.WindowTitle == "Compose - Skydive" && context.TargetFingerprint == Now() &&
                context.TargetFingerprint!.WindowID == target.Window && context.TargetFingerprint.Pid == Environment.ProcessId,
                "A review context names the live window, process and control");

            var click = new Step("click", X: .4, Y: .5, Message: "Send");
            ReviewRequest Request() => ((ReviewDecision.RequireReview)ReviewPolicy.Evaluate(click, control.Name, context)).Request;
            var named = ReviewPolicy.Evaluate(Desktop.NamedRequest.Parse("Click Send in Mail")!, "Send", context);
            Checks.Check(named is ReviewDecision.RequireReview { Request.Category: var category } &&
                category == ConsequenceCategory.OutboundSend,
                "A named click on Send needs review even when actions run automatically");

            // Approve with the button.
            var request = Request();
            var wait = panel.Review(request, null, () => Now());
            await Task.Delay(100);
            string words = Words(panel);
            var allow = Choice(panel, "Allow once");
            var decline = Choice(panel, "Decline");
            Checks.Check(panel.IsVisible && words.Contains("Review send to andrew@example.com") &&
                words.Contains("Recipient: andrew@example.com") && words.Contains(context.AppName + " · “Send”"),
                "The review shows its title, summary, target app and control");
            Checks.Check(allow.Focusable && allow.IsTabStop && decline.Focusable && decline.IsTabStop &&
                AutomationProperties.GetAccessKey(allow) == "Alt+A" && AutomationProperties.GetAccessKey(decline) == "Alt+D",
                "Allow once and Decline are reachable from the keyboard");
            Save(panel, "review-panel-send.png");
            allow.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseEnterEvent });
            bool heard = panel.Hear("uh yeah maybe");
            Checks.Check(!heard && !wait.IsCompleted && panel.Gate.StatusNote != null && Words(panel).Contains("ambiguous"),
                "Hovering and vague spoken assent approve nothing");
            allow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var approved = await Within(wait) as ApprovalResolution.Approved;
            Checks.Check(approved?.Ticket.Source == ApprovalSource.ButtonClick && panel.Gate.ActiveRequest == null &&
                !panel.IsVisible, "Allow once resolves the review once and closes it");
            panel.Gate.Consume(approved!.Ticket, Now());
            Checks.Check(panel.Gate.IsConsumed(request.Id) &&
                Rejected(() => panel.Gate.Consume(approved.Ticket, Now())).Contains("already spent"),
                "A second use of the same approval fails");

            // Approve from the keyboard, then find the target changed.
            wait = panel.Review(Request(), null, () => Now());
            // WPF fires an access key on a bare letter while a button has focus, so Allow once must not have one.
            var allowNow = Choice(panel, "Allow once");
            var source = PresentationSource.FromVisual(panel);
            bool bare = allowNow.Content is AccessText || (source != null && AccessKeyManager.IsKeyRegistered(source, "A"));
            Checks.Check(!bare && Choice(panel, "Decline").Content is AccessText && AutomationProperties.GetAccessKey(allowNow) == "Alt+A",
                "Allow once has no access key a bare A could fire, and still names Alt+A for UI Automation");
            Checks.Check(!panel.HandleKey(Key.A, ModifierKeys.None) && !wait.IsCompleted &&
                panel.HandleKey(Key.A, ModifierKeys.Alt), "Only the full shortcut approves");
            approved = await Within(wait) as ApprovalResolution.Approved;
            Checks.Check(approved?.Ticket.Source == ApprovalSource.KeyboardShortcut, "Alt+A approves once from the keyboard");
            live = other;
            Checks.Check(Rejected(() => panel.Gate.Consume(approved!.Ticket, Now())).Contains("changed after approval") &&
                Rejected(() => panel.Gate.Consume(approved!.Ticket, ReviewPanel.Fingerprint(target, control))).Contains("already spent"),
                "A changed target voids the approval for good");

            // The target changes while the review is still open.
            live = mail;
            wait = panel.Review(Request(), null, () => Now());
            await Task.Delay(100);
            live = other;
            Checks.Check(await Within(wait) is ApprovalResolution.Invalidated && !panel.IsVisible,
                "A target that changes during review ends the review");

            // An ordinary named click asks once when actions do not run automatically.
            live = mail;
            var save = control with { Name = "Save" };
            var manual = ReviewPanel.Context(target, save, "Click Save in Notepad", profile, required: true) with
                { HasAccessibility = true };
            var plain = ((ReviewDecision.RequireReview)ReviewPolicy.Evaluate(
                Desktop.NamedRequest.Parse("Click Save in Notepad")!, save.Name, manual)).Request;
            wait = panel.Review(plain, null, () => ReviewPanel.Fingerprint(Read(live), save));
            await Task.Delay(100);
            Checks.Check(panel.IsVisible && Words(panel).Contains("Approve action once") &&
                Words(panel).Contains("Click “Save” in " + manual.AppName) && !plain.RequiresExplicitAffirmation,
                "A named control click shows what would be clicked and where");
            Save(panel, "review-panel-click.png");
            Checks.Check(panel.Hear("okay") && await Within(wait) is ApprovalResolution.Approved { Ticket.Source: ApprovalSource.ExplicitSpeech },
                "Plain assent is enough for an ordinary click");

            // Decline, Esc and a cancelled task.
            live = mail;
            wait = panel.Review(Request(), null, () => Now());
            Choice(panel, "Decline").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Checks.Check(await Within(wait) is ApprovalResolution.Denied, "Decline denies the review");
            wait = panel.Review(Request(), null, () => Now());
            Checks.Check(panel.HandleKey(Key.Escape, ModifierKeys.None) && await Within(wait) is ApprovalResolution.Cancelled,
                "Esc cancels the review");
            using (var stop = new CancellationTokenSource())
            {
                wait = panel.Review(Request(), null, () => Now(), stop.Token);
                stop.Cancel();
                Checks.Check(await Within(wait) is ApprovalResolution.Cancelled && panel.Gate.ActiveRequest == null,
                    "Cancelling the task cancels its review");
            }

            // The whole decision for one step, as the desktop asks for it.
            var confirm = panel.Confirm(click, control.Name, context, Now);
            await Task.Delay(50);
            panel.Approve();
            await Task.WhenAny(confirm, Task.Delay(5000));
            Checks.Check(confirm.IsCompletedSuccessfully, "An approved step may run");
            string blocked = await Refusal(panel, panel.Confirm(click, control.Name, context with { DraftOnly = true }, Now));
            Checks.Check(blocked.Contains("draft-only") && panel.Gate.ActiveRequest == null,
                "A draft-only request blocks the send without asking");
            string missing = await Refusal(panel, panel.Confirm(click, control.Name, context with { AllowActionsSetting = false }, Now));
            Checks.Check(missing == ConsentRequirement.InAppActionsDisabled.Guidance,
                "Missing consent is reported as such, not as a review");
            confirm = panel.Confirm(click, control.Name, context, Now);
            await Task.Delay(50);
            live = other;
            await Task.WhenAny(confirm, Task.Delay(5000));
            Checks.Check(confirm.IsFaulted && confirm.Exception!.InnerException is UserIssue { Message: var reason } &&
                reason.Contains("changed"), "A step whose target changed does not run");
        }
        finally
        {
            panel.Gate.CancelPending();
            host.Close();
            other.Close();
            mail.Close();
        }
    }
}
#endif
