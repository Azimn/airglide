namespace Airglide;

/// One assistant's request and reply as the session reads and writes them.
interface ISessionWorker
{
    string Prompt { get; set; }
    string Status { get; set; }
    string Reply { get; set; }
    ReplyStyle Style { get; set; }
    List<string> History { get; }
    CancellationTokenSource? Job { get; set; }
    bool Busy { get; }
    /// A new assistant that starts from this one's conversation.
    ISessionWorker Fork();
    /// Closes whatever this assistant opened on another display.
    void CloseSide();
}

/// A piece of desktop work chosen for a request. It reports what it is doing through
/// the first argument and stops at the next safe boundary when the token is cancelled.
delegate Task<Result> SessionWork(Action<string> progress, CancellationToken token);

/// The desktop as one assistant uses it. Each member that takes a request returns
/// nothing when the request is not of that kind, so the session keeps the order.
interface ISessionDesktop
{
    /// Removes the pointer, highlight or note this assistant is showing.
    void Clear();
    /// Draws guidance without sending input.
    void Show(Step step);
    SessionWork? OnSide(ISessionWorker worker, string prompt, string lastReply, Profile? profile);
    SessionWork? OpenApp(string prompt);
    SessionWork? Named(string prompt, Profile? profile);
    SessionWork? Edit(string words);
    SessionWork? Direct(ISessionWorker worker, string prompt);
    SessionWork Run(ISessionWorker worker, Profile profile, string prompt, string history, string reply, ReplyStyle style);
}

/// Listening and spoken replies.
interface ISessionSpeech
{
    /// True while a spoken reply is audible, so the microphone can ignore it.
    bool Playing { get; }
    /// False until a voice key is saved.
    bool Ready { get; }
    void Stop();
    void Queue(string text, SpeechSettings settings, CancellationToken cancel);
    Task Listen(Func<bool> muted, Action<double> level, Action<string> heard, CancellationToken token);
}

/// The bar that draws one assistant.
interface ISessionView
{
    ISessionDesktop Desktop { get; }
    ISessionWorker NewWorker();
    /// Opens another bar for an assistant forked from this one.
    ISessionView Spawn(Session.Assistant assistant);
    void ClearDraft();
    void Fold();
    void Write(string words, ReplyStyle? style = null);
    void Level(double level);
    void Refresh();
    void Close();
    void OpenVoice();
}

/// Owns the request pipeline and everything the assistants share: the team, the
/// models, listening and spoken replies. The bar windows only draw it.
sealed class Session
{
    /// One assistant: its conversation, its model and the bar that shows it.
    public sealed class Assistant
    {
        internal Assistant(ISessionWorker worker, Profile? profile) { Worker = worker; Profile = profile; }
        public ISessionView View { get; internal set; } = null!;
        public ISessionWorker Worker { get; internal set; }
        public Profile? Profile { get; internal set; }
        public string Notice { get; set; } = "";
        /// The request being carried out, so a caller can wait for its result.
        public Task Task { get; internal set; } = Task.CompletedTask;
        internal CancellationTokenSource? Mic, Narration;
        public bool Listening => Mic != null;
    }

    readonly List<Assistant> team = new();
    readonly ISessionSpeech speech;
    readonly Profile? launch;
    /// Waits between the steps of the preview. Tests replace it so they never sleep.
    public Func<int, CancellationToken, Task> Sleep = Task.Delay;

    public Session(Preferences models, ISessionSpeech speech, Profile? launch = null)
    {
        Models = models;
        this.speech = speech;
        this.launch = launch;
    }

    public Preferences Models { get; }
    public ISessionSpeech Speech => speech;
    public IReadOnlyList<Assistant> Assistants => team;
    public Assistant Primary => team[0];
    public bool Running => team.Any(a => a.Worker.Busy);
    public bool Listening => team.Any(a => a.Listening);
    /// True while the whole session is being cleared, so views wait to rearrange.
    public bool Resetting { get; private set; }

    /// Adds the first assistant for the bar that owns the session.
    public Assistant Attach(ISessionView view)
    {
        var assistant = new Assistant(view.NewWorker(), launch ?? Models.Active) { View = view };
        team.Add(assistant);
        return assistant;
    }

    Assistant Fork(Assistant source)
    {
        var assistant = new Assistant(source.Worker.Fork(), source.Profile);
        team.Add(assistant);
        assistant.View = source.View.Spawn(assistant);
        return assistant;
    }

    /// Forgets an assistant whose bar has closed.
    public void Remove(Assistant assistant)
    {
        team.Remove(assistant);
        Reset(assistant);
    }

    public static (bool parallel, string text) Assignment(string request)
    {
        var clean = Regex.Replace(request, @"(?i)^(?:(?:hey|okay|ok|and)[,.\s]+)*(?:while (?:you(?:['’]re| are) (?:doing|working on)|you do|you work on) (?:that|this)|in parallel|meanwhile|also|at the same time|another task|new task|/parallel)\b[,.\s:–—-]*(?:(?:can|could|would) (?:you|u) (?:also )?)?", "");
        return clean.Length != 0 && clean != request ? (true, Regex.Replace(clean, @"(?i)[, ]+too[?!.]*$", "")) : (false, request);
    }

    public void Submit(Assistant assistant, string input, bool spoken = false)
    {
        var (parallel, prompt) = Assignment(input.Trim());
        if (prompt.Length == 0) return;
        if (!spoken)
        {
            assistant.View.ClearDraft();
            assistant.View.Fold();
        }
        assistant.Notice = "";
        string words = Regex.Replace(prompt.ToLowerInvariant(), @"[,!?]", "").Trim(' ', '.');
        if (spoken && words is "stop" or "stop listening" or "disconnect") { StopVoice(assistant); return; }
        if (parallel || assistant.Worker.Busy)
        {
            RunRequest(Fork(assistant), prompt, words, spoken, parallel);
            return;
        }
        if (assistant.Worker is { Reply.Length: > 0 } current)
        {
            if (Regex.IsMatch(words, @"^(?:(?:okay|ok|nice|um|please)[. ]+)*(get rid of that|dismiss( it| that)?|clear( it| that)?|remove (it|that))$"))
            {
                current.Reply = "";
                assistant.View.Write("");
                SilenceReply(assistant);
                assistant.View.Desktop.Clear();
                assistant.View.Refresh();
                return;
            }
            if (ReplyStyle.Edit(words) is ReplyStyle edit)
            {
                current.Style = current.Style.Apply(edit);
                assistant.View.Write(current.Reply, current.Style);
                assistant.View.Refresh();
                return;
            }
        }
        RunRequest(assistant, prompt, words, spoken, parallel);
    }

    void RunRequest(Assistant assistant, string prompt, string words, bool spoken, bool parallel) =>
        assistant.Task = Perform(assistant, prompt, words, spoken, parallel);

    async Task Perform(Assistant assistant, string prompt, string words, bool spoken, bool parallel)
    {
        SilenceReply(assistant);
        var view = assistant.View;
        var desktop = view.Desktop;
        desktop.Clear();
        var worker = assistant.Worker;
        var profile = assistant.Profile;
        string lastReply = worker.Reply;
        var lastStyle = worker.Style;
        var run = worker.Job = new();
        var token = run.Token;
        worker.Prompt = prompt;
        worker.Reply = "";
        worker.Status = "Working";
        view.Write("");
        view.Refresh();
        void Progress(string status) { worker.Status = status; view.Refresh(); }
        try
        {
            Result result;
            var edit = desktop.Edit(words);
            if (desktop.OnSide(worker, prompt, lastReply, profile) is { } side)
                result = await side(Progress, token);
            else if (words is "can you hear me" or "hey airglide can you hear me" || parallel && words == "hear me")
                result = new(spoken ? "Yes, I can hear you" : "I can read your message");
            else if (words == "/demo")
            {
                await Sleep(550, token);
                desktop.Show(new("highlight", "Start menu", .005, .948, .052, .05));
                await Sleep(3200, token);
                result = new("Ready when you are");
            }
            else if ((profile == null || profile.Kind == Profile.Tools) && desktop.OpenApp(prompt) is { } open)
                result = await open(Progress, token);
            else if (desktop.Named(prompt, profile) is { } named)
                result = await named(Progress, token);
            else if (edit != null)
                result = await edit(Progress, token);
            else if (desktop.Direct(worker, prompt) is { } direct)
                result = await direct(Progress, token);
            else if (profile == null)
                result = new("Choose a model, or try “calculate 84 × 36”.");
            else
            {
                string history = string.Join("\n", worker.History.TakeLast(3));
                result = await desktop.Run(worker, profile, prompt, history, lastReply, lastStyle)(Progress, token);
            }
            token.ThrowIfCancellationRequested();
            Finish(assistant, worker, prompt, result);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e) { if (!token.IsCancellationRequested) worker.Status = e.Message; }
        finally
        {
            if (assistant.Worker == worker && worker.Job == run) { worker.Job = null; view.Refresh(); }
            run.Dispose();
        }
    }

    void Finish(Assistant assistant, ISessionWorker worker, string prompt, Result result)
    {
        worker.Reply = result.Message;
        worker.Style = new ReplyStyle().Apply(result.Style ?? new());
        worker.Status = "";
        worker.History.Add(prompt + "\n" + worker.Reply);
        if (worker.History.Count > 3) worker.History.RemoveAt(0);
        assistant.View.Write(worker.Reply, worker.Style);
        if (Models.Voice.Enabled && worker.Reply != "")
        {
            assistant.Narration = new();
            speech.Queue(worker.Reply, Models.Voice, assistant.Narration.Token);
        }
    }

    void SilenceReply(Assistant assistant)
    {
        assistant.Narration?.Cancel();
        assistant.Narration = null;
    }

    /// Starts listening through this assistant, or stops if it already is.
    public async void ToggleMic(Assistant assistant)
    {
        if (assistant.Mic != null) { StopVoice(assistant); return; }
        foreach (var other in team)
            if (other.Mic != null) StopVoice(other);
        speech.Stop();
        var run = assistant.Mic = new();
        assistant.Notice = "";
        assistant.View.Fold();
        assistant.View.Refresh();
        try
        {
            await speech.Listen(() => speech.Playing, assistant.View.Level,
                words => Submit(assistant, words, true), run.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (assistant.Mic == run) assistant.Notice = e.Message; }
        finally { if (assistant.Mic == run) StopVoice(assistant); }
    }

    public void StopVoice(Assistant assistant)
    {
        assistant.Mic?.Cancel();
        assistant.Mic = null;
        assistant.View.Level(0);
        assistant.View.Refresh();
    }

    /// Stops what this assistant is doing. When it is idle, stops listening, and when it
    /// is not listening either, dismisses its reply or closes its bar.
    public void StopSelected(Assistant assistant)
    {
        var worker = assistant.Worker;
        if (worker.Busy)
        {
            worker.Job!.Cancel();
            worker.Job = null;
            worker.Status = "Stopped";
            assistant.View.Desktop.Clear();
        }
        else if (assistant.Mic != null) StopVoice(assistant);
        else if (assistant != Primary) { assistant.View.Close(); return; }
        else
        {
            assistant.Notice = worker.Status = worker.Reply = worker.Prompt = "";
            SilenceReply(assistant);
            assistant.View.Write("");
            assistant.View.Desktop.Clear();
        }
        assistant.View.Refresh();
    }

    /// Clears one assistant: its job, reply, draft and conversation.
    public void Reset(Assistant assistant)
    {
        SilenceReply(assistant);
        assistant.Worker.Job?.Cancel();
        assistant.Worker.CloseSide();
        assistant.Worker = assistant.View.NewWorker();
        assistant.Notice = "";
        assistant.View.ClearDraft();
        assistant.View.Desktop.Clear();
        assistant.View.Write("");
        StopVoice(assistant);
    }

    /// Stops everything and returns to one idle assistant.
    public void Stop()
    {
        Resetting = true;
        try
        {
            foreach (var clone in team.Skip(1).ToArray()) clone.View.Close();
            speech.Stop();
            Reset(Primary);
        }
        finally { Resetting = false; }
    }

    public void ResetContext() => Stop();

    public void SwitchModel(Assistant assistant, Profile profile)
    {
        if (assistant == Primary) Models.Select(profile);
        Reset(assistant);
        assistant.Profile = profile == Profile.Offline ? null : profile;
    }

    /// Starts over with the models as they were just saved.
    public void ApplyModels()
    {
        Stop();
        Primary.Profile = Models.Active;
    }

    public void ToggleOutput(Assistant assistant)
    {
        if (!speech.Ready) { assistant.View.OpenVoice(); return; }
        try
        {
            Models.Voice.Enabled = !Models.Voice.Enabled;
            if (!Models.Voice.Enabled) speech.Stop();
            Models.Save();
        }
        catch (Exception e) { assistant.Notice = e.Message; }
        foreach (var each in team) each.View.Refresh();
    }
}
