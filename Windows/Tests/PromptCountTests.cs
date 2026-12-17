using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit.Abstractions;

namespace Airglide;

/// Plays whole tasks through the session, its planner and the review policy on a fake desktop,
/// and writes down each review the person is asked to answer, in order.
sealed class PromptCounter
{
    public readonly Session Session;
    public readonly FakeDesktop Desktop;
    public readonly List<string> Asked = new();
    public readonly List<string> Replies = new();
    public readonly string Folder = Path.Combine(Path.GetTempPath(), "airglide-prompts-" + Guid.NewGuid().ToString("N")[..8]);

    public PromptCounter(Profile? profile = null)
    {
        (Session, Desktop, _) = Sessions.Make(profile);
        Desktop.Tool = Perform;
    }

    // A chart keeps a real picture, so that a draft can attach it. The other tools only report.
    static Result Perform(Step command, Worker worker)
    {
        if (command.Action is not ("bar" or "donut")) return new(command.Action);
        var chart = worker.Tools.Chart(command);
        worker.Tools.KeepChart(command, chart, ChartArtRenderer.RenderPNG(new ChartArt(chart)).Data);
        return new($"Opened {chart.Title} in Airglide");
    }

    /// Says or types one line, answers each review it asks for and waits until the task has ended.
    public async Task<string> Say(string line, bool spoken = true, Action<Session>? answer = null)
    {
        Session.Submit(line, spoken);
        var worker = Session.Current;
        for (int i = 0; i < 3000 && (worker.Running || Session.Pending != null); i++)
        {
            if (Session.Pending is { } pending)
            {
                Asked.Add(pending.Message);
                (answer ?? (session => session.Approve()))(Session);
            }
            Desktop.Clock.Advance(100);
            await Task.Delay(1);
        }
        Assert.False(worker.Running, line + " · " + worker.Progress);
        string reply = Session.Reply?.Text ?? Session.Status;
        Replies.Add(line + " → " + reply);
        return reply;
    }
}

/// How many reviews each everyday task asks for, measured end to end.
public class PromptCountTests
{
    readonly ITestOutputHelper output;
    public PromptCountTests(ITestOutputHelper output) => this.output = output;

    void Report(PromptCounter counter)
    {
        foreach (string reply in counter.Replies) output.WriteLine("said: " + reply);
        foreach (string asked in counter.Asked) output.WriteLine("asked: " + asked);
        output.WriteLine("reviews: " + counter.Asked.Count);
    }

    [Fact]
    public void VoiceRepliesAskNothing() => MainActor.Run(async () =>
    {
        var counter = new PromptCounter();
        foreach (string line in new[] { "Can you hear me?", "Write that in red.", "Make it way bigger.", "Get rid of that." })
            await counter.Say(line);
        Report(counter);
        Assert.Empty(counter.Asked);
    });

    [Fact]
    public void AChartFromSpokenNumbersAndItsPieChart() => MainActor.Run(async () =>
    {
        // A new chart needs a model: the Windows tools model plans it.
        var counter = new PromptCounter(Profile.Local);
        var model = counter.Session.Answering();
        model.Replies.Enqueue("""{"action":"bar","title":"Status","labels":["Live","Fixture","Partial","Reference","Blocked"],"values":[2,44,20,3,1]}""");
        await counter.Say("Make a bar chart with Live 2, Fixture 44, Partial 20, Reference 3, Blocked 1.");
        await counter.Say("Make it a pie chart.");
        Report(counter);
        Assert.Equal(new[] { "Opened Status in Airglide", "Opened Status in Airglide" },
            counter.Replies.Select(reply => reply[(reply.IndexOf('→') + 2)..]));
        Assert.Empty(counter.Asked);
    });

    [Fact]
    public void APieChartInAVisionProfileWithDesktopActions() => MainActor.Run(async () =>
    {
        var counter = new PromptCounter(new Profile { Model = "vision", Control = true, ScreenContext = true });
        var bars = new Step("bar", Title: "Status", Labels: new[] { "Live", "Fixture" }, Values: new[] { 2d, 44d });
        counter.Session.Current.Tools.KeepChart(bars, counter.Session.Current.Tools.Chart(bars), new byte[] { 1 });
        await counter.Say("Make it a pie chart.");
        Report(counter);
        Assert.Equal(new[] { "Drawing chart" }, counter.Asked);
    });

    [Fact]
    public void AnEmailDraftOfTheChart() => MainActor.Run(async () =>
    {
        var counter = new PromptCounter(Profile.Local);
        var model = counter.Session.Answering();
        model.Replies.Enqueue("""{"action":"bar","title":"Status","labels":["Live","Fixture"],"values":[2,44]}""");
        await counter.Say("Make a bar chart with Live 2, Fixture 44.");
        counter.Asked.Clear();
        string reply = await counter.Say("Draft the chart for ana@example.com");
        Report(counter);
        Assert.StartsWith("Saved unsent chart draft for ana@example.com", reply);
        Assert.Equal(new[] { "Save an unsent email with the last chart attached · Draft the chart for ana@example.com" }, counter.Asked);
    });

    [Fact]
    public void ADiagramAsksNothing() => MainActor.Run(async () =>
    {
        var counter = new PromptCounter();
        foreach (string line in new[] { "Draw what we talk about.", "Add to diagram: speech under voice control.", "Export diagram as PNG." })
            await counter.Say(line);
        Report(counter);
        Assert.Empty(counter.Asked);
    });

    [Fact]
    public void AClockAsksAtEachStep() => MainActor.Run(async () =>
    {
        var counter = new PromptCounter();
        await counter.Say("Draw a clock.");
        counter.Session.Current.Editor.OutputDirectory = counter.Folder;
        await counter.Say("Set the clock to 10:10.");
        string saved = await counter.Say("Save the clock as Meridian.");
        Report(counter);
        Assert.StartsWith("Saved", saved);
        Assert.Equal(new[]
        {
            "Edit or save locally · Draw a clock.", "Edit or save locally · Set the clock to 10:10.",
            "Edit or save locally · Save the clock as Meridian."
        }, counter.Asked);
    });

    [Fact]
    public void SwitchingAppsAndPressingCalculatorKeys() => MainActor.Run(async () =>
    {
        var counter = new PromptCounter();
        await counter.Say("Switch to Edge.");
        await counter.Say("Switch to Calculator.");
        counter.Desktop.Front = "Calculator";
        foreach (string digit in new[] { "7", "8", "9" }) counter.Desktop.Controls.Add(new FakeControl { Name = digit });
        foreach (string digit in new[] { "7", "8", "9" }) await counter.Say($"Click {digit} in Calculator.");
        Report(counter);
        Assert.Equal(new[] { 1, 1, 1 }, counter.Desktop.Controls.Select(control => control.Presses));
        Assert.Equal(new[] { "Click “7” in Calculator", "Click “8” in Calculator", "Click “9” in Calculator" }, counter.Asked);
    });

    [Fact]
    public void ChartingTheSelectedTable() => MainActor.Run(async () =>
    {
        var counter = new PromptCounter();
        counter.Desktop.Front = "Notepad";
        counter.Desktop.Selected = "Live\t2\nFixture\t44\nPartial\t20\nReference\t3\nBlocked\t1";
        string reply = await counter.Say("Chart selected table.");
        Report(counter);
        Assert.Equal("Opened Selected table in Airglide", reply);
        Assert.Equal(new[] { "Read the selected text and use it locally · Chart selected table." }, counter.Asked);
    });

    static PromptCounter Vision(ScreenDriver driver)
    {
        var counter = new PromptCounter(new Profile { Model = "vision", Control = true, ScreenContext = true });
        counter.Desktop.CanCapture = true;
        counter.Desktop.Front = "Notepad";
        counter.Desktop.Screen = new Desktop(1, new CGRect(0, 0, 1000, 800), driver: driver);
        return counter;
    }

    static void ThreeSteps(FakeModel model)
    {
        model.Replies.Enqueue("""{"action":"click","x":0.5,"y":0.5,"message":"Put the cursor in the page"}""");
        model.Replies.Enqueue("""{"action":"type","text":"Shopping list"}""");
        model.Replies.Enqueue("""{"action":"key","text":"return"}""");
        model.Replies.Enqueue("""{"action":"done","message":"Wrote the heading"}""");
    }

    [Fact]
    public void AModelPlanningThreeStepsInAVisionProfile() => MainActor.Run(async () =>
    {
        var driver = new ScreenDriver();
        var counter = Vision(driver);
        ThreeSteps(counter.Session.Answering());
        string reply = await counter.Say("In Notepad, write Shopping list as a heading.");
        Report(counter);
        Assert.Equal("Wrote the heading", reply);
        Assert.Equal(new[] { "click 500,400", "text Shopping list", "key " }, driver.Sent);
        Assert.Equal(new[] { "Click at the pointer", "Type “Shopping list”", "Press return" }, counter.Asked);
    });

    [Fact]
    public void RequestsThatNameNoAppOrWereHeardAfterAFix() => MainActor.Run(async () =>
    {
        var counter = new PromptCounter();
        counter.Desktop.Front = "Calculator";
        counter.Desktop.Controls.Add(new FakeControl { Name = "7" });
        await counter.Say("Click 7.");
        await counter.Say("Click 7 and Calculator.");
        await counter.Say("Type 42");
        counter.Desktop.Front = "Notepad";
        counter.Desktop.Selected = "Live\t2\nFixture\t44";
        await counter.Say("Chart select a table.");
        Report(counter);
        Assert.Equal(new[]
        {
            "Click “7” in Calculator", "Click “7” in Calculator", "Insert “42” in Calculator",
            "Read the selected text and use it locally · Chart select a table."
        }, counter.Asked);
    });
}
