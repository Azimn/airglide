using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Airglide;

sealed class FakeDesktop : ISessionDesktop
{
    public readonly List<string> Calls = new();
    public TaskCompletionSource<Result>? Gate;
    public bool FullScreen;
    public string? Front;
    public CGSize Size => new(1000, 800);
    public string? ActiveApp => Front;
    public bool MovieMode { get; set; }

    SessionWork Work(string name, string progress = "") => async (worker, token) =>
    {
        Calls.Add(name);
        if (progress.Length > 0) worker.Progress = progress;
        if (Gate != null) return await Gate.Task.WaitAsync(token);
        return new(name);
    };

    public SessionWork OnSide(string prompt, Reply? last, Profile? profile, DesktopDisplay display) =>
        Work("side " + display.Id + " " + prompt);
    public SessionWork? Direct(string prompt, out bool calculation)
    {
        calculation = prompt.StartsWith("calculate");
        return calculation || prompt.StartsWith("chart") ? Work("direct " + prompt) : null;
    }
    public SessionWork? Named(string prompt, Profile? profile) => prompt.StartsWith("click ") ? Work("named") : null;
    public SessionWork? OpenApp(string prompt) => prompt.StartsWith("open ") ? Work("open") : null;
    public SessionWork? Edit(string prompt) => prompt.StartsWith("zoom") ? Work("edit " + prompt, "Editing") : null;
    public SessionWork Run(Profile profile, string prompt, Reply? last) => Work("run " + prompt + " after " + last?.Text);
    public int FrontProcess = 42;
    public TargetFingerprint Fingerprint(string? controlName = null, CGRect? controlFrame = null) =>
        new(FrontProcess, Front, 7, controlName, controlFrame);
    public ReviewContext ReviewContext(string prompt, Profile? profile, TargetFingerprint target, bool automatic) =>
        new(prompt, profile?.Kind ?? ReviewPolicy.Demo, Front, Front, TargetFingerprint: target, AutomaticActionsEnabled: automatic);
    public bool SetFullScreen(bool enabled)
    {
        if (FullScreen == enabled) return false;
        FullScreen = enabled;
        return true;
    }
}

sealed class FakeSpeech : ISessionSpeech
{
    public bool Playing { get; set; }
    public bool Ready { get; set; } = true;
    public int Stops;
    public readonly List<string> Spoken = new();
    public Action<string>? Hear;
    public void Stop() => Stops++;
    public void Queue(string text, SpeechSettings settings, CancellationToken cancel) => Spoken.Add(text);
    public async Task Listen(Func<bool> muted, Action<double> level, Action<string> heard, CancellationToken token)
    {
        Hear = heard;
        level(.5);
        await Task.Delay(Timeout.Infinite, token);
    }
}

static class Sessions
{
    public static (Session session, FakeDesktop desktop, FakeSpeech speech) Make(Profile? launch = null)
    {
        var desktop = new FakeDesktop();
        var speech = new FakeSpeech();
        var session = new Session(desktop, speech, new Preferences(), new UserDefaults())
        {
            LaunchSettings = launch,
            Sleep = (_, _) => Task.CompletedTask,
            Display = new DesktopDisplay(1, Area(0), Area(0)),
            Topology = Displays(false)
        };
        return (session, desktop, speech);
    }

    static CGRect Area(double x) => new(x, 0, 1000, 800);

    public static DisplayTopology Displays(bool second)
    {
        var all = new List<DisplayDescriptor> { new(1, Area(0), Area(0), isMain: true) };
        if (second) all.Add(new(2, Area(1000), Area(1000)));
        return new DisplayTopology(all);
    }

    public static async Task Finished(this Worker worker)
    {
        if (worker.Task is { } task) await task.Value;
    }
}

public class SessionTests
{
    [Fact]
    public void TypedRequestClearsTheDraftAndReachesAReply() => MainActor.Run(async () =>
    {
        var (session, _, _) = Sessions.Make();
        int folds = 0, changes = 0;
        session.ReleaseBar = () => folds++;
        session.Changed += () => changes++;
        session.Draft = "Can you hear me?";
        session.Expand();
        session.Submit(" Can you hear me? ");
        await session.Current.Finished();
        Assert.Equal("", session.Draft);
        Assert.True(session.Compact);
        Assert.Equal(1, folds);
        Assert.True(changes > 0);
        Assert.Equal("I can read your message", session.Reply?.Text);
        Assert.Equal(new[] { "Can you hear me?", "I can read your message" }, session.Current.Previous);
        Assert.Equal(WorkerStatus.Completed, session.Current.Status);
        Assert.False(session.Running);
        Assert.Equal("", session.Status);
    });

    [Fact]
    public void SpokenRequestKeepsTheDraftAndAnswersAloud() => MainActor.Run(async () =>
    {
        var (session, _, speech) = Sessions.Make();
        session.Output.Enabled = true;
        session.Draft = "half typed";
        session.Submit("Can you hear me?", true);
        await session.Current.Finished();
        Assert.Equal("half typed", session.Draft);
        Assert.Equal("Yes, I can hear you", session.Reply?.Text);
        Assert.Equal(new[] { "Yes, I can hear you" }, speech.Spoken);
        session.Submit("Read that aloud.");
        Assert.Equal(2, speech.Spoken.Count);
    });

    [Fact]
    public void RequestsAreResolvedInOrder() => MainActor.Run(async () =>
    {
        var (session, desktop, _) = Sessions.Make();
        session.Topology = Sessions.Displays(true);
        var expected = new (string prompt, string reply)[]
        {
            ("open notepad on the other screen", "side 2 open notepad"), ("open notepad", "open"), ("click File", "named"),
            ("zoom in", "edit zoom in"), ("calculate 2+2", "direct calculate 2+2")
        };
        foreach (var (prompt, reply) in expected)
        {
            session.Stop();
            session.Submit(prompt);
            await session.Current.Finished();
            Assert.Equal(reply, session.Reply?.Text);
        }
        var (vision, _, _) = Sessions.Make(new Profile { Model = "vision" });
        vision.Submit("what is on screen");
        await vision.Current.Finished();
        Assert.Equal("run what is on screen after ", vision.Reply?.Text);
        vision.Submit("and now");
        await vision.Current.Finished();
        Assert.Equal("run and now after run what is on screen after ", vision.Reply?.Text);
        vision.Submit("open notepad");
        await vision.Current.Finished();
        Assert.Equal("open", vision.Reply?.Text);
        vision.Submit("calculate 1+1");
        await vision.Current.Finished();
        Assert.Equal("direct calculate 1+1", vision.Reply?.Text);
    });

    [Fact]
    public void LocalProfilesPlanToolsAndTakeMovieFollowUps() => MainActor.Run(async () =>
    {
        var (session, desktop, _) = Sessions.Make(Profile.Local);
        session.Submit("write a note");
        await session.Current.Finished();
        Assert.Equal("run write a note after ", session.Reply?.Text);
        desktop.Gate = new();
        session.Submit("zoom in");
        var editor = session.Current;
        Assert.True(editor.Editing && editor.Running);
        Assert.Equal("Editing", editor.Progress);
        session.Submit("zoom out");
        Assert.Single(session.Workers);
        Assert.Equal(new[] { "zoom out" }, editor.FollowUps);
        var first = desktop.Gate;
        desktop.Gate = null;
        first.SetResult(new("Zoomed"));
        await editor.Finished();
        Assert.Equal(new[] { "run write a note after ", "edit zoom in", "edit zoom out" }, desktop.Calls);
        Assert.Equal("edit zoom out", session.Reply?.Text);
    });

    [Fact]
    public void OfflineRequestsThatNeedAModelAskForOne() => MainActor.Run(() =>
    {
        var (session, _, _) = Sessions.Make();
        int opened = 0;
        session.OpenSettings = () => opened++;
        session.Submit("what is on screen", true);
        Assert.Equal("Choose a model in Settings to continue.", session.Status);
        Assert.Equal(0, opened);
        Assert.Empty(session.Workers);
        session.Submit("what is on screen");
        Assert.Equal(1, opened);
        Assert.Equal("what is on screen", session.Draft);
        return Task.CompletedTask;
    });

    [Fact]
    public void OtherScreenNeedsASecondDisplay() => MainActor.Run(() =>
    {
        var (session, _, _) = Sessions.Make();
        session.Submit("Open that on the other screen.");
        Assert.StartsWith("Connect a second", session.Status);
        Assert.Empty(session.Workers);
        session.Submit(" on the other screen");
        Assert.Equal("What should I open on the other screen?", session.Status);
        return Task.CompletedTask;
    });

    [Fact]
    public void ReplyEditsStayLocal() => MainActor.Run(async () =>
    {
        var (session, desktop, _) = Sessions.Make();
        session.Submit("Can you hear me?", true);
        await session.Current.Finished();
        session.Submit("make it red");
        session.Submit("make it way bigger");
        Assert.Equal("#FF334F", session.Reply!.Style.Color);
        Assert.Equal(3, session.Reply.Style.Scale);
        Assert.Equal(2, session.Current.Previous.Count);
        session.Submit("Okay, get rid of that.");
        Assert.Null(session.Reply);
        Assert.Empty(desktop.Calls);
    });

    [Fact]
    public void BusyAssistantForksAnotherAndKeepsWorking() => MainActor.Run(async () =>
    {
        var (session, desktop, _) = Sessions.Make();
        int layouts = 0;
        session.UpdatePanels = () => layouts++;
        desktop.Gate = new();
        session.Submit("calculate 1");
        var first = session.Current;
        first.Previous.Add("Earlier turn");
        Assert.True(first.Running);
        Assert.Equal("Working", first.Progress);
        session.Submit("Can you hear me?");
        Assert.Equal(2, session.Workers.Count);
        Assert.Equal(2, layouts);
        Assert.NotSame(first, session.Current);
        Assert.Equal("I can read your message", session.Reply?.Text);
        Assert.Contains("Earlier turn", session.Current.Previous);
        session.Submit("While you are doing that, hear me", true);
        Assert.Equal(3, session.Workers.Count);
        Assert.DoesNotContain("Earlier turn", session.Current.Previous);
        Assert.Equal("Yes, I can hear you", session.Reply?.Text);
        desktop.Gate.SetResult(new("5"));
        await first.Finished();
        Assert.Equal("5", first.Result?.Text);
        session.Stop();
        Assert.Empty(session.Workers);
        Assert.Single(session.Assistants);
        Assert.Null(session.Reply);
    });

    [Fact]
    public void StopVariantsAreDistinct() => MainActor.Run(async () =>
    {
        var (session, desktop, _) = Sessions.Make();
        desktop.Gate = new();
        session.Submit("calculate drawing 1");
        session.Submit("in parallel, chart sales");
        session.Submit("in parallel, calculate drawing 3");
        var (one, two, three) = (session.Workers[0], session.Workers[1], session.Workers[2]);
        session.Submit("Stop the second task");
        Assert.Equal(WorkerStatus.Cancelled, two.Status);
        Assert.Equal("Stopped", two.Progress);
        Assert.True(one.Running && three.Running);
        session.Submit("Stop the fourth task");
        Assert.Equal("No such task.", session.Status);
        session.Submit("stop drawing");
        Assert.Equal("Select the task you want to stop.", session.Status);
        session.Submit("stop that");
        Assert.Equal(WorkerStatus.Cancelled, three.Status);
        Assert.True(one.Running);
        session.Submit("pause");
        Assert.False(one.Running);
        Assert.Equal("Stopped desktop work. Send a new request to continue.", session.Status);
        Assert.Equal(3, session.Workers.Count);
        desktop.Gate.TrySetResult(new("late"));
        await Task.Yield();
        Assert.Null(one.Result);
        session.Submit("stop");
        Assert.Empty(session.Workers);
    });

    [Fact]
    public void CorrectionCancelsTheRunningPlanAndKeepsItsWorker() => MainActor.Run(async () =>
    {
        var (session, desktop, _) = Sessions.Make();
        desktop.Gate = new();
        session.Submit("calculate 1");
        var first = session.Current;
        session.Submit("Actually, can you hear me?", true);
        Assert.Same(first, session.Current);
        Assert.Single(session.Workers);
        Assert.Equal(WorkerStatus.Cancelled, first.History[0].Status);
        Assert.Equal("Yes, I can hear you", session.Reply?.Text);
        Assert.Equal("Interrupted request: calculate 1", first.Previous[0]);
        desktop.Gate.TrySetResult(new("late"));
        await Task.Yield();
        Assert.Equal("Yes, I can hear you", session.Reply?.Text);
    });

    [Fact]
    public void FailureBecomesTheStatusAndRestoresTheDraft() => MainActor.Run(async () =>
    {
        var (session, desktop, _) = Sessions.Make();
        desktop.Gate = new();
        session.Submit("calculate 1");
        var worker = session.Current;
        desktop.Gate.SetException(new UserIssue("Couldn’t do that."));
        await worker.Finished();
        Assert.Equal("Couldn’t do that.", session.Status);
        Assert.Equal("Couldn’t do that.", worker.Error);
        Assert.Equal(WorkerStatus.Failed, worker.Status);
        Assert.Equal("calculate 1", worker.Draft);
        Assert.False(worker.Running);
    });

    [Fact]
    public void PreviewPointsThenAnswers() => MainActor.Run(async () =>
    {
        var (session, _, _) = Sessions.Make();
        session.Submit("/demo");
        var worker = session.Current;
        await worker.Finished();
        Assert.Equal(new CGRect(5, 758.4, 52, 40), worker.Flight?.Highlight);
        Assert.Equal("Ready when you are", session.Reply?.Text);
    });

    [Fact]
    public void ListeningRoutesSpeechAndStopsOnRequest() => MainActor.Run(async () =>
    {
        var (session, _, speech) = Sessions.Make();
        session.ToggleMic();
        Assert.True(session.Listening && session.Active);
        Assert.True(session.Meter.Level > 0);
        speech.Hear!("Can you hear me?");
        Assert.Equal("Yes, I can hear you", session.Reply?.Text);
        speech.Hear!("Stop listening.");
        Assert.False(session.Listening);
        Assert.Equal(0, session.Meter.Level);
        Assert.NotNull(session.Reply);
        session.ToggleMic();
        speech.Hear!("Stop");
        Assert.False(session.Listening);
        Assert.Null(session.Reply);
        await Task.Yield();
    });

    [Fact]
    public void SpokenRepliesNeedAVoiceKey() => MainActor.Run(() =>
    {
        var (session, _, speech) = Sessions.Make();
        int opened = 0;
        session.OpenVoice = () => opened++;
        speech.Ready = false;
        session.ToggleOutput();
        Assert.Equal(1, opened);
        Assert.False(session.Output.Enabled);
        speech.Ready = true;
        session.ToggleOutput();
        Assert.True(session.Output.Enabled);
        session.ToggleOutput();
        Assert.False(session.Output.Enabled);
        return Task.CompletedTask;
    });

    [Fact]
    public void SwitchingModelsStartsOverAndKeepsTheDraft() => MainActor.Run(async () =>
    {
        var (session, _, _) = Sessions.Make(Profile.Local);
        session.Submit("Can you hear me?");
        await session.Current.Finished();
        var profile = new Profile { Model = "vision" };
        session.Models.Profiles.Add(profile);
        session.Draft = "next";
        session.SwitchModel(profile);
        Assert.Same(profile, session.Settings);
        Assert.Equal("vision", session.ModelTitle);
        Assert.Empty(session.Workers);
        Assert.Equal("next", session.Draft);
        session.SwitchModel(null);
        Assert.Null(session.Settings);
    });

    [Fact]
    public void RulesAreSavedTriggeredAndRemovedByVoice() => MainActor.Run(async () =>
    {
        var (session, desktop, _) = Sessions.Make();
        session.Submit("When I say lights, calculate 2+2");
        Assert.StartsWith("Saved · ", session.Status);
        Assert.Single(session.Rules);
        session.Submit("lights", true);
        await session.Current.Finished();
        Assert.Equal("direct calculate 2+2", session.Reply?.Text);
        desktop.Gate = new();
        session.Submit("lights", true);
        var running = session.Workers.Last();
        Assert.True(running.Running);
        session.RemoveRule(session.Rules[0]);
        Assert.StartsWith("Removed · ", session.Status);
        Assert.False(running.Running);
        Assert.Empty(session.Rules);
        int opened = 0;
        session.OpenRules = () => opened++;
        session.Submit("show my rules");
        Assert.Equal(1, opened);
    });

    [Fact]
    public void AppRulesFireOnceWhileTheBarIsIdle() => MainActor.Run(() =>
    {
        var (session, desktop, _) = Sessions.Make();
        var now = DateTimeOffset.UnixEpoch;
        session.Now = () => now;
        session.SaveRule(new Rule(new RuleTrigger.Application("Notepad"), NativeRuleAction.Enter.RawValue));
        session.ActivatedApp("Notepad", null);
        Assert.True(desktop.FullScreen);
        Assert.Equal("", session.Status);
        desktop.FullScreen = false;
        session.ActivatedApp("Notepad", null);
        Assert.False(desktop.FullScreen);
        now += TimeSpan.FromSeconds(2);
        session.Expand();
        session.ActivatedApp("Notepad", null);
        Assert.False(desktop.FullScreen);
        session.Fold();
        session.ActivatedApp("Notepad", null);
        Assert.True(desktop.FullScreen);
        now += TimeSpan.FromSeconds(2);
        session.ActivatedApp("Notepad", null);
        Assert.Equal("Already in full screen", session.Status);
        return Task.CompletedTask;
    });

    [Fact]
    public void HandingBackControlBlocksReviewedWorkUntilResumed() => MainActor.Run(async () =>
    {
        var (session, _, _) = Sessions.Make();
        session.Submit("Can you hear me?");
        session.Submit("I'll take over");
        Assert.Equal("Stopped desktop work. Send a new request to continue.", session.Status);
        session.Submit("Show my task history");
        var blocked = session.Current;
        await blocked.Finished();
        Assert.Equal("You have control.", blocked.Error);
        session.Submit("Go ahead and take control.");
        Assert.Equal("Ready for your next request", session.Status);
        session.Submit("Show my task history");
        for (int i = 0; i < 100 && session.Pending == null; i++) await Task.Delay(10);
        Assert.NotNull(session.Pending);
        session.Stop();
        Assert.Null(session.Pending);
    });

    [Fact]
    public void ContextCheckRecallsTheLastRequest() => MainActor.Run(async () =>
    {
        var (session, _, _) = Sessions.Make();
        session.Submit("What were we talking about?");
        Assert.Equal("I don’t have a prior turn here. Please restate the task.", session.Status);
        session.Submit("Can you hear me?");
        await session.Current.Finished();
        session.Submit("What were we talking about?");
        Assert.Equal("Last request · Can you hear me?", session.Status);
    });
}
