namespace Airglide;

// The Windows half of the session: the worker state, the desktop and the voice
// behind the small interfaces the session in Core is written against.

sealed class BarWorker : ISessionWorker
{
    public readonly Worker State;
    public BarWorker(Worker state) { State = state; }
    public string Prompt { get => State.Prompt; set => State.Prompt = value; }
    public string Status { get => State.Status; set => State.Status = value; }
    public string Reply { get => State.Reply; set => State.Reply = value; }
    public ReplyStyle Style { get => State.Style; set => State.Style = value; }
    public List<string> History => State.History;
    public CancellationTokenSource? Job { get => State.Job; set => State.Job = value; }
    public bool Busy => State.Busy;
    public ISessionWorker Fork() => new BarWorker(State.Fork());
    public void CloseSide() => State.Side?.Close();
}

sealed class BarDesktop : ISessionDesktop
{
    readonly Desktop desktop;
    readonly Studio studio;
    public BarDesktop(Desktop desktop, Studio studio) { this.desktop = desktop; this.studio = studio; }

    public void Clear() => desktop.Clear();
    public void Show(Step step) => desktop.Show(step);

    public SessionWork? OnSide(ISessionWorker worker, string prompt, string lastReply, Profile? profile)
    {
        if (SideDesk.Request(prompt) is not string sidePrompt) return null;
        var state = ((BarWorker)worker).State;
        return (progress, token) =>
        {
            var other = desktop.Other();
            desktop.ReleaseBar();
            state.Side ??= new SideDesk(other);
            progress("Working on other screen");
            return state.Tools.OnSide(sidePrompt, lastReply, profile, state.Side, desktop, token);
        };
    }

    public SessionWork? OpenApp(string prompt) =>
        Desktop.App(prompt) is string app ? (_, token) => desktop.OpenApp(app, token) : null;

    public SessionWork? Named(string prompt, Profile? profile) =>
        Desktop.NamedRequest.Parse(prompt) is { } named ? (_, token) => desktop.Named(profile, named, prompt, token) : null;

    public SessionWork? Edit(string words)
    {
        if (Airglide.Edit.Parse(words) is not { } edit) return null;
        return async (progress, token) =>
        {
            progress(edit.Name == "export" ? "Exporting movie" : "Editing");
            return new(await studio.Run(edit, token));
        };
    }

    public SessionWork? Direct(ISessionWorker worker, string prompt) =>
        Tools.Direct(prompt) is Step direct ? (_, token) => ((BarWorker)worker).State.Tools.Perform(direct, desktop, token) : null;

    public SessionWork Run(ISessionWorker worker, Profile profile, string prompt, string history, string reply, ReplyStyle style) =>
        (_, token) => desktop.Run(profile, ((BarWorker)worker).State.Tools, prompt, history,
            reply + " " + Provider.Json(style), token);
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
    [Check]
    static async Task BarsDrawOneSharedSession()
    {
        var bar = new Bar(new());
        try
        {
            bar.Open(expand:false);
            var session = bar.Session;
            Checks.Check(session.Assistants.Count == 1 && session.Primary.View == bar && !session.Running && !session.Listening,
                "A new bar is the first assistant of its own idle session");
            bar.Submit("Can you hear me?",true);
            await session.Primary.Task;
            Checks.Check(session.Primary.Worker.Reply == "Yes, I can hear you" && session.Primary.Worker.History.Count == 1,
                "A spoken request is traced from the bar to a reply held by the session");
            bar.Submit("/demo");
            bar.Submit("Meanwhile, can you hear me?");
            await Task.Delay(100);
            var second = session.Assistants.Count == 2 ? session.Assistants[1] : null;
            Checks.Check(second?.View is Bar { IsVisible: true } && second.View != bar && session.Running &&
                second.Worker.Reply == "I can read your message" && second.Worker.History.Count == 2,
                "A parallel request gets its own assistant, bar and forked history while the first keeps working");
            var other = (Bar)second!.View;
            session.Stop();
            await Task.Delay(50);
            Checks.Check(session.Assistants.Count == 1 && !session.Running && !other.IsVisible &&
                session.Primary.Worker.Reply == "" && session.Primary.Worker.History.Count == 0,
                "Stopping the session closes the other bars and clears the conversation");
        }
        finally
        {
            bar.Dispose();
            bar.Hide();
        }
    }
}
#endif
