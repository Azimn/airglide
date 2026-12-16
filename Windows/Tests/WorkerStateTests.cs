namespace Airglide;

public class WorkerStateTests
{
    static readonly DateTimeOffset Epoch = DateTimeOffset.UnixEpoch;

    [Fact]
    public void TestAssignmentParallelAndKeepGoingCues()
    {
        var parallelInputs = new[]
        {
            ("On the side, open Calculator", "open Calculator"),
            ("Separately, check my notes", "check my notes"),
            ("In the background, export the clip", "export the clip"),
            ("Second task: open TextEdit", "open TextEdit"),
            ("Please keep drawing though. List the current tasks", "List the current tasks"),
            ("Don't stop drawing, and check my calendar", "check my calendar")
        };
        foreach (var (input, expected) in parallelInputs)
        {
            var assignment = new Assignment(input);
            Assert.True(assignment.Parallel, $"Expected parallel for: {input}");
            Assert.True(assignment.KeepExistingRunning, $"Expected keepExistingRunning for: {input}");
            Assert.Equal(expected, assignment.Prompt);
        }

        var keepOnly = new Assignment("Please keep drawing though.");
        Assert.False(keepOnly.Parallel);
        Assert.True(keepOnly.KeepExistingRunning);
        Assert.Equal("Please keep drawing though.", keepOnly.Prompt);

        var single = new Assignment("Open Notes");
        Assert.False(single.Parallel);
        Assert.False(single.KeepExistingRunning);
        Assert.Equal("Open Notes", single.Prompt);
    }

    [Fact]
    public void TestIndependentWorkersIsolateStateAndCorrectionTargets()
    {
        var coordinator = new WorkerCoordinator();
        var firstRoute = Assert.IsType<WorkerRouteDecision.RunOnWorker>(coordinator.Route("Draw a portrait"));
        var (first, prompt1, spawned1) = firstRoute;
        Assert.True(spawned1);
        Assert.Equal("Draw a portrait", prompt1);
        first.Draft = "Portrait draft";
        first.Previous = new() { "Turn 1" };
        first.BeginTask(prompt1, new CorrectionTarget(AppName: "Excalidraw", Objective: prompt1, Mode: "Drawing"));

        var secondRoute = Assert.IsType<WorkerRouteDecision.RunOnWorker>(
            coordinator.Route("While you're doing that, check weather"));
        var (second, prompt2, spawned2) = secondRoute;
        Assert.True(spawned2);
        Assert.NotSame(first, second);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(2, coordinator.Workers.Count);
        Assert.Equal(new[] { "Turn 1" }, second.Previous);

        second.Draft = "Weather draft";
        second.Previous.Add("Turn 2");
        second.BeginTask(prompt2, new CorrectionTarget(AppName: "Safari", Objective: prompt2));

        Assert.Equal("Portrait draft", first.Draft);
        Assert.Equal("Weather draft", second.Draft);
        Assert.Equal(new[] { "Turn 1" }, first.Previous);
        Assert.Equal("Excalidraw", first.CorrectionTarget?.AppName);
        Assert.Equal("Safari", second.CorrectionTarget?.AppName);
    }

    [Fact]
    public void TestFocusModeAndForegroundChangeTracking_SD13()
    {
        var coordinator = new WorkerCoordinator { FocusMode = FocusMode.KeepFocusInAirglide };

        var (worker, prompt, _) = Assert.IsType<WorkerRouteDecision.RunOnWorker>(coordinator.Route("Draft diagram"));
        Assert.Equal(FocusMode.KeepFocusInAirglide, worker.FocusMode);
        worker.BeginTask(prompt, new CorrectionTarget(AppName: "Notes", WindowTitle: "Scratch", Objective: prompt));

        var clean = worker.RecordFocusObservation("Airglide", "Airglide", "Airglide", "Airglide");
        Assert.False(clean.ForegroundChanged);
        Assert.False(clean.Interfered);

        var stolen = worker.RecordFocusObservation("Airglide", "Airglide", "Notes", "Notes");
        Assert.True(stolen.ForegroundChanged);
        Assert.True(stolen.Interfered);
        Assert.Equal(2, worker.FocusObservations.Count);

        var routed = coordinator.Route("Make the boxes larger", targetWorkerID: worker.Id,
            source: CorrectionSource.Typed, asCorrection: true, activeWindow: "Airglide");
        var (target, correction) = Assert.IsType<WorkerRouteDecision.CorrectWorker>(routed);
        Assert.Same(worker, target);
        Assert.Equal("Make the boxes larger", correction.Text);
        Assert.Single(worker.PendingCorrections);
        Assert.Equal("Make the boxes larger", worker.ConsumeNextCorrection()?.Text);
        Assert.Empty(worker.PendingCorrections);
    }

    [Fact]
    public void TestSteeringSecondTaskAndCancellationIsolation_SD50()
    {
        var coordinator = new WorkerCoordinator();
        var lane = new WorkLane();
        var t0 = Epoch.AddSeconds(1_000);

        var goalWorker = Assert.IsType<WorkerRouteDecision.RunOnWorker>(
            coordinator.Route("Click plus and turn on Goal")).Worker;
        var goalTarget = new CorrectionTarget(AppName: "ChatGPT", BundleIdentifier: "com.openai.chat",
            WindowTitle: "Project", Objective: "Run Goal mode", Mode: "Goal");
        goalWorker.BeginTask("Click plus and turn on Goal", goalTarget, t0);
        goalWorker.RecordConfirmedChange("Selected Goal mode and submitted objective", at: t0.AddSeconds(5));
        goalWorker.MarkHostTaskActive(mode: "Goal", objective: "Run Goal mode", appName: "ChatGPT",
            bundleIdentifier: "com.openai.chat", at: t0.AddSeconds(6));
        goalWorker.Fly(new Step("point", X: 0.3, Y: 0.4), new CGSize(1000, 800));

        var musicWorker = Assert.IsType<WorkerRouteDecision.RunOnWorker>(
            coordinator.Route("Also, play relaxing music")).Worker;
        musicWorker.BeginTask("play relaxing music",
            new CorrectionTarget(AppName: "NetEase Music", Objective: "Play relaxing music"), t0.AddSeconds(15));

        // Withdraw only the music request.
        coordinator.CancelWorker(musicWorker.Id, reason: "Withdrawn by user", inputLane: lane, at: t0.AddSeconds(20));

        Assert.Equal(WorkerStatus.Cancelled, musicWorker.Status);
        Assert.Equal("Withdrawn by user", musicWorker.History[^1].CancellationReason);
        Assert.Null(musicWorker.Flight);

        // The Goal worker and its running host timer must persist untouched.
        Assert.Equal(WorkerStatus.Running, goalWorker.Status);
        Assert.Equal("Selected Goal mode and submitted objective", goalWorker.LastConfirmedChange);
        Assert.NotNull(goalWorker.Flight);
        Assert.True(goalWorker.CorrectionTarget?.HostTaskActive);
        Assert.Equal(60, goalWorker.HostTaskElapsed(t0.AddSeconds(66)));

        // If the controller for the host task is later stopped, record the truthful host-task note.
        coordinator.CancelWorker(goalWorker.Id, reason: "Exited controller", at: t0.AddSeconds(70));
        Assert.Equal(WorkerStatus.Cancelled, goalWorker.Status);
        Assert.Contains("ChatGPT", goalWorker.History[^1].HostTaskNote);
    }

    [Fact]
    public void TestListingCurrentPendingAndHistoricalWork_SD55()
    {
        var coordinator = new WorkerCoordinator();
        var t0 = Epoch.AddSeconds(2_000);

        // Historical completed task (archived after closing worker).
        var doneWorker = Assert.IsType<WorkerRouteDecision.RunOnWorker>(coordinator.Route("Play GeoGuessr")).Worker;
        ulong doneGen = doneWorker.BeginTask("Play GeoGuessr", at: t0);
        Assert.True(doneWorker.Complete(new Reply("Finished round"), doneGen,
            confirmedChange: "Completed GeoGuessr round", at: t0.AddSeconds(30)));
        coordinator.RemoveWorker(doneWorker.Id, at: t0.AddSeconds(35));

        // Active drawing worker.
        var drawWorker = Assert.IsType<WorkerRouteDecision.RunOnWorker>(coordinator.Route("Draw portrait")).Worker;
        drawWorker.BeginTask("Draw portrait", at: t0.AddSeconds(40));
        drawWorker.RecordConfirmedChange("Sketched portrait outline", at: t0.AddSeconds(50));

        // Queued second worker with a pending correction.
        var queuedWorker = Assert.IsType<WorkerRouteDecision.RunOnWorker>(
            coordinator.Route("Meanwhile, organize notes")).Worker;
        queuedWorker.BeginTask("organize notes", at: t0.AddSeconds(55));
        queuedWorker.SetStatus(WorkerStatus.Queued, "Waiting for desktop", t0.AddSeconds(56));
        queuedWorker.EnqueueCorrection("Group by date", at: t0.AddSeconds(57));

        // Requesting the task list must not stop the drawing worker.
        var queryDecision = Assert.IsType<WorkerRouteDecision.QueryTasks>(
            coordinator.Route("Please keep drawing though. List the current tasks"));
        Assert.Equal(TaskListQuery.CurrentTasks, queryDecision.Query);
        Assert.True(queryDecision.KeepRunning);
        Assert.Equal(WorkerStatus.Running, drawWorker.Status);

        Assert.Equal(TaskListQuery.FullHistory, TaskListQuery.Parse("List everything so far"));
        Assert.Equal(TaskListQuery.FullHistory, TaskListQuery.Parse("What have we done today?"));

        coordinator.SetHistoryReconstructionPending(true);
        var snapshot = coordinator.Snapshot(t0.AddSeconds(60));
        Assert.Single(snapshot.Current);
        Assert.Equal("Draw portrait", snapshot.Current[0].Prompt);
        Assert.Equal("Sketched portrait outline", snapshot.Current[0].LastConfirmedChange);

        Assert.Equal(2, snapshot.Pending.Count); // queued worker + queued correction
        Assert.Single(snapshot.Historical);
        Assert.Equal("Play GeoGuessr", snapshot.Historical[0].Prompt);

        string report = snapshot.FormattedReport(includeHistory: true);
        Assert.Contains("CURRENT TASKS", report);
        Assert.Contains("PENDING", report);
        Assert.Contains("History list pending", report);
        Assert.Contains("HISTORY", report);
        Assert.Contains("Sketched portrait outline", report);
        Assert.Contains("Completed GeoGuessr round", report);

        // Clearing the overview note is separate from stopping work.
        coordinator.SetOverviewNote(report);
        Assert.NotNull(coordinator.OverviewNote);
        coordinator.ClearOverviewNote();
        Assert.Null(coordinator.OverviewNote);
        Assert.Equal(WorkerStatus.Running, drawWorker.Status);
    }

    [Fact]
    public void TestStaleCompletionAfterCancelAndRedirectRejected()
    {
        var worker = new Worker();
        ulong gen1 = worker.BeginTask("Scroll menu");
        worker.Cancel("User stopped");

        Assert.False(worker.IsCurrent(gen1));
        Assert.False(worker.Complete(new Reply("Stale"), gen1));
        Assert.False(worker.Fail("Stale error", gen1));
        Assert.Equal(WorkerStatus.Cancelled, worker.Status);
        Assert.Null(worker.Result);
        Assert.Null(worker.Error);

        ulong gen2 = worker.BeginTask("Scroll down");
        ulong gen3 = worker.Redirect("Scroll less");
        Assert.NotEqual(gen2, gen3);
        Assert.False(worker.Complete(new Reply("Old scroll"), gen2));
        Assert.True(worker.Complete(new Reply("Adjusted scroll"), gen3));
        Assert.Equal("Adjusted scroll", worker.Result?.Text);
        Assert.Equal(3, worker.History.Count);
        Assert.Equal("Redirected", worker.History[1].CancellationReason);
    }

    [Fact]
    public void TestDeniedAccessFailureAndRetry()
    {
        var worker = new Worker();
        ulong gen1 = worker.BeginTask("Click Save");
        Assert.True(worker.Fail("Enable Accessibility in Airglide → Permissions.", gen1));
        Assert.Equal(WorkerStatus.Failed, worker.Status);
        Assert.Equal("Enable Accessibility in Airglide → Permissions.", worker.Error);

        ulong? gen2 = worker.Retry(gen1);
        Assert.NotNull(gen2);
        Assert.Equal(1, worker.RetryCount);
        Assert.Equal(WorkerStatus.Running, worker.Status);
        Assert.Null(worker.Error);
        Assert.True(worker.Complete(new Reply("Pressed Save"), gen2.Value));
        Assert.Equal(WorkerStatus.Completed, worker.Status);
        Assert.Equal("Pressed Save", worker.LastConfirmedChange);
    }

    [Fact]
    public void TestWorkLaneSecondTaskProgressDuringWaitingAndTargetedCancel() => MainActor.Run(async () =>
    {
        var lane = new WorkLane();
        var w1 = new Worker();
        var w2 = new Worker();
        var w3 = new Worker();

        int initialRevision = lane.Revision;
        var events = new List<string>();
        var release = new TaskCompletionSource();

        var t1 = lane.Run(w1.Id, async () =>
        {
            events.Add("w1:start");
            await release.Task;
            lane.DidChangeDesktop(w1.Id);
            events.Add("w1:end");
        });
        while (!lane.Occupied) await Task.Yield();
        Assert.Equal(w1.Id, lane.ActiveWorkerID);

        // Worker 2 does non-lane progress while Worker 1 occupies the shared input lane.
        w2.BeginTask("Second task");
        w2.RecordConfirmedChange("Prepared second task while lane occupied");
        Assert.NotNull(w2.LastConfirmedChange);

        var t2 = lane.Run(w2.Id, () =>
        {
            events.Add("w2:start");
            return Task.CompletedTask;
        });
        var t3 = lane.Run(w3.Id, () =>
        {
            Assert.False(lane.IsCurrent(initialRevision));
            Assert.Equal(w1.Id, lane.LastChangedByWorkerID);
            events.Add("w3:start");
            return Task.CompletedTask;
        });
        while (lane.WaiterCount < 2) await Task.Yield();
        Assert.Equal(new[] { w2.Id, w3.Id }, lane.WaitingWorkerIDs);

        // Cancel only w2's queued wait; w1 and w3 must finish cleanly.
        int cancelled = lane.CancelWaiters(w2.Id);
        Assert.Equal(1, cancelled);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => t2);

        release.SetResult();
        await t1;
        await t3;

        Assert.Equal(new[] { "w1:start", "w1:end", "w3:start" }, events);
        Assert.False(lane.Occupied);
        Assert.Null(lane.ActiveWorkerID);
        Assert.Equal(initialRevision + 1, lane.Revision);
    });

    [Fact]
    public void TestWorkLanePreCancelledWaiterDoesNotHang() => MainActor.Run(async () =>
    {
        var lane = new WorkLane();
        var owner = new Worker();
        var cancelled = new Worker();
        var survivor = new Worker();
        var release = new TaskCompletionSource();

        var ownerTask = lane.Run(owner.Id, () => release.Task);
        while (!lane.Occupied) await Task.Yield();

        using var stop = new CancellationTokenSource();
        var cancelledTask = lane.Run(cancelled.Id, () =>
        {
            Assert.Fail("Pre-cancelled waiter should never run");
            return Task.CompletedTask;
        }, stop.Token);
        stop.Cancel();

        var survivorTask = lane.Run(survivor.Id, () => Task.FromResult("ok"));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelledTask);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => lane.Run(cancelled.Id, () =>
        {
            Assert.Fail("A worker cancelled before asking should never run");
            return Task.CompletedTask;
        }, stop.Token));

        release.SetResult();
        await ownerTask;
        string result = await survivorTask;
        Assert.Equal("ok", result);
        Assert.False(lane.Occupied);
    });
}
