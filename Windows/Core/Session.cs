namespace Airglide;

sealed class VoiceMeter
{
    double level;
    public event Action? Changed;
    public double Level
    {
        get => level;
        set { level = value; Changed?.Invoke(); }
    }
}

/// A piece of desktop work chosen for a request. It runs for one worker, reports what it
/// is doing through the worker's progress and stops at the next safe boundary when cancelled.
delegate Task<Result> SessionWork(Worker worker, CancellationToken token);

/// The desktop as the session uses it. Each member that takes a request returns nothing
/// when the request is not of that kind, so the session keeps the order of decisions.
interface ISessionDesktop
{
    /// The display the assistants are on, in pixels.
    CGSize Size { get; }
    /// The name of the app in front, for rules that apply to one app.
    string? ActiveApp { get; }
    /// True when the app was started to edit one movie.
    bool MovieMode { get; }
    SessionWork OnSide(string prompt, Reply? last, Profile? profile, DesktopDisplay display);
    SessionWork? Direct(string prompt, out bool calculation);
    SessionWork? Named(string prompt, Profile? profile);
    SessionWork? OpenApp(string prompt);
    SessionWork? Edit(string prompt);
    SessionWork Run(Profile profile, string prompt, Reply? last);
    /// Returns false when the front window was already in that state.
    bool SetFullScreen(bool enabled);
    /// The window in front, and a control in it, as an approval is given for them.
    TargetFingerprint Fingerprint(string? controlName = null, CGRect? controlFrame = null);
    /// The front app and what Airglide may do, for the review policy.
    ReviewContext ReviewContext(string prompt, Profile? profile, TargetFingerprint target, bool automatic);
}

/// Owns the request pipeline and everything the assistants share: the team, the status,
/// listening, the pending review, the models, the rules and the one input lane. The bar
/// windows only draw it.
sealed class Session
{
    WorkerCoordinator team = new();
    Worker Standby => team.Standby;
    public Worker Current => team.Current;
    public IReadOnlyList<Worker> Assistants => team.Assistants;
    public string Draft
    {
        get => Current.Draft;
        set => Current.Draft = value;
    }
    public Reply? Reply => Selected?.Result;
    string status = "";
    public string Status
    {
        get => status;
        set { status = value; Publish(); }
    }
    public IReadOnlyList<Worker> Workers => team.Workers;
    public Worker? Selected => team.Selected;
    public Worker? PendingWorker { get; private set; }
    readonly WorkLane inputLane = new();
    public WorkLane InputLane => inputLane;
    public bool Running => team.Workers.Any(worker => worker.Running);
    public bool Listening { get; private set; }
    public bool Compact { get; private set; } = true;
    public VoiceMeter Meter { get; } = new();
    public Step? Pending { get; private set; }
    readonly SpeechOutput narration;
    public SpeechOutput Narration => narration;
    public SpeechSettings Output => narration.Settings;
    public bool Speaking => narration.Speaking;
    public bool Synthesizing => narration.Synthesizing;
    public Action OpenVoice = () => { };
    public Preferences Models { get; }
    Profile? launchSettings;
    public Profile? LaunchSettings
    {
        get => launchSettings;
        set { launchSettings = value; Publish(); }
    }
    /// The model in use, or nothing for local commands only.
    public Profile? Settings => LaunchSettings ?? Models.Active;
    public string ModelTitle => Settings?.Title ?? Profile.Offline.Title;
    public Action OpenSettings = () => { };
    public Action FocusBar = () => { };
    public Action ReleaseBar = () => { };
    public Action UpdatePanels = () => { };
    public ISessionDesktop Desktop { get; }
    /// The display the bars are on. Requests for the other screen are resolved against it.
    public DesktopDisplay Display { get; set; }
    /// The displays to choose from. Tests set it; otherwise the system is asked each time.
    public DisplayTopology? Topology;
    readonly Dictation speech;
    readonly SoundMonitor sounds;
    readonly Dictionary<Guid, EventTriggerEngine> audioTriggers = new();
    public RuleStore RuleStore { get; }
    public IReadOnlyList<Rule> Rules { get; private set; }
    public Action OpenRules = () => { };
    readonly Dictionary<Guid, Rule> sourceRules = new();

    // What the session keeps for one worker beside its task state.
    sealed class Extras
    {
        public readonly UsageAllowanceTracker Allowance = new();
        public TaskCompletionSource<UsageRecoveryAction>? UsageResume;
    }
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<Worker, Extras> extras = new();
    /// How much of the provider's allowance this worker has seen used.
    public UsageAllowanceTracker Allowance(Worker worker) => extras.GetOrCreateValue(worker).Allowance;
    /// True while the worker waits for the person to continue after a usage warning.
    public bool UsagePaused(Worker worker) => extras.TryGetValue(worker, out var kept) && kept.UsageResume != null;
    /// Continues a worker that paused on a usage warning. Returns false when none is waiting.
    public bool ResumeUsage(Worker worker, UsageRecoveryAction action) =>
        extras.TryGetValue(worker, out var kept) && kept.UsageResume?.TrySetResult(action) == true;
    DateTimeOffset nextAppTrigger = DateTimeOffset.MinValue;
    readonly LocalSpeech localSpeech;
    DateTimeOffset lastSound;
    CancellationTokenSource? voiceTask, silence;
    Guid voiceTurn = Guid.NewGuid();
    string partial = "";
    readonly HumanTakeoverMonitor takeover = new();
    readonly ReviewGate reviewGate = new();
    public ReviewGate ReviewGate => reviewGate;

    /// Raised after anything the bars show has changed.
    public event Action? Changed;
    /// The time, and the wait between the steps of the preview. Tests replace them.
    public Func<DateTimeOffset> Now = () => DateTimeOffset.Now;
    public Func<int, CancellationToken, Task> Sleep = Task.Delay;
    /// Seconds on a clock that never goes back, for telling repeated sounds apart.
    public Func<double> Uptime = () => Environment.TickCount64 / 1000.0;

    public Session(ISessionDesktop desktop, Dictation speech, Preferences? models = null, UserDefaults? ruleDefaults = null,
        SoundMonitor? sounds = null, SpeechOutput? narration = null, LocalSpeech? localSpeech = null)
    {
        Desktop = desktop;
        this.speech = speech;
        this.sounds = sounds ?? new SoundMonitor();
        this.narration = narration ?? new SpeechOutput();
        this.localSpeech = localSpeech ?? new LocalSpeech();
        Models = models ?? Preferences.Load();
        RuleStore = new RuleStore(ruleDefaults ?? UserDefaults.Standard);
        Rules = RuleStore.Rules.ToList();
        lastSound = Now();
        this.narration.Changed += Publish;
        this.narration.OnError = message => Status = "Voice · " + message;
        this.narration.OnLevel = level => Meter.Level = level;
        this.narration.OnListeningGateChange = GateMicrophone;
    }

    void Publish() => Changed?.Invoke();

    public void SaveRule(Rule rule)
    {
        var saved = RuleStore.Save(rule);
        RefreshRules("Saved · " + saved.Summary);
    }

    public void RemoveRule(Rule rule)
    {
        RuleStore.Remove(rule.Id);
        RefreshRules("Removed · " + rule.Summary);
    }

    void RefreshRules(string message)
    {
        Rules = RuleStore.Rules.ToList();
        foreach (var id in audioTriggers.Keys.Where(id => !Rules.Any(rule => rule.Id == id && rule.Enabled)).ToArray())
            audioTriggers.Remove(id);
        foreach (var worker in Workers.Where(worker => worker.Running).ToArray())
            if (sourceRules.TryGetValue(worker.Id, out var source) && !Rules.Contains(source)) CancelTask(worker);
        Status = message;
        ListenForSounds();
    }

    void ChangeRule(RuleDirective directive)
    {
        static string Names(IReadOnlyList<Rule> items) => string.Join(", ", items.Select(item => item.Summary));
        switch (RuleStore.Apply(directive))
        {
            case RuleDirectiveResult.Saved saved: RefreshRules("Saved · " + saved.Rule.Summary); break;
            case RuleDirectiveResult.Replaced replaced: RefreshRules("Saved · " + replaced.Rule.Summary); break;
            case RuleDirectiveResult.SavedSpeechMarker: RefreshRules("Speech marker saved"); break;
            case RuleDirectiveResult.RepositionedMarker: RefreshRules("Speech marker moved"); break;
            case RuleDirectiveResult.Paused paused: RefreshRules("Paused · " + Names(paused.Rules)); break;
            case RuleDirectiveResult.Resumed resumed: RefreshRules("Resumed · " + Names(resumed.Rules)); break;
            case RuleDirectiveResult.Deleted deleted: RefreshRules("Removed · " + Names(deleted.Rules)); break;
            case RuleDirectiveResult.StoppedMarkers: RefreshRules("Speech markers stopped"); break;
            case RuleDirectiveResult.ClearedSessionRules: RefreshRules("Session rules cleared"); break;
            case RuleDirectiveResult.MemoryUpdated memory: Status = memory.Message; break;
            default: OpenRules(); break;
        }
    }

    void ListenForSounds()
    {
        var watched = Rules.Where(rule => rule.Enabled && rule.Trigger is RuleTrigger.Sound)
            .Select(rule => AudioCueKind.From(((RuleTrigger.Sound)rule.Trigger).Cue)).Distinct().ToList();
        if (!Listening || Speaking || watched.Count == 0) { sounds.Stop(); return; }
        sounds.Start(watched, HeardEvent,
            () => Status = "Sound recognition unavailable. Restart listening to retry.");
    }

    public void HeardSound(SoundCue cue) =>
        HeardEvent(new AudioTriggerEvent(AudioCueKind.From(cue), 1, SignalCertainty.High, Uptime()));

    public void HeardEvent(AudioTriggerEvent heard)
    {
        if (!Listening || Speaking || Synthesizing || Pending != null || heard.Cue.SoundCue is not { } cue) return;
        RuleStore.FireSimultaneousTriggers(new RuleTrigger.Sound(cue), Desktop.ActiveApp, rule =>
        {
            if (!audioTriggers.TryGetValue(rule.Id, out var engine)) audioTriggers[rule.Id] = engine = new EventTriggerEngine();
            engine.Sync(new[] { rule });
            double now = Uptime();
            if (engine.Evaluate(new TriggerSignal.Audio(heard), now: now) is not TriggerDispatchDecision.Fire fire) return;
            if (fire.RequiresReview)
            {
                // Never treat a noise as authorization to start a consequential workflow.
                engine.DenyPending(heard.Id, now);
                if (Draft.Length == 0) Draft = rule.Task;
                Status = "Review the sound shortcut and submit it to continue.";
            }
            else if (NativeRuleAction.From(rule.Task) is { } action) PerformRuleAction(action);
            else RunRequest(rule.Task, true, rule);
        });
    }

    public void ActivatedApp(string name, string? bundle)
    {
        // An app launched by an automation shouldn't start a chain of switches.
        if (!Compact || Running || Pending != null || Now() < nextAppTrigger) return;
        if (Trigger(new RuleTrigger.Application(name), true)) return;
        if (bundle != null) Trigger(new RuleTrigger.Application(bundle), true);
    }

    bool Trigger(RuleTrigger trigger, bool spoken)
    {
        var matches = RuleStore.FireSimultaneousTriggers(trigger, Desktop.ActiveApp, rule =>
        {
            if (trigger is RuleTrigger.Application) nextAppTrigger = Now() + TimeSpan.FromSeconds(1);
            if (NativeRuleAction.From(rule.Task) is { } action) PerformRuleAction(action);
            else RunRequest(rule.Task, spoken, rule);
        });
        return matches.Count != 0;
    }

    void PerformRuleAction(NativeRuleAction action)
    {
        if (action == NativeRuleAction.Stop) StopVoice();
        else if (action == NativeRuleAction.Dismiss) DismissReply(Current);
        else
        {
            if (inputLane.Occupied || takeover.ExplicitHumanControl) { Status = "Desktop busy · try again"; return; }
            try
            {
                bool enter = action == NativeRuleAction.Enter;
                if (Desktop.SetFullScreen(enter))
                {
                    inputLane.DidChangeDesktop();
                    Status = "";
                }
                else Status = enter ? "Already in full screen" : "Already windowed";
            }
            catch (Exception e) { Status = e.Message; }
        }
    }

    public void SwitchModel(Profile? profile)
    {
        try
        {
            Models.Select(profile ?? Profile.Offline);
            ApplyModels();
        }
        catch (Exception e) { Status = e.Message; }
    }

    /// Starts over with the models as they were just saved, keeping what was being typed.
    public void ApplyModels()
    {
        string input = Draft;
        ResetContext();
        Draft = input;
        LaunchSettings = null;
    }

    public bool Active => Running || Listening || Speaking || Synthesizing;

    public void Expand()
    {
        Compact = false;
        FocusBar();
        Publish();
    }

    public void Fold()
    {
        Compact = true;
        ReleaseBar();
        Publish();
    }

    public void Stop()
    {
        StopVoice();
        SilenceReply();
        team.StopAll(inputLane: inputLane);
        team = new WorkerCoordinator();
        sourceRules.Clear();
        UpdatePanels();
        ResolveApproval(false);
        Draft = "";
        Status = "";
        Fold();
    }

    public void Approve() => ResolveApproval(true);

    public void DenyReview()
    {
        if (PendingWorker is { } worker) CancelTask(worker);
    }

    // All requests hold the input lane until the decision and the target recheck.
    async Task Confirm(Step step, Worker worker, CancellationToken token, string? controlName = null,
        CGRect? controlFrame = null, bool required = false)
    {
        token.ThrowIfCancellationRequested();
        if (takeover.ExplicitHumanControl)
            throw new UserIssue("You have control. Say “go ahead and take control” to resume.");
        bool automatic = !required && UserDefaults.Standard.Bool(AccessSetup.AutomaticKey);
        TargetFingerprint Target() => Desktop.Fingerprint(controlName, controlFrame);
        ReviewRequest request;
        if (step.Input)
        {
            var context = Desktop.ReviewContext(worker.Title, Settings, Target(), automatic);
            switch (ReviewPolicy.Evaluate(step, controlName, context))
            {
                case ReviewDecision.Allow: return;
                case ReviewDecision.MissingConsent missing: throw new UserIssue(missing.Message);
                case ReviewDecision.Block block: throw new UserIssue(block.Message);
                case ReviewDecision.RequireReview needed: request = needed.Request; break;
                default: throw new UserIssue("Review dismissed.");
            }
        }
        else
        {
            if (automatic) return;
            string label = ReviewPolicy.Label(step);
            request = new ReviewRequest(ConsequenceCategory.SystemOrExportEffect, "Review action", label, label,
                DataBoundaryNotice.ActionableReview(provider: Settings?.Kind ?? ReviewPolicy.Demo),
                TargetFingerprint: Target());
        }
        worker.SetStatus(WorkerStatus.WaitingForApproval, "Needs approval");
        PendingWorker = worker;
        Pending = new Step("done", request.ActionLabel, step.X, step.Y);
        Publish();
        ApprovalResolution resolution;
        try { resolution = await reviewGate.RequestApproval(request, worker.Id, token); }
        finally
        {
            if (PendingWorker == worker)
            {
                PendingWorker = null;
                Pending = null;
            }
            Publish();
        }
        token.ThrowIfCancellationRequested();
        if (resolution is not ApprovalResolution.Approved approved) throw new UserIssue("Review dismissed.");
        reviewGate.Consume(approved.Ticket, Target());
        worker.SetStatus(WorkerStatus.Running, "Approved once");
        takeover.ResumeAssistantControl();
    }

    void ResolveApproval(bool accepted)
    {
        if (reviewGate.ActiveRequest is { } request)
            reviewGate.Resolve(request.Id, accepted ? new ReviewResolutionInput.ExplicitApprove(ApprovalSource.ButtonClick)
                : new ReviewResolutionInput.Cancel());
        Pending = null;
        PendingWorker = null;
        Publish();
    }

    /// Starts listening, or stops if it already is.
    public void ToggleMic()
    {
        if (Listening) { StopVoice(); return; }
        SilenceReply();
        status = "";
        Listening = true;
        ListenForSounds();
        Fold();
        if (CommandLine.Value("--whisper") is { } model)
        {
            Status = "Preparing speech";
            var run = voiceTask = new CancellationTokenSource();
            _ = ListenLocally(model, run.Token);
            return;
        }
        StartDictation();
    }

    async Task ListenLocally(string model, CancellationToken token)
    {
        try
        {
            // Resolve model access and first-launch checks before starting the audio clock.
            await LocalSpeech.Transcribe(new float[16000], 16000, model, token);
            token.ThrowIfCancellationRequested();
            Status = "";
            await localSpeech.Start(model, CommandLine.Value("--voice-file"), sounds, VoiceCommand, UpdateLevel,
                VoiceError, StopVoice, token);
        }
        catch (Exception e)
        {
            if (!token.IsCancellationRequested) VoiceError(e.Message);
        }
    }

    void StartDictation(bool afterIdle = false)
    {
        voiceTask?.Cancel();
        var turn = voiceTurn = Guid.NewGuid();
        var run = voiceTask = new CancellationTokenSource();
        _ = Dictate(turn, afterIdle, run.Token);
    }

    async Task Dictate(Guid turn, bool afterIdle, CancellationToken token)
    {
        try
        {
            if (afterIdle) await Sleep(150, token);
            token.ThrowIfCancellationRequested();
            if (!Listening || Speaking) return;
            await speech.Start((words, final) =>
            {
                if (voiceTurn == turn) Heard(words, final);
            }, level =>
            {
                if (voiceTurn == turn) UpdateLevel(level);
            }, message =>
            {
                if (voiceTurn == turn) VoiceError(message);
            }, token);
            // Renew an idle recognition task without disturbing a live utterance.
            await Sleep(45000, token);
            while (partial.Length != 0 || Now() < lastSound + TimeSpan.FromSeconds(1)) await Sleep(1000, token);
            if (Listening && !Speaking && !token.IsCancellationRequested) StartDictation();
        }
        catch (Exception e)
        {
            if (!token.IsCancellationRequested) VoiceError(e.Message);
        }
    }

    void UpdateLevel(double input)
    {
        if (input > 0.08) lastSound = Now();
        double level = Meter.Level;
        double next = level + (input - level) * (input > level ? 0.48 : 0.16);
        if (Math.Abs(next - level) > 0.002) Meter.Level = next;
    }

    void Heard(string words, bool final)
    {
        if (!Listening || Speaking) return;
        if (string.IsNullOrWhiteSpace(words))
        {
            if (final && partial.Length == 0) StartDictation(afterIdle: true);
            return;
        }
        if (!final && words == partial) return;
        partial = words;
        if (!Running && Reply == null) Status = words;
        silence?.Cancel();
        var wait = silence = new CancellationTokenSource();
        _ = Settle(words, final, wait.Token);
    }

    // A hypothesis becomes a request once the room has been quiet for a moment.
    async Task Settle(string words, bool final, CancellationToken token)
    {
        if (!final)
        {
            try
            {
                await Sleep(150, token);
                while (lastSound + TimeSpan.FromMilliseconds(360) - Now() is { } quiet && quiet > TimeSpan.Zero)
                    await Sleep(Math.Max(1, (int)quiet.TotalMilliseconds), token);
            }
            catch (OperationCanceledException) { return; }
        }
        if (token.IsCancellationRequested) return;
        partial = "";
        VoiceCommand(words);
        if (Listening) StartDictation();
    }

    void VoiceCommand(string words)
    {
        if (narration.ShouldIgnoreHeardInput(words)) return;
        string normalized = TrimPunctuation(words.ToLowerInvariant(), false);
        if (normalized is "stop listening" or "停止监听" or "停止聆听") { StopVoice(); return; }
        if (normalized is "stop" or "disconnect" or "停止" or "取消") { Stop(); return; }
        Submit(words, true);
    }

    void VoiceError(string message)
    {
        StopVoice();
        Status = message;
    }

    public void StopVoice()
    {
        voiceTurn = Guid.NewGuid();
        sounds.Stop();
        partial = "";
        voiceTask?.Cancel();
        silence?.Cancel();
        speech.Stop();
        localSpeech.Stop();
        if (Listening) status = "";
        Listening = false;
        Meter.Level = 0;
        Publish();
    }

    static string TrimPunctuation(string text, bool whitespace)
    {
        bool Cut(char c) => char.IsPunctuation(c) || whitespace && char.IsWhiteSpace(c);
        int start = 0, end = text.Length;
        while (start < end && Cut(text[start])) start++;
        while (end > start && Cut(text[end - 1])) end--;
        return text[start..end];
    }

    public void Submit(string input, bool spoken = false)
    {
        if (string.IsNullOrWhiteSpace(input)) return;
        if (!spoken)
        {
            if (Listening)
            {
                speech.NotifyTypedInput(input);
                localSpeech.NotifyTypedInput(input);
            }
            // A typed correction supersedes a recognition hypothesis still
            // waiting for silence. Its late final must never execute too.
            if (Listening && partial.Length != 0)
            {
                silence?.Cancel();
                partial = "";
                StartDictation();
            }
            Draft = "";
            Fold();
        }
        Status = "";
        if (HandleSessionCommand(input)) return;
        if (RuleDirective.Parse(input) is { } command)
        {
            ChangeRule(command);
            return;
        }
        if (spoken && RuleStore.Markers.Rules.Count != 0)
        {
            var hits = RuleStore.Markers.Evaluate(new SpeechUtterance(input, "me", true));
            if (hits.Count != 0)
            {
                Status = string.Join(" · ", hits.Select(hit => hit.BadgeText));
                return;
            }
        }
        if (Rules.Count != 0 && Trigger(new RuleTrigger.Phrase(input), spoken)) return;
        RunRequest(input, spoken);
    }

    bool HandleSessionCommand(string input)
    {
        string text = TrimPunctuation(input.ToLowerInvariant(), true);
        if (text is "read that aloud" or "read it aloud" or "read last reply")
        {
            if (Reply is not { } reply) { Status = "Choose a reply first."; return true; }
            if (!narration.SpeakSelected(reply.Text)) OpenVoice();
            return true;
        }
        if (TaskListQuery.Parse(input) is { } query)
        {
            var snapshot = team.Snapshot();
            if (query == TaskListQuery.FullHistory && snapshot.Historical.Count != 0)
            {
                RunRequest("In parallel, task history", false, history: snapshot);
                return true;
            }
            var report = team.SpawnWorker(select: false);
            report.Title = "Tasks";
            report.LocalOnlyReply = true;
            report.Result = new Reply(snapshot.FormattedReport(query == TaskListQuery.FullHistory));
            UpdatePanels();
            Select(report);
            return true;
        }
        if (text is "stop" or "disconnect" or "emergency stop") { Stop(); return true; }
        if (text is "listen in mandarin" or "listen in english" or "用英语听" or "用中文听")
        {
            bool chinese = text.Contains("mandarin") || text.Contains("中文");
            var locale = new Locale(chinese ? "zh-CN" : "en-US");
            speech.SetLocale(locale);
            localSpeech.SetLocale(locale);
            Status = chinese ? "普通话" : "English";
            return true;
        }
        if (text == "go ahead and take control")
        {
            takeover.ResumeAssistantControl();
            Status = "Ready for your next request";
            return true;
        }
        int index = Array.FindIndex(new[] { "first", "second", "third", "fourth" }, ordinal =>
            text == "stop the " + ordinal || text == "stop the " + ordinal + " task" || text == "cancel the " + ordinal + " task");
        if (index >= 0)
        {
            if (index >= Workers.Count) { Status = "No such task."; return true; }
            CancelTask(Workers[index]);
            return true;
        }
        var interruption = Interruption.Parse(input);
        switch (interruption)
        {
            case null: return false;
            case Interruption.EndVoice:
                StopVoice();
                SilenceReply();
                break;
            case Interruption.EmergencyStop: Stop(); break;
            case Interruption.Pause or Interruption.HandBack or Interruption.StopAll:
                if (interruption is Interruption.HandBack) takeover.MarkHumanControl();
                SilenceReply();
                foreach (var worker in Workers.Where(worker => worker.Running).ToArray()) CancelTask(worker);
                Status = "Stopped desktop work. Send a new request to continue.";
                break;
            case Interruption.StopTask stop:
                if (stop.Target is { } target)
                {
                    var matches = Workers.Where(worker => worker.Running &&
                        worker.Title.Contains(target, StringComparison.CurrentCultureIgnoreCase)).ToList();
                    if (matches.Count != 1)
                    {
                        Status = "Select the task you want to stop.";
                        return true;
                    }
                    CancelTask(matches[0]);
                }
                else if (Selected is { } selected) CancelTask(selected);
                break;
            case Interruption.ContextCheck:
                var previous = Current.Previous;
                Status = previous.Count >= 2 ? "Last request · " + previous[^2]
                    : "I don’t have a prior turn here. Please restate the task.";
                break;
        }
        return true;
    }

    /// Stops one task at its next safe boundary and leaves the others alone.
    public void CancelTask(Worker worker)
    {
        if (PendingWorker == worker) ResolveApproval(false);
        if (Selected == worker) SilenceReply();
        team.CancelWorker(worker.Id, "Stopped by user", inputLane);
        worker.Progress = "Stopped";
        Publish();
    }

    static readonly Regex correction = new(@"(?i)^(?:actually\b|no,|instead\b|wait,|correction\b|i meant\b|不要|改成)[,:\s]*");

    void RunRequest(string input, bool spoken, Rule? sourceRule = null, TaskOverviewSnapshot? history = null)
    {
        var request = new Assignment(input);
        string goal = request.Prompt;
        if (!request.Parallel && Selected is { Running: true } interrupted && correction.Match(goal) is { Success: true } prefix)
        {
            string previousGoal = interrupted.Title;
            CancelTask(interrupted);
            interrupted.Previous.Add("Interrupted request: " + Prefix(previousGoal));
            goal = goal[prefix.Length..];
        }
        var placement = new DisplayRequest(goal);
        bool secondary = placement.Secondary;
        string prompt = placement.Prompt;
        if (prompt.Length == 0)
        {
            if (secondary) Status = "What should I open on the other screen?";
            return;
        }
        if (!Running) SilenceReply();
        Status = "";
        bool preview = prompt.ToLowerInvariant() == "/demo";

        if (!secondary && !request.Parallel && Reply is { } shown && LocalEdit(prompt) is { } edited)
        {
            if (edited.dismiss) DismissReply(Current);
            else
            {
                Current.ClearCursor();
                Current.Result = shown with { Style = shown.Style.Apply(edited.style!) };
            }
            return;
        }
        string check = TrimPunctuation(prompt.ToLowerInvariant(), false);
        bool hearingCheck = check is "can you hear me" or "hey airglide, can you hear me" or "hey airglide can you hear me"
            || request.Parallel && check == "hear me";
        DesktopDisplay? sideDisplay = null;
        if (secondary)
        {
            try { sideDisplay = DisplayRequest.ResolveSecondary(Display, Topology, placement.Preference).Display; }
            catch (Exception e)
            {
                Status = e.Message;
                return;
            }
        }
        var config = Settings;
        bool calculation = false;
        var direct = preview ? null : Desktop.Direct(prompt, out calculation);
        bool local = config == null || config.Kind == Profile.Tools;
        // A named local press needs no screenshot. A guide-only profile must still
        // review the exact control before any input.
        var click = secondary || preview ? null : Desktop.Named(prompt, config);
        ConversationTool? tool = history != null ? new ConversationTool.History(history) : null;
        // An explicit app name is a local request. It needs neither a screenshot
        // nor a model's permission to synthesize keyboard input.
        var target = !secondary && !preview && tool == null && direct == null && click == null ? Desktop.OpenApp(prompt) : null;
        var movie = tool == null && !secondary && !preview && !hearingCheck && target == null && direct == null && click == null
            ? Desktop.Edit(prompt) : null;
        bool movieMode = movie != null || local && Desktop.MovieMode && tool == null && !secondary && !preview &&
            !hearingCheck && target == null && direct == null && click == null;
        if (config == null && !(hearingCheck || secondary || preview || movieMode || tool != null ||
            direct != null || target != null || click != null))
        {
            Status = "Choose a model in Settings to continue.";
            if (!spoken)
            {
                Draft = prompt;
                OpenSettings();
            }
            return;
        }

        if (movieMode && !request.Parallel && Selected is { Editing: true, Running: true } editor)
        {
            editor.FollowUps.Add(prompt);
            return;
        }

        Worker worker;
        if (!request.Parallel && Selected is { Running: false } idle) worker = idle;
        else
        {
            worker = team.SpawnWorker(request.Parallel ? null : Selected, select: false);
            UpdatePanels();
        }
        var last = worker.LocalOnlyReply ? null : worker.Result ?? (secondary && !Current.LocalOnlyReply ? Reply : null);
        worker.LocalOnlyReply = false;
        if (secondary && !Compact) Fold();
        if (!Compact && worker != Selected) Fold();
        team.Select(worker);
        worker.ClearCursor();
        ulong generation = worker.BeginTask(prompt);
        if (sourceRule != null) sourceRules[worker.Id] = sourceRule;
        else sourceRules.Remove(worker.Id);
        worker.Editing = movieMode;
        if (hearingCheck && !secondary)
        {
            Finish(worker, new(spoken ? "Yes, I can hear you" : "I can read your message"), null);
            return;
        }

        var begin = new TaskCompletionSource();
        worker.Task = WorkerTask.Run(async token =>
        {
            await begin.Task;
            try
            {
                Result step;
                if (sideDisplay is { } side)
                {
                    worker.Progress = "Working on other screen";
                    step = await Desktop.OnSide(prompt, last, config, side)(worker, token);
                }
                else if (preview) step = await Preview(worker, token);
                else if (tool != null) step = await PerformTool(tool, worker, token);
                else if (click != null) step = await click(worker, token);
                else if (target != null) step = await target(worker, token);
                else if (!local && calculation && direct != null) step = await direct(worker, token);
                else if (local) step = await RunTool(worker, config, last, token);
                else if (direct != null) step = await direct(worker, token);
                else step = await Desktop.Run(config!, worker.Title, last)(worker, token);
                token.ThrowIfCancellationRequested();
                if (!worker.IsCurrent(generation)) return;
                if (tool is ConversationTool.History)
                {
                    // Keep private history out of model context and synthesized speech.
                    worker.LocalOnlyReply = true;
                    worker.Complete(new Reply(step.Message) { Style = new ReplyStyle().Apply(step.Style ?? new()) }, generation, "");
                    Publish();
                }
                else Finish(worker, step, last);
            }
            catch (Exception e)
            {
                if (token.IsCancellationRequested || !worker.Fail(e.Message, generation)) return;
                if (Selected == worker)
                {
                    Status = e.Message;
                    if (worker.Draft.Length == 0) worker.Draft = prompt;
                }
                Publish();
            }
        });
        begin.SetResult();
    }

    /// Reads the limits a provider reported with a response. Past the warning threshold the
    /// worker pauses here, before the response is interpreted, until the person continues.
    public async Task HandleUsage(ProviderLimitMetadata metadata, Worker worker, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var kept = extras.GetOrCreateValue(worker);
        var tracker = kept.Allowance;
        if (metadata.HighestReportedUsage is { } usage && usage.Percent < 50 &&
            tracker.Snapshots.TryGetValue(usage.Bucket, out var previous) && previous.UsagePercent >= 50)
            tracker.RecordReset(usage.Bucket);
        // Failed requests surface the provider's retry or billing instructions through the client.
        if (metadata.StatusCode is < 200 or > 299)
        {
            if (metadata.StatusCode == 402 || metadata.IsQuotaExhaustedCode) StopVoice();
            return;
        }
        var result = tracker.Ingest(metadata, worker.Draft, Listening);
        if (result?.Kind != ProviderLimitState.StateKind.ThresholdPaused || tracker.ActivePause is not { } pause)
        {
            if (tracker.ActiveNotice is { } notice)
            {
                worker.Progress = notice.Message;
                tracker.ClearNotice();
            }
            return;
        }
        StopVoice();
        ulong generation = worker.Generation;
        var resume = new TaskCompletionSource<UsageRecoveryAction>(TaskCreationOptions.RunContinuationsAsynchronously);
        kept.UsageResume = resume;
        worker.SetStatus(WorkerStatus.Paused, $"{pause.Bucket.RawValue} at {pause.UsagePercent}% · Paused");
        Publish();
        // A worker that is stopped or redirected while it waits never resumes.
        void Watch() { if (!worker.IsCurrent(generation)) resume.TrySetCanceled(); }
        worker.Changed += Watch;
        try
        {
            // Suspend before interpreting the response. Continuing must never replay a request.
            var action = await resume.Task.WaitAsync(token);
            if (!worker.IsCurrent(generation) || tracker.Recover(action) is not UsageRecoveryOutcome.Resumed resumed)
                throw new OperationCanceledException();
            token.ThrowIfCancellationRequested();
            if (worker.Draft.Length == 0) worker.Draft = resumed.Draft;
            worker.SetStatus(WorkerStatus.Running, "Working");
            if (resumed.ResumeListening && !Listening) ToggleMic();
        }
        finally
        {
            worker.Changed -= Watch;
            kept.UsageResume = null;
            tracker.Recover(UsageRecoveryAction.ContinueWork);
            Publish();
        }
    }

    static string Prefix(string text) => text.Length > 800 ? text[..800] : text;

    // The local wording that restyles or dismisses the reply on screen.
    static (bool dismiss, ReplyStyle? style)? LocalEdit(string prompt)
    {
        string words = Regex.Replace(prompt.ToLowerInvariant(), @"[,!?]", "").Trim(' ', '.');
        if (Regex.IsMatch(words, @"^(?:(?:okay|ok|nice|um|please)[. ]+)*(get rid of that|dismiss( it| that)?|clear( it| that)?|remove (it|that))$"))
            return (true, null);
        return ReplyStyle.Edit(words) is { } style ? (false, style) : null;
    }

    async Task<Result> Preview(Worker worker, CancellationToken token)
    {
        await Sleep(550, token);
        worker.Fly(new("highlight", "Start menu", .005, .948, .052, .05), Desktop.Size);
        await Sleep(3200, token);
        return new("Ready when you are");
    }

    Task<Result> PerformTool(ConversationTool tool, Worker worker, CancellationToken token) =>
        inputLane.Run(worker.Id, async () =>
        {
            if (takeover.ExplicitHumanControl) throw new UserIssue("You have control.");
            if (tool.Review is { } label)
                await Confirm(new("done", label + " · " + worker.Title), worker, token, required: true);
            return tool.Perform(worker.Title, worker);
        }, token);

    public void Select(Worker worker)
    {
        if (!Workers.Contains(worker) || Selected == worker) return;
        if (!Compact) Fold();
        team.Select(worker);
        Status = worker.Error ?? "";
    }

    public void Remove(Worker worker)
    {
        if (Selected == worker)
        {
            Fold();
            SilenceReply();
            status = "";
        }
        if (PendingWorker == worker) ResolveApproval(false);
        team.RemoveWorker(worker.Id, inputLane: inputLane);
        sourceRules.Remove(worker.Id);
        UpdatePanels();
        Publish();
    }

    void Finish(Worker worker, Result step, Reply? last)
    {
        var answer = new Reply(step.Message.Length == 0 ? "Done" : step.Message)
            { Style = new ReplyStyle().Apply(step.Style ?? new()) };
        worker.Result = answer;
        if (Selected == worker) narration.SpeakReply(answer.Text);
        worker.Complete(worker.Result, worker.Generation, "");
        worker.Previous = worker.Previous.Append(Prefix(worker.Title)).Append(Prefix(answer.Text)).TakeLast(6).ToList();
        if (Selected == worker) status = "";
        Publish();
    }

    async Task<Result> RunTool(Worker worker, Profile? config, Reply? last, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            string prompt = worker.Title;
            Result message;
            if (Desktop.Edit(prompt) is { } edit) message = await edit(worker, token);
            else if (Desktop.Direct(prompt, out _) is { } native) message = await native(worker, token);
            else if (config != null) message = await Desktop.Run(config, prompt, last)(worker, token);
            else throw new UserIssue("Choose a model in Settings to continue.");
            token.ThrowIfCancellationRequested();
            if (worker.FollowUps.Count == 0) return message;
            worker.Title = worker.FollowUps[0];
            worker.FollowUps.RemoveAt(0);
        }
    }

    public void DismissReply(Worker worker)
    {
        if (worker == Selected) SilenceReply();
        worker.ClearCursor();
        worker.Result = null;
    }

    public void ToggleOutput()
    {
        try { narration.ToggleOutput(openVoice: OpenVoice); }
        catch (Exception e) { Status = e.Message; }
    }

    public void SetOutput(SpeechSettings settings)
    {
        narration.Stop();
        narration.SetSettings(settings);
    }

    void SilenceReply() => narration.Stop();

    void GateMicrophone(bool gated)
    {
        if (!Listening) return;
        bool local = CommandLine.Value("--whisper") != null;
        if (gated)
        {
            sounds.Stop();
            silence?.Cancel();
            partial = "";
            if (local) localSpeech.MuteMicrophone(true);
            else
            {
                voiceTurn = Guid.NewGuid();
                voiceTask?.Cancel();
                speech.Stop();
            }
        }
        else
        {
            ListenForSounds();
            if (local) localSpeech.MuteMicrophone(false);
            else StartDictation();
        }
    }

    public void ResetContext() => Stop();
}
