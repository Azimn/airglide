using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Airglide;

public class SessionTests
{
    sealed class FakeWorker : ISessionWorker
    {
        public string Prompt { get; set; } = "";
        public string Status { get; set; } = "";
        public string Reply { get; set; } = "";
        public ReplyStyle Style { get; set; } = new();
        public List<string> History { get; private set; } = new();
        public CancellationTokenSource? Job { get; set; }
        public bool Busy => Job != null;
        public bool SideClosed;
        public ISessionWorker Fork() => new FakeWorker { History = new(History), Reply = Reply, Style = Style };
        public void CloseSide() => SideClosed = true;
    }

    sealed class FakeDesktop : ISessionDesktop
    {
        public readonly List<string> Calls = new();
        public TaskCompletionSource<Result>? Gate;
        public int Cleared;
        public void Clear() => Cleared++;
        public void Show(Step step) => Calls.Add("show " + step.Message);
        SessionWork Work(string name, string status = "") => async (progress, token) =>
        {
            Calls.Add(name);
            if (status.Length > 0) progress(status);
            if (Gate != null) return await Gate.Task.WaitAsync(token);
            return new(name);
        };
        public SessionWork? OnSide(ISessionWorker worker, string prompt, string lastReply, Profile? profile) =>
            prompt.Contains("other screen") ? Work("side", "Working on other screen") : null;
        public SessionWork? OpenApp(string prompt) => prompt.StartsWith("open ") ? Work("open") : null;
        public SessionWork? Named(string prompt, Profile? profile) => prompt.StartsWith("click ") ? Work("named") : null;
        public SessionWork? Edit(string words) => words.StartsWith("zoom") ? Work("edit", "Editing") : null;
        public SessionWork? Direct(ISessionWorker worker, string prompt) => prompt.StartsWith("calculate") ? Work("direct") : null;
        public SessionWork Run(ISessionWorker worker, Profile profile, string prompt, string history, string reply, ReplyStyle style) =>
            Work("run " + history.Replace("\n", "|") + " after " + reply);
    }

    sealed class FakeSpeech : ISessionSpeech
    {
        public bool Playing { get; set; }
        public bool Ready { get; set; } = true;
        public int Stops;
        public readonly List<string> Spoken = new();
        public TaskCompletionSource? Heard;
        public Action<string>? Hear;
        public void Stop() => Stops++;
        public void Queue(string text, SpeechSettings settings, CancellationToken cancel) => Spoken.Add(text);
        public async Task Listen(Func<bool> muted, Action<double> level, Action<string> heard, CancellationToken token)
        {
            Hear = heard;
            level(.5);
            Heard = new();
            await Heard.Task.WaitAsync(token);
        }
    }

    sealed class FakeView : ISessionView
    {
        public readonly FakeDesktop Screen = new();
        public readonly List<FakeView> Spawned;
        public string Draft = "draft", Words = "";
        public ReplyStyle? Style;
        public bool Folded, Closed, VoiceOpened;
        public double Meter;
        public int Refreshes;
        public Session? Owner;
        public Session.Assistant? Seat;
        public FakeView(List<FakeView>? spawned = null) { Spawned = spawned ?? new(); }
        public ISessionDesktop Desktop => Screen;
        public ISessionWorker NewWorker() => new FakeWorker();
        public ISessionView Spawn(Session.Assistant assistant)
        {
            var view = new FakeView(Spawned) { Owner = Owner, Seat = assistant };
            Spawned.Add(view);
            return view;
        }
        public void ClearDraft() => Draft = "";
        public void Fold() => Folded = true;
        public void Write(string words, ReplyStyle? style = null) { Words = words; Style = style; }
        public void Level(double level) => Meter = level;
        public void Refresh() => Refreshes++;
        public void Close()
        {
            Closed = true;
            Owner!.Remove(Seat!);
        }
        public void OpenVoice() => VoiceOpened = true;
    }

    static (Session session, FakeView view, Session.Assistant first, FakeSpeech speech) Make(Profile? launch = null)
    {
        var speech = new FakeSpeech();
        var session = new Session(new Preferences(), speech, launch) { Sleep = (_, _) => Task.CompletedTask };
        var view = new FakeView { Owner = session };
        var first = session.Attach(view);
        view.Seat = first;
        return (session, view, first, speech);
    }

    [Fact]
    public void ParallelCuesAreRemovedFromTheRequest()
    {
        Assert.Equal((true, "calculate 5*7"), Session.Assignment("While you are doing that, can u calculate 5*7 too?"));
        Assert.Equal((true, "open Notepad"), Session.Assignment("Meanwhile, open Notepad"));
        Assert.Equal((false, "open Notepad"), Session.Assignment("open Notepad"));
        Assert.Equal((false, "also"), Session.Assignment("also"));
    }

    [Fact]
    public async Task TypedRequestClearsTheDraftAndReachesAReply()
    {
        var (session, view, first, _) = Make();
        session.Submit(first, " Can you hear me? ");
        await first.Task;
        Assert.Equal("", view.Draft);
        Assert.True(view.Folded);
        Assert.Equal("I can read your message", view.Words);
        Assert.Equal("I can read your message", first.Worker.Reply);
        Assert.Equal(new[] { "Can you hear me?\nI can read your message" }, first.Worker.History);
        Assert.False(first.Worker.Busy);
        Assert.Equal("", first.Worker.Status);
    }

    [Fact]
    public async Task SpokenRequestKeepsTheDraftAndAnswersAloud()
    {
        var (session, view, first, speech) = Make();
        session.Models.Voice.Enabled = true;
        session.Submit(first, "Can you hear me?", true);
        await first.Task;
        Assert.Equal("draft", view.Draft);
        Assert.False(view.Folded);
        Assert.Equal("Yes, I can hear you", view.Words);
        Assert.Equal(new[] { "Yes, I can hear you" }, speech.Spoken);
    }

    [Fact]
    public async Task RequestsAreResolvedInOrder()
    {
        var (session, view, first, _) = Make();
        var expected = new (string prompt, string reply)[]
        {
            ("open notepad on the other screen", "side"), ("open notepad", "open"), ("click File", "named"),
            ("zoom in", "edit"), ("calculate 2+2", "direct"), ("what is this", "Choose a model, or try “calculate 84 × 36”.")
        };
        foreach (var (prompt, reply) in expected)
        {
            session.Reset(first);
            session.Submit(first, prompt);
            await first.Task;
            Assert.Equal(reply, view.Words);
        }
        var (vision, screen, seat, _) = Make(new Profile { Model = "vision" });
        vision.Submit(seat, "open notepad");
        await seat.Task;
        Assert.Equal("run  after ", screen.Words);
        vision.Submit(seat, "what next");
        await seat.Task;
        Assert.Equal("run open notepad|run  after  after run  after ", screen.Words);
    }

    [Fact]
    public async Task HistoryKeepsTheLastThreeTurns()
    {
        var (session, _, first, _) = Make();
        foreach (string prompt in new[] { "calculate 1", "calculate 2", "calculate 3", "calculate 4" })
        {
            session.Submit(first, prompt);
            await first.Task;
        }
        Assert.Equal(new[] { "calculate 2\ndirect", "calculate 3\ndirect", "calculate 4\ndirect" }, first.Worker.History);
    }

    [Fact]
    public async Task ReplyEditsStayLocal()
    {
        var (session, view, first, _) = Make();
        session.Submit(first, "Can you hear me?", true);
        await first.Task;
        session.Submit(first, "make it red");
        session.Submit(first, "make it way bigger");
        Assert.Equal("#FF334F", view.Style!.Color);
        Assert.Equal(3, view.Style.Scale);
        Assert.Single(first.Worker.History);
        session.Submit(first, "Okay, get rid of that.");
        Assert.Equal("", view.Words);
        Assert.Equal("", first.Worker.Reply);
        Assert.Empty(view.Screen.Calls);
    }

    [Fact]
    public async Task BusyAssistantForksAnotherAndKeepsWorking()
    {
        var (session, view, first, _) = Make();
        view.Screen.Gate = new();
        session.Submit(first, "calculate 1");
        Assert.True(first.Worker.Busy);
        Assert.Equal("Working", first.Worker.Status);
        session.Submit(first, "Can you hear me?");
        Assert.Equal(2, session.Assistants.Count);
        var clone = session.Assistants[1];
        await clone.Task;
        Assert.Equal("I can read your message", view.Spawned[0].Words);
        Assert.True(first.Worker.Busy);
        Assert.Equal("", view.Words);
        session.Submit(first, "While you are doing that, hear me", true);
        Assert.Equal(3, session.Assistants.Count);
        Assert.Equal("Yes, I can hear you", view.Spawned[1].Words);
        view.Screen.Gate.SetResult(new("5"));
        await first.Task;
        Assert.Equal("5", view.Words);
        session.Stop();
        Assert.Single(session.Assistants);
        Assert.All(view.Spawned, spawned => Assert.True(spawned.Closed));
        Assert.Equal("", view.Words);
    }

    [Fact]
    public async Task StoppingKeepsACancelledResultOffTheBar()
    {
        var (session, view, first, _) = Make();
        view.Screen.Gate = new();
        session.Submit(first, "calculate 1");
        var running = first.Task;
        session.StopSelected(first);
        Assert.False(first.Worker.Busy);
        Assert.Equal("Stopped", first.Worker.Status);
        view.Screen.Gate.TrySetResult(new("late"));
        await running;
        Assert.Equal("", view.Words);
        Assert.Equal("Stopped", first.Worker.Status);
        Assert.Empty(first.Worker.History);
        session.StopSelected(first);
        Assert.Equal("", first.Worker.Status);
    }

    [Fact]
    public async Task FailureBecomesTheStatus()
    {
        var (session, view, first, _) = Make();
        view.Screen.Gate = new();
        session.Submit(first, "calculate 1");
        view.Screen.Gate.SetException(new UserIssue("Couldn’t do that."));
        await first.Task;
        Assert.Equal("Couldn’t do that.", first.Worker.Status);
        Assert.False(first.Worker.Busy);
        Assert.Equal("", view.Words);
    }

    [Fact]
    public async Task PreviewPointsThenAnswers()
    {
        var (session, view, first, _) = Make();
        session.Submit(first, "/demo");
        await first.Task;
        Assert.Equal(new[] { "show Start menu" }, view.Screen.Calls);
        Assert.Equal("Ready when you are", view.Words);
    }

    [Fact]
    public async Task ListeningMovesBetweenAssistantsAndStopsOnRequest()
    {
        var (session, view, first, speech) = Make();
        session.ToggleMic(first);
        Assert.True(first.Listening && session.Listening);
        Assert.Equal(.5, view.Meter);
        Assert.Equal(1, speech.Stops);
        speech.Hear!("Can you hear me?");
        await first.Task;
        Assert.Equal("Yes, I can hear you", view.Words);
        speech.Hear!("Stop listening.");
        Assert.False(session.Listening);
        Assert.Equal(0, view.Meter);
        session.ToggleMic(first);
        session.ToggleMic(first);
        Assert.False(first.Listening);
    }

    [Fact]
    public void SpokenRepliesNeedAVoiceKey()
    {
        var (session, view, first, speech) = Make();
        speech.Ready = false;
        session.ToggleOutput(first);
        Assert.True(view.VoiceOpened);
        Assert.False(session.Models.Voice.Enabled);
        speech.Ready = true;
        session.ToggleOutput(first);
        Assert.True(session.Models.Voice.Enabled);
        session.ToggleOutput(first);
        Assert.False(session.Models.Voice.Enabled);
        Assert.Equal(1, speech.Stops);
    }

    [Fact]
    public async Task SwitchingModelsStartsAFreshConversation()
    {
        var (session, view, first, _) = Make();
        session.Submit(first, "Can you hear me?");
        await first.Task;
        var before = first.Worker;
        var profile = new Profile { Model = "vision" };
        session.Models.Profiles.Add(profile);
        session.SwitchModel(first, profile);
        Assert.Same(profile, first.Profile);
        Assert.Equal(profile.Id, session.Models.Selected);
        Assert.NotSame(before, first.Worker);
        Assert.True(((FakeWorker)before).SideClosed);
        Assert.Equal("", view.Words);
        session.SwitchModel(first, Profile.Offline);
        Assert.Null(first.Profile);
        Assert.Null(session.Models.Selected);
    }
}
