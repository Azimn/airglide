using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Airglide;

public class CommandRouting
{
    [Fact]
    public void TestHistoryRequiresReviewBeforeDisplayingEarlierPrompts() => MainActor.Run(async () =>
    {
        var (session, _, _) = Sessions.Make();
        try
        {
            session.Submit("Can you hear me?");
            session.Submit("Show my task history");
            for (int i = 0; i < 100 && session.Pending == null; i++) await Task.Delay(10);
            var review = session.Pending;
            Assert.NotNull(review);
            Assert.DoesNotContain("hear me", review!.Message);
            Assert.Null(session.Reply);
            session.Approve();
            await session.Current.Finished();
            Assert.True(session.Reply?.Text.Contains("Can you hear me?") == true);
            Assert.Empty(session.Current.Previous);
            Assert.True(session.Current.LocalOnlyReply);
        }
        finally { session.Stop(); }
    });

    [Fact]
    public void TestDeniedReviewCancelsOnlyThatRequest() => MainActor.Run(async () =>
    {
        var (session, _, _) = Sessions.Make();
        session.Submit("Can you hear me?");
        var first = session.Current;
        session.Submit("Show my task history");
        for (int i = 0; i < 100 && session.Pending == null; i++) await Task.Delay(10);
        var waiting = session.PendingWorker;
        Assert.NotNull(waiting);
        Assert.Equal(WorkerStatus.WaitingForApproval, waiting!.Status);
        var task = waiting.Task;
        session.DenyReview();
        await task!.Value;
        Assert.Null(session.Pending);
        Assert.Equal(WorkerStatus.Cancelled, waiting.Status);
        Assert.Null(waiting.Result);
        Assert.Null(waiting.Error);
        Assert.Equal("I can read your message", first.Result?.Text);
        Assert.False(session.InputLane.Occupied);
        session.Stop();
    });

    [Fact]
    public void TestApprovalIsSpentOnTheTargetItWasGivenFor() => MainActor.Run(async () =>
    {
        var (session, desktop, _) = Sessions.Make();
        session.Submit("Can you hear me?");
        session.Submit("Show my task history");
        for (int i = 0; i < 100 && session.Pending == null; i++) await Task.Delay(10);
        var waiting = session.PendingWorker!;
        Assert.Equal(waiting.Id, session.ReviewGate.ActiveWorkerID);
        Assert.Equal(session.Pending!.Message, session.ReviewGate.ActiveRequest?.ActionLabel);
        desktop.FrontProcess = 43;
        session.Approve();
        await waiting.Finished();
        Assert.Null(waiting.Result);
        Assert.NotNull(waiting.Error);
        Assert.Equal(WorkerStatus.Failed, waiting.Status);
        Assert.Null(session.Pending);
        session.Stop();
    });

    [Fact]
    public void TestProviderUsagePausesOnlyAffectedWorkerAndPreservesNewDraft() => MainActor.Run(async () =>
    {
        var (session, _, _) = Sessions.Make();
        var worker = session.Current;
        worker.Draft = "Original";
        var metadata = ProviderLimitParser.ExtractMetadata(200, new Dictionary<string, string>
        {
            ["x-ratelimit-limit-requests"] = "100", ["x-ratelimit-remaining-requests"] = "40"
        }, Array.Empty<byte>(), Profile.Chat);
        var paused = session.HandleUsage(metadata, worker);
        for (int i = 0; i < 40 && !session.UsagePaused(worker); i++) await Task.Delay(10);
        Assert.True(session.UsagePaused(worker));
        Assert.Equal(WorkerStatus.Paused, worker.Status);
        Assert.Equal(60, session.Allowance(worker).ActivePause?.UsagePercent);
        worker.Draft = "Revised";
        Assert.True(session.ResumeUsage(worker, UsageRecoveryAction.ContinueWork));
        await paused;
        Assert.Equal("Revised", worker.Draft);
        Assert.False(session.UsagePaused(worker));
        Assert.Null(session.Allowance(worker).ActivePause);
        Assert.Equal(WorkerStatus.Running, worker.Status);
        var second = new Worker();
        var stopped = session.HandleUsage(metadata, second);
        for (int i = 0; i < 40 && !session.UsagePaused(second); i++) await Task.Delay(10);
        Assert.Equal(WorkerStatus.Paused, second.Status);
        second.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stopped);
        Assert.False(session.UsagePaused(second));
        Assert.Equal(WorkerStatus.Running, worker.Status);
    });

    [Fact]
    public void TestIndependentRequestsDoNotInheritConversation() => MainActor.Run(() =>
    {
        var (session, _, _) = Sessions.Make();
        session.Submit("Can you hear me?");
        session.Current.Previous.Add("Private context");
        session.Submit("Meanwhile, can you hear me?");
        Assert.DoesNotContain("Private context", session.Current.Previous);
        Assert.Equal(2, session.Workers.Count);
        var alpha = session.Workers[0];
        var beta = session.Current;
        alpha.BeginTask("Alpha");
        beta.BeginTask("Beta");
        session.Submit("Stop the first task");
        Assert.Same(beta, session.Current);
        Assert.Equal(WorkerStatus.Running, beta.Status);
        Assert.Equal("", session.Status);
        Assert.Equal(WorkerStatus.Cancelled, alpha.Status);
        Assert.Equal("Stopped", alpha.Progress);
        return Task.CompletedTask;
    });
}
