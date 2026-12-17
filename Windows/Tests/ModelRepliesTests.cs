using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Airglide;

/// What Airglide shows when a model answers a request to act with words only. Model replies here are fixtures written
/// by hand in each provider's wire format. They are not recordings of live models.
[Collection("Everyday requests")]
public class ModelRepliesTests
{
    static readonly Profile Vision = new() { Kind = Profile.Chat, Model = "gpt-4o", ScreenContext = true, Control = true };
    static readonly Profile Text = new() { Kind = Profile.Chat, Model = "qwen2.5:3b", Endpoint = "http://127.0.0.1:11434/v1/chat/completions" };

    /// Every provider type: the vision contract, the text contract of new profiles, and the Windows tools contract.
    static readonly Profile[] Providers =
    {
        Vision,
        new() { Kind = Profile.Anthropic, Endpoint = Profile.Endpoints[Profile.Anthropic], Model = "claude-sonnet-4", ScreenContext = true, Control = true },
        new() { Kind = Profile.Gemini, Endpoint = Profile.Endpoints[Profile.Gemini], Model = "gemini-2.5-pro", ScreenContext = true, Control = true },
        new() { Kind = Profile.Custom, Endpoint = Profile.Endpoints[Profile.Custom], Path = "output", ScreenContext = true, Control = true },
        Text,
        new() { Kind = Profile.Tools, Endpoint = Profile.Endpoints[Profile.Tools], Model = "qwen2.5-7b-instruct" },
        Profile.Local
    };

    static bool Tools(Profile profile) => profile.Kind == Profile.Tools;
    static bool Sees(Profile profile) => profile.Kind != Profile.Tools && profile.UsesScreen;

    // Words as each contract carries them: an answer for the Windows tools, a done message for the others.
    static string Words(Profile profile, string text, string style = "") => Tools(profile)
        ? new JsonObject { ["action"] = "answer", ["text"] = text }.ToJsonString()
        : style.Length == 0 ? new JsonObject { ["action"] = "done", ["message"] = text }.ToJsonString()
        : new JsonObject { ["action"] = "done", ["message"] = text, ["style"] = JsonNode.Parse(style) }.ToJsonString();

    static string Hint(Profile profile) => Sees(profile) ? ActionReply.FollowsVision : ActionReply.Follows;

    static async Task<(Session Session, MatrixDesktop Desktop, WireModel Model)> Ask(Profile profile, string words, params string[] replies)
    {
        var (session, desktop, model) = EverydayRequests.Make(profile, "Google Chrome");
        foreach (string reply in replies[..^1]) model.Replies.Enqueue(reply);
        model.Rest = replies[^1];
        await EverydayRequests.Drive(session, desktop, words);
        return (session, desktop, model);
    }

    [Fact]
    public void AClaimedOpenIsShownAsTheModelsWords()
    {
        foreach (var profile in Providers)
            MainActor.Run(async () =>
            {
                var (session, desktop, model) = await Ask(profile, "open the file menu", Words(profile, "Opened the File menu."));
                Assert.Empty(desktop.Changes);
                Assert.Null(session.Current.Error);
                Assert.Equal("Airglide did nothing on your PC. The model only answered in words: “Opened the File menu.” " + Hint(profile), session.Reply?.Text);
                Assert.Equal(2, model.Asked.Count);
                Assert.Contains(ActionReply.NotDone, model.Asked[1]);
            });
    }

    [Fact]
    public void AClaimedClickIsShownAsTheModelsWords()
    {
        foreach (var profile in Providers)
            MainActor.Run(async () =>
            {
                var (session, desktop, _) = await Ask(profile, "hit the blue square", Words(profile, "Clicked the blue square."));
                Assert.Empty(desktop.Changes);
                Assert.Equal("Airglide did nothing on your PC. The model only answered in words: “Clicked the blue square.” " + Hint(profile), session.Reply?.Text);
            });
    }

    [Fact]
    public void AnEchoOfTheRequestSaysWhatHappenedAndIsNoError()
    {
        foreach (var profile in Providers)
            MainActor.Run(async () =>
            {
                // A small model repeated the words and coloured its bubble red.
                var (session, desktop, _) = await Ask(profile, "close the tab with the video",
                    Words(profile, "Close the tab with the video", """{"color":"#FF0000","background":"#400000"}"""));
                Assert.Empty(desktop.Changes);
                Assert.Null(session.Current.Error);
                Assert.Equal("Airglide did nothing on your PC. The model only repeated your request. " + Hint(profile), session.Reply?.Text);
                Assert.Null(session.Reply?.Style.Color);
                Assert.Null(session.Reply?.Style.Background);
            });
    }

    [Fact]
    public void AnHonestRefusalIsShownAsTheModelsWords()
    {
        foreach (var profile in Providers)
            MainActor.Run(async () =>
            {
                var (session, desktop, _) = await Ask(profile, "close the tab with the video", Words(profile, "I can’t close tabs on your computer."));
                Assert.Empty(desktop.Changes);
                Assert.Equal("Airglide did nothing on your PC. The model only answered in words: “I can’t close tabs on your computer.” " + Hint(profile),
                    session.Reply?.Text);
            });
    }

    [Fact]
    public void APlainQuestionStaysAPlainAnswer()
    {
        foreach (var profile in Providers)
            MainActor.Run(async () =>
            {
                var (session, _, model) = await Ask(profile, "what is the capital of France", Words(profile, "Paris is the capital of France."));
                Assert.Equal("Paris is the capital of France.", session.Reply?.Text);
                Assert.Single(model.Asked);
            });
    }

    [Fact]
    public void AnActionAskedForAfterWordsRunsBehindItsReview()
    {
        foreach (var profile in Providers)
            MainActor.Run(async () =>
            {
                var (session, desktop, _) = await Ask(profile, "close the tab with the video",
                    Words(profile, "Done, the tab is closed."), """{"action":"shortcut","text":"close tab"}""", Words(profile, "Closed the tab."));
                Assert.Equal(new[] { "keys ctrl+w" }, desktop.Driver.Sent);
                Assert.DoesNotContain("tab is closed", session.Reply?.Text);
            });
    }

    [Fact]
    public void WordsAfterAirglideActedInTheSameRequestAreTheResult()
    {
        foreach (var profile in Providers.Where(Sees))
            MainActor.Run(async () =>
            {
                var (session, desktop, model) = await Ask(profile, "close the tab with the video",
                    """{"action":"shortcut","text":"close tab"}""", Words(profile, "Closed the tab."));
                Assert.Equal(new[] { "keys ctrl+w" }, desktop.Driver.Sent);
                Assert.Equal("Closed the tab.", session.Reply?.Text);
                Assert.Equal(2, model.Asked.Count);
            });
    }

    [Fact]
    public void TheRequestsHeardOnTheTestPCRunWithoutTheModel() => MainActor.Run(async () =>
    {
        var (session, desktop, model) = EverydayRequests.Make(Text, "Google Chrome");
        Assert.Equal(new[] { "Press Ctrl+W in Google Chrome to close this tab" }, await EverydayRequests.Drive(session, desktop, "Close this tab."));
        Assert.Single(await EverydayRequests.Drive(session, desktop, "Open Calculator and add 2 and 2."));
        Assert.Equal(new[] { "keys ctrl+w", "tool calculate 2+2" }, desktop.Changes);
        Assert.Empty(model.Asked);
    });

    [Fact]
    public void RequestsToOpenCloseOrPlayAreRequestsToAct()
    {
        foreach (string words in new[] { "open the file menu", "Open Calculator and work out the tip", "launch Spotify", "close Notepad",
                     "switch to Excel", "mute", "pause the video", "turn up the volume", "delete this file" })
            Assert.True(Shortcut.NeedsDesktop(words), words);
        foreach (string words in new[] { "open source licenses explained", "what does mute mean", "playlist ideas for a road trip",
                     "how do I open Calculator", "who opened the first library" })
            Assert.False(Shortcut.NeedsDesktop(words), words);
    }

    [Fact]
    public void TheModelsWordsAreQuotedOrNamedAsAnEcho()
    {
        Assert.Equal("Airglide did nothing on your PC. The model only repeated your request. Hint.",
            ActionReply.Unacted("Close this tab", "Close this tab.", "Hint."));
        Assert.Equal("Airglide did nothing on your PC. The model only repeated your request.",
            ActionReply.Unacted("please close this tab!", "close this tab", ""));
        Assert.Equal("Airglide did nothing on your PC. The model only answered in words: “Calculator opened. Result of 2 + 2 is 4.”",
            ActionReply.Unacted("Calculator opened.\nResult of 2 + 2 is 4.", "Open Calculator and add 2 and 2.", ""));
        Assert.Equal("Airglide did nothing on your PC. The model answered without an action.", ActionReply.Unacted(" ", "close this tab", ""));
        Assert.Null(ActionReply.Spoken(new Step("done", Dismiss: true)));
        Assert.Null(ActionReply.Spoken(new Step("shortcut", Text: "close tab")));
        Assert.Equal("Here", ActionReply.Spoken(new Step("answer", Text: "Here")));
    }

    // Contracts

    [Fact]
    public void ContractsAskForTheActionAndLeaveCautionToAirglide()
    {
        string acting = Provider.Instruction("close the tab", Array.Empty<string>(), Array.Empty<Step>(), control: true);
        string guiding = Provider.Instruction("close the tab", Array.Empty<string>(), Array.Empty<Step>(), control: false);
        string unseen = Provider.Instruction("close the tab", Array.Empty<string>(), Array.Empty<Step>(), control: false, hasImage: false, act: true);
        string handoff = Provider.Instruction("translate this", Array.Empty<string>(), Array.Empty<Step>(), control: false, hasImage: false);
        foreach (string contract in new[] { acting, guiding, unseen, handoff, Airglide.Tools.Instructions })
            foreach (string refusal in new[] { "Only act inside the front app", "Never guess a target", "ask the user to bring it forward",
                         "Inputs can run immediately", "Only act on explicit user requests", "Guide only", "You cannot see or control the desktop",
                         "suggest enabling", "Other:" })
                Assert.DoesNotContain(refusal, contract);
        Assert.Contains("If the app you need is in the background, open it.", acting);
        Assert.Contains("return done with a message that says what you need", acting);
        Assert.Contains("To show a place on the screenshot, use point or highlight.", guiding);
        Assert.Contains("If the request needs to see it, return {\"action\":\"screen\"}.", unseen);
        Assert.Contains("Return the action instead of explaining how to do it.", unseen);
        Assert.Contains("To answer a question: {\"action\":\"answer\"", Airglide.Tools.Instructions);
    }
}
