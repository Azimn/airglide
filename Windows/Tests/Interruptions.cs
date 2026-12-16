namespace Airglide;

public class Interruptions
{
    // Parsing, double Escape, human takeover, late model result

    [Fact]
    public void TestInterruptionParsingAndFalsePositiveGuards()
    {
        Assert.Equal(new Interruption.EndVoice(), Interruption.Parse("Can we hang up and end the call?"));
        Assert.Equal(new Interruption.EndVoice(), Interruption.Parse("hang up"));
        Assert.Equal(new Interruption.EndVoice(), Interruption.Parse("Stop listening"));
        Assert.Equal(new Interruption.EndVoice(), Interruption.Parse("disconnect"));
        Assert.Equal(new Interruption.StopTask(null), Interruption.Parse("Hey Airglide, stop!"));
        Assert.Equal(new Interruption.StopTask("drawing in Excalidraw"), Interruption.Parse("stop drawing in Excalidraw"));
        Assert.Equal(new Interruption.StopAll(), Interruption.Parse("stop everything"));
        Assert.Equal(new Interruption.StopAll(), Interruption.Parse("cancel all tasks"));
        Assert.Equal(new Interruption.EmergencyStop(), Interruption.Parse("emergency stop"));
        Assert.Equal(new Interruption.Pause(), Interruption.Parse("Hold on a second"));
        Assert.Equal(new Interruption.HandBack(), Interruption.Parse("I'll take over"));
        Assert.Equal(new Interruption.HandBack(), Interruption.Parse("hand control back"));
        Assert.Equal(new Interruption.ContextCheck(), Interruption.Parse("Did you know what we were just talking about?"));

        // Ensure normal commands and host-domain controls do not trigger assistant interruptions.
        Assert.Null(Interruption.Parse("open StopWatch"));
        Assert.Null(Interruption.Parse("stop the music"));
        Assert.Null(Interruption.Parse("pause the video when he's on stage"));
        Assert.Null(Interruption.Parse("cancel the meeting"));
        Assert.Null(Interruption.Parse("write a note saying don't stop"));
        Assert.Null(Interruption.Parse("   "));
    }

    [Fact]
    public void TestInterruptionEffectsDistinguishHangUpStopAndEmergency()
    {
        var hangUp = new Interruption.EndVoice().Effect;
        Assert.True(hangUp.StopVoice);
        Assert.False(hangUp.CancelAllWorkers);
        Assert.True(hangUp.PreserveOverlays);
        Assert.True(hangUp.LeaveFieldAvailable);
        Assert.False(hangUp.UndoesHostActions);
        Assert.Equal("Control computer", hangUp.FieldLabel);

        var stopTask = new Interruption.StopTask(null).Effect;
        Assert.True(stopTask.CancelActiveWorker);
        Assert.False(stopTask.StopVoice);
        Assert.True(stopTask.PreserveOverlays);
        Assert.True(stopTask.LeaveFieldAvailable);
        Assert.False(stopTask.UndoesHostActions);
        Assert.True(stopTask.Durable);

        var emergency = new Interruption.EmergencyStop().Effect;
        Assert.True(emergency.CancelAllWorkers);
        Assert.True(emergency.StopVoice);
        Assert.True(emergency.DismissPendingApproval);
        Assert.False(emergency.UndoesHostActions);
    }

    [Fact]
    public void TestEscapeKeyDoubleTapAndCaretBehavior()
    {
        var handler = new EscapeKeyHandler(doubleTapWindow: 1.0);

        // Single Esc with blinking caret and non-empty draft clears draft and hints toward Stop / double Esc.
        var caretActive = new EscapeKeyHandler.Context(
            Compact: false,
            HasCaretFocus: true,
            DraftIsEmpty: false,
            HasActiveTask: true,
            IsListening: true);
        var first = handler.HandleEscape(10.0, caretActive);
        var cleared = Assert.IsType<EscapeKeyHandler.Decision.ClearDraft>(first);
        Assert.Contains("Stop", cleared.Hint);

        // Second Esc within 1.0s triggers emergencyStop.
        var second = handler.HandleEscape(10.6, new EscapeKeyHandler.Context(
            Compact: false,
            HasCaretFocus: true,
            DraftIsEmpty: true,
            HasActiveTask: true,
            IsListening: true));
        Assert.Equal(new EscapeKeyHandler.Decision.EmergencyStop(), second);

        // After emergencyStop resets state, a fresh Esc after > 1.0s does not immediately emergency-stop.
        var afterWindow = handler.HandleEscape(12.0, new EscapeKeyHandler.Context(
            Compact: false,
            HasCaretFocus: false,
            DraftIsEmpty: true,
            HasActiveTask: false,
            IsListening: false));
        Assert.Equal(new EscapeKeyHandler.Decision.FoldField(), afterWindow);

        // Compact + active -> stopActive; compact + idle (after window) -> hideOverlay.
        handler.Reset();
        Assert.Equal(
            new EscapeKeyHandler.Decision.StopActive(),
            handler.HandleEscape(20.0, new EscapeKeyHandler.Context(Compact: true, HasActiveTask: true)));
        Assert.Equal(
            new EscapeKeyHandler.Decision.HideOverlay(),
            handler.HandleEscape(22.0, new EscapeKeyHandler.Context(Compact: true, HasActiveTask: false)));
    }

    [Fact]
    public void TestHumanTakeoverTemporaryYieldVsDurableStop()
    {
        var tracker = new HumanTakeoverTracker(cooldown: 1.5);
        Assert.True(tracker.CanAssistantAct(0.0));

        // Pointer movement temporarily yields control and resumes after cooldown.
        tracker.RecordUserInput(HumanTakeoverTracker.UserInputKind.PointerMove, 10.0);
        Assert.False(tracker.CanAssistantAct(10.5));
        Assert.False(tracker.CanAssistantAct(11.4));
        Assert.True(tracker.CanAssistantAct(11.5));
        Assert.Equal(new HumanTakeoverTracker.ControlOwner.Assistant(), tracker.Owner);

        // Explicit Stop is durable and does NOT resume after cooldown.
        tracker.RecordExplicitStop();
        Assert.False(tracker.CanAssistantAct(12.0));
        Assert.False(tracker.CanAssistantAct(100.0));
        Assert.Equal(new HumanTakeoverTracker.ControlOwner.UserDurable(), tracker.Owner);

        // Only a new task restores assistant control.
        tracker.BeginNewTask();
        Assert.True(tracker.CanAssistantAct(101.0));
    }

    [Fact]
    public async Task TestLateModelResultAfterStopIsDiscarded()
    {
        var guarder = new OperationGuard();
        var workerID = Guid.NewGuid();
        var token = guarder.Begin(workerID);
        string? appliedResult = null;

        var release = new TaskCompletionSource();
        var inFlight = Task.Run(async () =>
        {
            await release.Task;
            return "Late model action: click Send";
        });

        // User hits Stop before the model returns.
        guarder.Invalidate(workerID, InvalidationReason.Stopped);
        Assert.False(guarder.IsCurrent(token));

        release.SetResult();
        string lateResponse = await inFlight;
        var outcome = guarder.Accept(lateResponse, token);
        if (outcome.IsSuccess)
        {
            appliedResult = outcome.Value;
            Assert.Fail("Late model result must not be accepted after Stop");
        }
        else
        {
            Assert.Equal(InvalidationReason.Stopped, outcome.Error!.Reason);
        }

        Assert.Null(appliedResult);
        Assert.Equal(1, guarder.DiscardedLateResultCount);

        // Global Stop All invalidates all workers' tokens too.
        var token2 = guarder.Begin(workerID);
        Assert.True(guarder.IsCurrent(token2));
        guarder.InvalidateAll(InvalidationReason.EmergencyStop);
        Assert.False(guarder.IsCurrent(token2));
    }
}
