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

file sealed class NoKeys : KeyStore
{
    public string Read(string account) => "";
    public void Write(string key, string account) { }
}

/// What Airglide shows when a model answers a request to act with words only, when a request fails, and when a local
/// model is slow. Model replies and error bodies here are fixtures written by hand in each provider's wire format.
/// They are not recordings of live models or servers.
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

    // Errors a person can act on

    [Theory]
    [InlineData(401, "", "OpenAI compatible rejected credentials (HTTP 401). Check your API key and permissions in Manage Models.")]
    [InlineData(403, """{"error":{"message":"Project does not have access to model"}}""",
        "OpenAI compatible rejected credentials (HTTP 403). Check your API key and permissions in Manage Models.")]
    [InlineData(404, "", "OpenAI compatible found no such model or address (HTTP 404). Check the model ID and endpoint URL in Manage Models.")]
    [InlineData(404, """{"error":{"message":"model 'qwen2.5:3b' not found"}}""",
        "OpenAI compatible found no such model or address (HTTP 404: model 'qwen2.5:3b' not found). Check the model ID and endpoint URL in Manage Models.")]
    [InlineData(429, """{"error":{"message":"Rate limit reached for requests."}}""",
        "OpenAI compatible rate limit reached: Rate limit reached for requests. Wait briefly before retrying.")]
    [InlineData(429, """{"error":{"code":"insufficient_quota","message":"You exceeded your current quota."}}""",
        "OpenAI compatible quota exhausted: You exceeded your current quota. Add credits or wait for reset.")]
    [InlineData(500, """{"error":{"message":"llama runner process has terminated"}}""",
        "OpenAI compatible server error (HTTP 500): llama runner process has terminated. Try again shortly.")]
    [InlineData(400, """{"error":{"message":"invalid model name"}}""",
        "OpenAI compatible returned HTTP 400: invalid model name. Check the endpoint, model and key in Manage Models.")]
    public void EveryRefusedRequestEndsWithWhatToDo(int status, string body, string expected)
    {
        var outcome = ProviderLimitParser.Classify(status, new Dictionary<string, string>(), System.Text.Encoding.UTF8.GetBytes(body), Profile.Chat);
        Assert.Equal(expected, ProviderLimitParser.UserIssue(outcome)?.Message);
    }

    static HttpRequestException Refused(string where) => new(HttpRequestError.ConnectionError,
        $"No connection could be made because the target machine actively refused it. ({where})", new SocketException((int)SocketError.ConnectionRefused));

    [Fact]
    public async Task ALocalServerThatIsNotRunningIsNamed()
    {
        var local = new Uri("http://127.0.0.1:11434/v1/chat/completions");
        foreach (bool online in new[] { true, false })
            Assert.Equal("Nothing answers at http://127.0.0.1:11434. Start your local model server, then try again.",
                ProviderLimitParser.UserIssue(ProviderLimitParser.Classify(Refused("127.0.0.1:11434"), Profile.Chat, () => online, local))?.Message);
        Assert.Equal("Could not reach OpenAI compatible securely. Check the endpoint URL.", ProviderLimitParser.UserIssue(
            ProviderLimitParser.Classify(Refused("api.example.com:443"), Profile.Chat, () => true, new Uri("https://api.example.com/v1/chat/completions")))?.Message);

        var fixture = new CatalogFixture { Handler = _ => throw Refused("127.0.0.1:11434") };
        var issue = await Assert.ThrowsAsync<UserIssue>(() =>
            new Provider(Text, "", new HttpClient(fixture)).Next("Hello", Array.Empty<byte>(), Array.Empty<string>(), Array.Empty<Step>()));
        Assert.Equal("Nothing answers at http://127.0.0.1:11434. Start your local model server, then try again.", issue.Message);
    }

    // Slow models

    [Theory]
    [InlineData("http://127.0.0.1:11434/v1/chat/completions", true)]
    [InlineData("http://localhost:1234/v1/chat/completions", true)]
    [InlineData("http://[::1]:8080/step", true)]
    [InlineData("https://192.168.1.20/v1/chat/completions", true)]
    [InlineData("https://10.0.0.5:8443/v1", true)]
    [InlineData("https://172.16.4.2/v1", true)]
    [InlineData("https://172.32.0.1/v1", false)]
    [InlineData("https://100.64.1.1/v1", true)]
    [InlineData("https://[fd00::1]/v1", true)]
    [InlineData("https://studio.local/v1", true)]
    [InlineData("https://gpubox/v1", true)]
    [InlineData("https://api.openai.com/v1/chat/completions", false)]
    [InlineData("https://8.8.8.8/v1", false)]
    public void ModelsOnThisPCOrTheLocalNetworkAreLocal(string endpoint, bool local) => Assert.Equal(local, ModelWait.IsLocal(new Uri(endpoint)));

    [Fact]
    public void LocalModelsGetLongerThanCloudOnes()
    {
        Assert.Equal(TimeSpan.FromSeconds(180), ModelWait.Limit(Profile.Local));
        Assert.Equal(TimeSpan.FromSeconds(180), ModelWait.Limit(Text));
        Assert.Equal(TimeSpan.FromSeconds(90), ModelWait.Limit(Vision));
        Assert.Equal(TimeSpan.FromSeconds(90), ModelWait.Limit(Providers[2]));
        Assert.Equal(TimeSpan.FromSeconds(180), new Provider(Text, "").Limit);
        Assert.Equal("Local model is working · 20 s", ModelWait.Waiting(true, TimeSpan.FromSeconds(20.7)));
        Assert.Equal("Waiting for the model · 20 s", ModelWait.Waiting(false, TimeSpan.FromSeconds(20)));
        Assert.Equal("The local model took longer than 180 s. A smaller model, or turning off Use screen context, answers faster on this PC.",
            ModelWait.TimedOut(Text, ModelWait.Local, true));
        Assert.Equal("The local model took longer than 180 s. A smaller model answers faster on this PC.", ModelWait.TimedOut(Text, ModelWait.Local, false));
        Assert.Equal("OpenAI compatible didn’t answer within 90 s. Check your connection and try again.", ModelWait.TimedOut(Vision, ModelWait.Cloud, true));
    }

    [Fact]
    public async Task ASlowModelShowsTheSecondsAndEndsWithATrueMessage()
    {
        var fixture = new CatalogFixture { DelaySeconds = 10 };
        var seen = new List<TimeSpan>();
        var client = new Provider(Text, "", new HttpClient(fixture))
            { Limit = TimeSpan.FromSeconds(1), Tick = TimeSpan.FromMilliseconds(100), Waiting = seen.Add };
        var clock = Stopwatch.StartNew();
        var issue = await Assert.ThrowsAsync<UserIssue>(() => client.Next("Hello", Array.Empty<byte>(), Array.Empty<string>(), Array.Empty<Step>()));
        Assert.Equal("The local model took longer than 1 s. A smaller model answers faster on this PC.", issue.Message);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5));
        Assert.True(seen.Count >= 4, seen.Count.ToString());
        Assert.Equal(seen.OrderBy(time => time), seen);

        var cloud = new Provider(Vision, "", new HttpClient(fixture)) { Limit = TimeSpan.FromSeconds(1) };
        Assert.Equal("OpenAI compatible didn’t answer within 1 s. Check your connection and try again.", (await Assert.ThrowsAsync<UserIssue>(() =>
            cloud.Next("Hello", new byte[] { 1 }, Array.Empty<string>(), Array.Empty<Step>()))).Message);
    }

    [Fact]
    public async Task StoppingEndsTheWaitAtOnce()
    {
        var fixture = new CatalogFixture { DelaySeconds = 10 };
        var client = new Provider(Text, "", new HttpClient(fixture)) { Tick = TimeSpan.FromMilliseconds(50), Waiting = _ => { } };
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var clock = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.Next("Hello", Array.Empty<byte>(), Array.Empty<string>(), Array.Empty<Step>(), token: stop.Token));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task ATimedOutCallIsLoggedAsOne()
    {
        var log = new StringWriter();
        var timings = new Timings(log);
        var worker = Guid.NewGuid();
        timings.Begin(worker);
        timings.Enter(worker);
        var client = new Provider(Text, "", new HttpClient(new CatalogFixture { DelaySeconds = 10 })) { Limit = TimeSpan.FromMilliseconds(300) };
        await Assert.ThrowsAsync<UserIssue>(() => client.Next("Hello", Array.Empty<byte>(), Array.Empty<string>(), Array.Empty<Step>()));
        timings.End(worker, "error", "late");
        string written = log.ToString();
        Assert.Matches(@"mark=model_call ms_since_start=\d+ call=1 provider=openai-compatible model=qwen2.5:3b status=timeout http_ms=\d+ request_bytes=\d+ response_bytes=0", written);
        Assert.Contains("1 call, timeout, tokens not reported", written);
    }

    [Fact]
    public void TheBarCountsTheSecondsWhileALocalModelWorks() => MainActor.Run(async () =>
    {
        var (session, desktop, _) = EverydayRequests.Make(Text);
        var fixture = new CatalogFixture { DelaySeconds = 10 };
        session.LoadProvider = (settings, token) => Task.FromResult(new Provider(settings, "", new HttpClient(fixture))
            { Limit = TimeSpan.FromSeconds(1), Tick = TimeSpan.FromMilliseconds(100) });
        session.Submit("what is the capital of France");
        var seen = new HashSet<string>();
        var clock = Stopwatch.StartNew();
        while (session.Current.Running && clock.Elapsed < TimeSpan.FromSeconds(10))
        {
            seen.Add(session.Current.Progress);
            await Task.Delay(20);
        }
        Assert.Contains(seen, progress => progress.StartsWith("Local model is working · ", StringComparison.Ordinal));
        Assert.Equal("The local model took longer than 1 s. A smaller model answers faster on this PC.", session.Current.Error);
    });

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

    // Model setup

    [Fact]
    public async Task DiscoveringWithoutAKeyAsksForOneOnlyInTheCloud()
    {
        int asked = 0;
        ProfileSetupModel.DiscoverAction discover = (settings, key, token) =>
        {
            asked++;
            return ProviderCatalog.Discover(settings, key, session: new HttpClient(new CatalogFixture { Handler = _ => throw Refused("127.0.0.1:8080") }),
                maxRetries: 0, token: token);
        };
        string file = Path.Combine(Path.GetTempPath(), "airglide-replies-tests", Guid.NewGuid().ToString("N"), "profiles.json");
        var model = new ProfileSetupModel(new Preferences(), keyStore: new NoKeys(), file: file, discoverAction: discover);
        Assert.Equal(ProfileSetupModel.KeyAdvice, model.KeyStatusLabel);
        model.StartDiscovery();
        Assert.Equal(new DiscoveryState.Failed(ProfileSetupModel.KeyNeeded, false, Array.Empty<string>()), model.Discovery);
        Assert.True(model.ManualEntryExpanded);
        Assert.Equal(0, asked);

        model.SelectProvider(Profile.Tools);
        model.StartDiscovery();
        var clock = Stopwatch.StartNew();
        while (model.Discovery is DiscoveryState.Discovering && clock.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(10);
        Assert.Equal(1, asked);
        var failed = Assert.IsType<DiscoveryState.Failed>(model.Discovery);
        Assert.Equal("Nothing answers at http://127.0.0.1:8080. Start your local model server, then try again.", failed.Message);
        Assert.Equal(new[] { "Airglide tried http://127.0.0.1:8080/v1/models. Start the server, or enter a model ID manually." }, failed.Gaps);
        Assert.True(failed.Retryable);
    }
}
