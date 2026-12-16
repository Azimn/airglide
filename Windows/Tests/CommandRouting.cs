using System;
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
