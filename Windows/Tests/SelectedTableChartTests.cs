namespace Airglide;

public class SelectedTableChartTests
{
    static async Task<Worker> Ask(Session session, string request = "Chart selected table")
    {
        session.Submit(request);
        for (int i = 0; i < 200 && session.Pending == null && session.Current.Running; i++) await Task.Delay(1);
        return session.Current;
    }

    [Fact]
    public void AnAllowedTableIsChartedOnceForTheWindowItWasReadFrom() => MainActor.Run(async () =>
    {
        var (session, desktop, _) = Sessions.Make();
        desktop.Selected = "Status, Count\nLive, 2\nFixture, 44";
        var worker = await Ask(session);
        Assert.Equal("Read the selected text and use it locally · Chart selected table", session.Pending?.Message);
        var bound = session.ReviewGate.ActiveRequest?.TargetFingerprint;
        Assert.Equal(desktop.Fingerprint(), bound);
        Assert.Empty(desktop.Calls);
        session.Approve();
        await worker.Finished();
        Assert.Equal(new[] { "direct Chart selected table" }, desktop.Calls);
        Assert.Equal(WorkerStatus.Completed, worker.Status);
        Assert.Null(session.Pending);
    });

    [Fact]
    public void AnotherWindowInFrontAfterAllowOnceStopsTheChart() => MainActor.Run(async () =>
    {
        var (session, desktop, _) = Sessions.Make();
        desktop.Selected = "Live\t2\nFixture\t44";
        var worker = await Ask(session);
        Assert.NotNull(session.Pending);
        desktop.FrontProcess = 43;
        session.Approve();
        await worker.Finished();
        Assert.Equal("The target window or control changed after approval. Action stopped.", worker.Error);
        Assert.Equal(WorkerStatus.Failed, worker.Status);
        Assert.Empty(desktop.Calls);
    });

    [Fact]
    public void ASelectionWithoutNumbersSaysSoAndDrawsNothing() => MainActor.Run(async () =>
    {
        var (session, desktop, _) = Sessions.Make();
        desktop.Selected = "Live\nFixture";
        var worker = await Ask(session);
        session.Approve();
        await worker.Finished();
        Assert.Equal(ChartText.NoNumbers, worker.Error);
        Assert.Equal(ChartText.NoNumbers, session.Status);
        Assert.Empty(desktop.Calls);
    });

    [Fact]
    public void ATableChangedDuringTheReviewIsNotCharted() => MainActor.Run(async () =>
    {
        var (session, desktop, _) = Sessions.Make();
        desktop.Selected = "Live 2\nFixture 44";
        var worker = await Ask(session);
        desktop.Selected = "Live 2\nFixture 45";
        session.Approve();
        await worker.Finished();
        Assert.Equal("The selection changed. Check the document and try again.", worker.Error);
        Assert.Empty(desktop.Calls);
    });
}
