using System.Runtime.InteropServices;

namespace Airglide;

// The Windows half of the session: the desktop and the voice behind the small
// interfaces the session in Core is written against, and the bars that draw it.

partial class Bar
{
    /// The desktop work of every assistant, each on the display and tools of its own bar.
    sealed class Host : ISessionDesktop
    {
        readonly Bar primary;
        public Host(Bar primary) { this.primary = primary; }

        Bar For(Airglide.Worker worker) => primary.agents.Find(bar => bar.assistant == worker) ?? primary;

        public CGSize Size => new(Math.Max(1,primary.desktop.Screen.Width),Math.Max(1,primary.desktop.Screen.Height));
        public string? ActiveApp => Front();
        public bool MovieMode => Program.Option("--movie") != null;
        public string? Placement(string goal) => SideDesk.Request(goal);
        public void ResolveSecondary() => primary.desktop.Other();

        public SessionWork OnSide(string prompt, Reply? last, Profile? profile) => (worker, token) =>
        {
            var desktop = For(worker).desktop;
            var other = desktop.Other();
            desktop.ReleaseBar();
            worker.Side ??= new SideDesk(other);
            return worker.Tools.OnSide(prompt,last?.Text ?? "",profile,worker.Side,desktop,token);
        };

        public SessionWork? Direct(string prompt, out bool calculation)
        {
            var direct = Tools.Direct(prompt);
            calculation = direct?.Action == "calculate";
            if (direct == null) return null;
            return (worker, token) => worker.Tools.Perform(direct,For(worker).desktop,token);
        }

        public SessionWork? Named(string prompt, Profile? profile) =>
            Desktop.NamedRequest.Parse(prompt) is { } named
                ? (worker, token) => For(worker).desktop.Named(profile,named,prompt,token) : null;

        public SessionWork? OpenApp(string prompt) =>
            Desktop.App(prompt) is string app ? (worker, token) => For(worker).desktop.OpenApp(app,token) : null;

        public SessionWork? Edit(string prompt)
        {
            string words = Regex.Replace(prompt.ToLowerInvariant(),@"[,!?]","").Trim(' ','.');
            if (Airglide.Edit.Parse(words) is not { } edit) return null;
            return async (worker, token) =>
            {
                worker.Progress = edit.Name == "export" ? "Exporting movie" : "Editing";
                return new(await primary.studio.Run(edit,token));
            };
        }

        public SessionWork Run(Profile profile, string prompt, Reply? last) => (worker, token) =>
            For(worker).desktop.Run(profile,worker.Tools,prompt,string.Join("\n",worker.Previous),
                (last?.Text ?? "") + " " + Provider.Json(last?.Style ?? new()),token);

        public bool SetFullScreen(bool enabled) => Desktop.SetFullScreen(enabled);

        static PermissionsCoordinator? permissions;

        public TargetFingerprint Fingerprint(string? controlName = null, CGRect? controlFrame = null)
        {
            var state = new Workspace(Bounds);
            return new(state.Front,state.FrontBundle,state.Windows.FirstOrDefault(window => window.Pid == state.Front)?.Id,
                controlName,controlFrame);
        }

        public ReviewContext ReviewContext(string prompt, Profile? profile, TargetFingerprint target, bool automatic)
        {
            permissions ??= new PermissionsCoordinator();
            permissions.Refresh();
            var state = new Workspace(Bounds);
            return new ReviewContext(
                Prompt: prompt,
                Provider: profile == null || ReferenceEquals(profile,Profile.Offline) ? ReviewPolicy.Demo : profile.Kind,
                AppName: state.FrontName,
                BundleIdentifier: state.FrontBundle,
                WindowTitle: state.Windows.FirstOrDefault(window => window.Pid == state.Front)?.Title,
                TargetFingerprint: target,
                AutomaticActionsEnabled: automatic,
                HasAccessibility: permissions.Snapshot.CanControlDesktop,
                HasScreenRecording: permissions.Snapshot.CanCaptureScreen,
                AllowActionsSetting: profile?.Control == true);
        }

        CGRect Bounds
        {
            get
            {
                var screen = primary.desktop.Screen;
                return new(screen.X,screen.Y,screen.Width,screen.Height);
            }
        }

        [DllImport("user32")] static extern nint GetForegroundWindow();
        [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint window, out int process);
        static string? Front()
        {
            GetWindowThreadProcessId(GetForegroundWindow(),out int pid);
            if (pid == 0 || pid == Environment.ProcessId) return null;
            try { using var app = Process.GetProcessById(pid); return app.ProcessName; }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return null; }
        }
    }

    delegate void WinEvent(nint hook, uint type, nint window, int item, int child, uint thread, uint time);
    [DllImport("user32")] static extern nint SetWinEventHook(uint first, uint last, nint module, WinEvent handler, uint process, uint thread, uint flags);
    [DllImport("user32")] static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint window, out int process);
    WinEvent? appChanged;
    nint appHook;

    // Tells the session when another app comes to the front, for rules that start there.
    void WatchApps()
    {
        appChanged = (_,_,window,_,_,_,_) =>
        {
            if (!IsVisible || rules?.IsActive == true) return;
            GetWindowThreadProcessId(window,out int pid);
            if (pid == 0 || pid == Environment.ProcessId) return;
            try
            {
                using var app = Process.GetProcessById(pid);
                string? title = null;
                try { title = app.MainModule?.FileVersionInfo.FileDescription; }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
                session.ActivatedApp(string.IsNullOrWhiteSpace(title) ? app.ProcessName : title,app.ProcessName);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { }
        };
        // Foreground changes, delivered on this thread without loading anything into other apps.
        appHook = SetWinEventHook(3,3,0,appChanged,0,0,0);
    }

    void UnwatchApps()
    {
        if (appHook != 0) UnhookWinEvent(appHook);
        appHook = 0;
    }

    /// What the bar's visuals read about the worker it draws.
    sealed class Shown
    {
        readonly Bar bar;
        public Shown(Bar bar) { this.bar = bar; }
        public bool Busy => bar.assistant.Running;
        public string Prompt => bar.assistant.Title;
        public string Status => bar.assistant.Error ?? bar.assistant.Progress;
        public List<string> History => bar.assistant.Previous;
    }
}

sealed class BarSpeech : ISessionSpeech
{
    public readonly Voice Voice;
    public BarSpeech(Voice voice) { Voice = voice; }
    public bool Playing => Voice.Playing;
    public bool Ready => Vault.Read(Voice.Account).Length != 0;
    public void Stop() => Voice.Stop();
    public void Queue(string text, SpeechSettings settings, CancellationToken cancel) => Voice.Queue(text, settings, cancel: cancel);
    public Task Listen(Func<bool> muted, Action<double> level, Action<string> heard, CancellationToken token) =>
        Speech.Listen(Program.Option("--voice-file"), muted, level, heard, token);
}

#if DEBUG
static class SessionChecks
{
    static async Task Until(Func<bool> done, int milliseconds = 3000)
    {
        var limit = Stopwatch.StartNew();
        while (!done() && limit.ElapsedMilliseconds < milliseconds) await Task.Delay(20);
    }

    [Check]
    static async Task BarsDrawOneSharedSession()
    {
        var bar = new Bar(new());
        try
        {
            bar.Open(expand:false);
            var session = bar.Session;
            Checks.Check(session.Assistants.Count == 1 && session.Workers.Count == 0 && !session.Running && !session.Listening,
                "A new bar draws the idle assistant of its own session");
            bar.Submit("Can you hear me?",true);
            Checks.Check(session.Reply?.Text == "Yes, I can hear you" && session.Current.Previous.Count == 2 &&
                bar.Reads == "Yes, I can hear you",
                "A spoken request is traced from the bar to a reply held by the session");
            bar.Submit("/demo");
            bar.Submit("Meanwhile, can you hear me?");
            await Task.Delay(100);
            Checks.Check(session.Workers.Count == 2 && bar.Team.Count == 2 && bar.Team[1].IsVisible && session.Running &&
                session.Selected == session.Workers[1] && bar.Team[1].Reads == "I can read your message" &&
                session.Workers[1].Previous.Count == 2,
                "A parallel request gets its own assistant and bar while the first keeps working");
            session.Submit("what are you working on");
            Checks.Check(session.Workers.Count == 3 && bar.Team.Count == 3 && session.Current.LocalOnlyReply &&
                session.Selected == session.Workers[2] && bar.Team[2].Reads.Contains("/demo"),
                "Asking what is running opens a local task list in its own bar");
            session.Submit("Stop the first task");
            Checks.Check(session.Workers[0].Status == WorkerStatus.Cancelled && !session.Running &&
                session.Selected == session.Workers[2] && bar.Team[1].Reads == "I can read your message",
                "Stopping the first task by name leaves the other assistants and their replies alone");
            var other = bar.Team[1];
            session.Submit("Emergency stop");
            await Task.Delay(50);
            Checks.Check(session.Workers.Count == 0 && bar.Team.Count == 1 && !session.Running && !other.IsVisible &&
                bar.Reads == "" && session.Current.Previous.Count == 0,
                "An emergency stop closes the other bars and clears the conversation");
        }
        finally
        {
            bar.Dispose();
            bar.Hide();
        }
    }

    [Check]
    static async Task EarlierTasksAreReviewedBeforeTheyAreShown()
    {
        var bar = new Bar(new());
        try
        {
            bar.Open(expand:false);
            var session = bar.Session;
            bar.Submit("Can you hear me?");
            bar.Submit("Show my task history");
            await Until(() => session.Pending != null);
            Checks.Check(session.Pending is { } asked && !asked.Message.Contains("hear me") && session.Reply == null &&
                bar.Team.Exists(agent => agent.Asking),
                "Earlier requests stay hidden while the bar asks to show them");
            session.Approve();
            await Until(() => session.Reply != null);
            Checks.Check(session.Reply?.Text.Contains("Can you hear me?") == true && session.Current.LocalOnlyReply &&
                session.Current.Previous.Count == 0 && !bar.Team.Exists(agent => agent.Asking),
                "Allowing once shows the history and keeps it out of the conversation");
            bar.Submit("Show my task history");
            await Until(() => session.Pending != null);
            var waiting = session.PendingWorker;
            session.DenyReview();
            await Until(() => waiting?.Running == false);
            Checks.Check(session.Pending == null && waiting is { Status: WorkerStatus.Cancelled, Result: null },
                "Declining the review cancels the request and shows nothing");
        }
        finally
        {
            bar.Dispose();
            bar.Hide();
        }
    }
}

partial class Bar
{
    public string Reads => answer.Words;
    public bool Asking => review.IsVisible;
    public List<Bar> Team => agents;
}
#endif
