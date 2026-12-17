using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Airglide;

/// What reviews and replies say: the data line for who chose a step, tab commands where there are no tabs, and
/// the reply to a chart type change.
public class ReviewTextTests
{
    const string Offline = "Offline mode: no screen or audio data is sent to an external provider.";

    static string Provider(string kind) => kind == Profile.Tools
        ? "Airglide keeps screenshots and audio in memory for the active request; configured endpoint retention follows that server's policy."
        : $"Airglide does not retain audio or screen captures after the request; requests sent to {kind} follow your provider account's data policy.";

    // The data line each origin gets in each profile: only a model's own step names the provider.
    [Theory]
    [InlineData("Person", ReviewPolicy.Demo)]
    [InlineData("Person", Profile.Chat)]
    [InlineData("Person", Profile.Tools)]
    [InlineData("PersonAfterFix", Profile.Anthropic)]
    [InlineData("Rule", Profile.Gemini)]
    [InlineData("Model", Profile.Chat)]
    [InlineData("Model", Profile.Tools)]
    [InlineData("Model", Profile.Anthropic)]
    public void EveryReviewStatesWhatThatStepSends(string origin, string provider)
    {
        var chooser = Enum.Parse<Chooser>(origin);
        string expected = chooser == Chooser.Model ? Provider(provider) : provider == ReviewPolicy.Demo ? Offline : DataBoundaryNotice.NothingSent;
        var context = new ReviewContext("close this tab", provider, "Notepad", "Notepad") { Chooser = chooser };
        string Line(ReviewDecision decision) => Assert.IsType<ReviewDecision.RequireReview>(decision).Request.DataBoundary.LocalRetentionNote;
        // A shortcut, a typed edit, a selection heard after a fix, the task history and an unknown tool.
        Assert.Equal(expected, Line(ReviewPolicy.Evaluate(new Step("shortcut", Text: "close tab"), context)));
        Assert.Equal(expected, Line(ReviewPolicy.EvaluateKind("type", "Insert “hi” in Notepad", "hi", context)));
        Assert.Equal(expected, Line(ReviewPolicy.EvaluateKind("selection", "Read the selected text and use it locally", "",
            context with { Chooser = chooser == Chooser.Model ? Chooser.Model : Chooser.PersonAfterFix })));
        Assert.Equal(expected, Line(ReviewPolicy.EvaluateKind("history", "Show 2 earlier tasks on screen", "", context)));
        Assert.Equal(expected, Line(ReviewPolicy.EvaluateCommand(new Step("format-disk"), context)));
        // A chart or a draft runs, and its passing check says the same.
        var shield = Assert.IsType<ReviewDecision.Allow>(ReviewPolicy.EvaluateCommand(new Step("bar"), context)).Notice;
        Assert.Equal(expected, shield?.LocalRetentionNote);
    }

    [Fact]
    public void AnOfflineCommandInATextOnlyProfileSaysNothingIsSent() => MainActor.Run(async () =>
    {
        var (session, desktop, model) = EverydayRequests.Make(new Profile { Kind = Profile.Chat, Model = "gpt-4o" }, "Microsoft Edge");
        string? line = null;
        await EverydayRequests.Drive(session, desktop, "Close this tab.", beforeAllowing: _ => line = session.ReviewGate.ActiveRequest?.DataBoundary.LocalRetentionNote);
        Assert.Equal(DataBoundaryNotice.NothingSent, line);
        Assert.Empty(model.Asked);
        Assert.Equal(new[] { "keys ctrl+w" }, desktop.Driver.Sent);
        // The same shortcut chosen by the model names the provider.
        model.Replies.Enqueue("""{"action":"shortcut","text":"close tab"}""");
        await EverydayRequests.Drive(session, desktop, "please close the tab I'm looking at",
            beforeAllowing: _ => line = session.ReviewGate.ActiveRequest?.DataBoundary.LocalRetentionNote);
        Assert.Equal(Provider(Profile.Chat), line);
    });

    [Fact]
    public void TheAppsKnownToHaveTabs()
    {
        foreach (var (name, identity) in new[]
        {
            ("Microsoft Edge", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"), ("Google Chrome", "Google Chrome"),
            ("Firefox", @"C:\Program Files\Mozilla Firefox\firefox.exe"), ("Brave", @"C:\Brave\brave.exe"), ("Opera", @"C:\Opera\opera.exe"),
            ("Vivaldi", @"C:\Vivaldi\vivaldi.exe"), ("Arc", @"C:\Arc\Arc.exe"), ("Terminal", "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App"),
            ("Visual Studio Code", @"C:\VS Code\Code.exe"), ("Notepad++", @"C:\Notepad++\notepad++.exe")
        })
            Assert.True(TabbedApps.Known(name, identity), name);
        // Notepad and File Explorer have tabs only on some builds, so their window decides, as for apps not listed.
        foreach (var (name, identity) in new[]
        {
            ("Notepad", @"C:\Windows\System32\notepad.exe"), ("Notepad", "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App"),
            ("File Explorer", @"C:\Windows\explorer.exe"), ("Calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"),
            ("Windows Command Processor", @"C:\Windows\System32\cmd.exe")
        })
            Assert.False(TabbedApps.Known(name, identity), name);
        Assert.Equal(new[] { "close tab", "new tab", "reopen tab", "next tab", "previous tab" },
            Shortcut.All.Where(TabbedApps.Needs).Select(shortcut => shortcut.Name));
        Assert.Equal("Notepad has no tabs. Say “close this window” to close it.", TabbedApps.NoTabs("Notepad", Shortcut.Find("close tab")!));
        Assert.Equal("Notepad has no tabs. Say “open a new window” to open another window.", TabbedApps.NoTabs("Notepad", Shortcut.Find("new tab")!));
        Assert.Equal("Notepad has no tabs.", TabbedApps.NoTabs("Notepad", Shortcut.Find("next tab")!));
    }

    [Fact]
    public void ATabCommandForAnAppWithoutTabsPressesNothing() => MainActor.Run(async () =>
    {
        var (session, desktop, _) = EverydayRequests.Make(null, "Notepad");
        foreach (var (words, said) in new[]
        {
            ("close this tab", "Notepad has no tabs. Say “close this window” to close it."),
            ("open a new tab", "Notepad has no tabs. Say “open a new window” to open another window."),
            ("next tab", "Notepad has no tabs.")
        })
        {
            Assert.Empty(await EverydayRequests.Drive(session, desktop, words));
            Assert.Equal(said, session.Current.Error);
        }
        // Closing the window is still there, behind its review.
        Assert.Single(await EverydayRequests.Drive(session, desktop, "close this window"));
        Assert.Equal(new[] { "keys alt+f4" }, desktop.Driver.Sent);

        // A model that chooses a tab command for an app without tabs is refused the same way.
        var (vision, screen, model) = EverydayRequests.Make(new Profile { Kind = Profile.Chat, Model = "gpt-4o" }, "Notepad");
        model.Replies.Enqueue("""{"action":"key","text":"ctrl+w"}""");
        Assert.Empty(await EverydayRequests.Drive(vision, screen, "please close the tab I'm looking at"));
        Assert.Equal("Notepad has no tabs. Say “close this window” to close it.", vision.Current.Error);
        Assert.Empty(screen.Driver.Sent);

        // A browser has tabs, so the command is reviewed and pressed as before.
        var (browser, edge, _) = EverydayRequests.Make(null, "Microsoft Edge");
        Assert.Equal(new[] { "Press Ctrl+W in Microsoft Edge to close this tab" }, await EverydayRequests.Drive(browser, edge, "close this tab"));
        Assert.Equal(new[] { "keys ctrl+w" }, edge.Driver.Sent);
    });

    [Fact]
    public void AChartTypeChangeSaysWhatItChanged()
    {
        var tools = new Tools();
        var bars = new Step("bar", Labels: new[] { "Live", "Fixture" }, Values: new[] { 2d, 44d });
        var first = tools.Chart(bars);
        Assert.Equal("Opened Overview in Airglide", tools.Shown(first));
        tools.KeepChart(bars, first, new byte[] { 1 });
        foreach (var (words, kind) in new[] { ("make it a pie chart", "pie"), ("make it a donut chart", "donut"), ("make it a bar chart", "bar") })
        {
            var command = Tools.Direct(words)!;
            var chart = tools.Chart(command);
            Assert.Equal($"Changed Overview to a {kind} chart", tools.Shown(chart));
            tools.KeepChart(command, chart, new byte[] { 1 });
        }
        // New numbers are a new chart, and so is the same kind again.
        Assert.Equal("Opened Overview in Airglide", tools.Shown(tools.Chart(bars with { Values = new[] { 3d, 4d } })));
        Assert.Equal("Opened Overview in Airglide", tools.Shown(tools.Chart(new Step("bar"))));
    }
}
