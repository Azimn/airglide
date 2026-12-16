namespace Airglide;

public class Adapters
{
    const string output = """{"action":"point","x":0.5,"y":0.2,"message":"Here"}""";
    static readonly byte[] frame = { 1, 2, 3 };

    static Provider Client(string provider) =>
        new(new Profile { Kind = provider, Endpoint = Profile.DefaultEndpoint(provider), Model = "vision" }, "example");

    static string Wire(HttpRequestMessage request) => new StreamReader(request.Content!.ReadAsStream()).ReadToEnd();

    static void Check(string provider, object payload, string auth, string image)
    {
        var adapter = Client(provider);
        using var request = adapter.Request("read this", frame);
        Assert.True(request.Headers.Contains(auth));
        string wire = Wire(request);
        Assert.Contains(image, wire);
        Assert.Contains(Convert.ToBase64String(frame), wire);
        Assert.Contains("read this", wire);
        var action = adapter.Decode(Json.Encode(payload));
        Assert.Equal(new Step("point", "Here", X: 0.5, Y: 0.2), action);
    }

    [Fact]
    public void TestChat() =>
        Check(Profile.Chat, new { choices = new[] { new { message = new { content = output } } } }, "Authorization", "image_url");

    [Fact]
    public void TestAnthropic() =>
        Check(Profile.Anthropic, new { content = new[] { new { type = "thinking", text = "ignore" }, new { type = "text", text = output } } },
            "x-api-key", "media_type");

    [Fact]
    public void TestGemini()
    {
        Check(Profile.Gemini, new { candidates = new[] { new { content = new { parts = new[] { new { text = output } } } } } },
            "x-goog-api-key", "inlineData");
        using var request = Client(Profile.Gemini).Request("read", frame);
        Assert.EndsWith("/vision:generateContent", request.RequestUri!.AbsolutePath);
    }

    [Fact]
    public void TestCustom()
    {
        var config = new Profile
        {
            Kind = Profile.Custom, Endpoint = "http://127.0.0.1:1234/step",
            ResponsePath = "results.0.actionObject", Template = """{"parts":["$prompt",{"input":"$jpeg"}]}"""
        };
        var adapter = new Provider(config, "");
        string prompt = "\"$jpeg\" \n新";
        using var request = adapter.Request(prompt, frame);
        var dict = JsonNode.Parse(Wire(request))!;
        Assert.Equal(prompt, dict["parts"]![0]!.GetValue<string>());
        Assert.Equal(Convert.ToBase64String(frame), dict["parts"]![1]!["input"]!.GetValue<string>());
        Assert.False(request.Headers.Contains("Authorization"));
        string response = "{\"results\":[{\"actionObject\":" + output + "}]}";
        Assert.Equal("Here", adapter.Decode(response).Message);
        Assert.ThrowsAny<Exception>(() => adapter.Decode("{}"));
    }

    [Fact]
    public void TestInvalidResponses()
    {
        var adapter = Client(Profile.Chat);
        var incomplete = new { choices = new[] { new { finish_reason = "length", message = new { content = output } } } };
        Assert.ThrowsAny<Exception>(() => adapter.Decode(Json.Encode(incomplete)));
        Assert.ThrowsAny<Exception>(() => Client(Profile.Custom).Decode("""{"action":"other"}"""));
        Assert.ThrowsAny<Exception>(() => Client(Profile.Custom).Decode("""{"action":"click","x":44,"y":32}"""));
        Assert.ThrowsAny<Exception>(() => Client(Profile.Custom).Decode("null"));
    }

    [Fact]
    public void TestEndpointRestrictions()
    {
        foreach (string endpoint in new[] { "http://remote.example/api", "file:///test", "https://user:pass@host.test" })
            Assert.Throws<UserIssue>(() => new Profile { Kind = Profile.Custom, Endpoint = endpoint }.Url);
    }

    [Fact]
    public void TestChatWithoutScreenPermission()
    {
        string prompt = Provider.Instruction("Hello", Array.Empty<string>(), Array.Empty<Step>(), control: true,
            workspace: "Private window", hasImage: false);
        Assert.DoesNotContain("Private window", prompt);
        Assert.DoesNotContain("propose one click", prompt);
        foreach (string provider in new[] { Profile.Chat, Profile.Anthropic, Profile.Gemini, Profile.Custom })
        {
            using var request = Client(provider).Request(prompt, Array.Empty<byte>());
            string wire = Wire(request);
            Assert.Contains("Hello", wire);
            foreach (string marker in new[] { "image_url", "media_type", "inlineData", "base64," })
                Assert.DoesNotContain(marker, wire);
        }
    }

    [Fact]
    public void TestTextOnlyPlanner()
    {
        using var request = Client(Profile.Tools).Request("Summarize", frame);
        string wire = Wire(request);
        Assert.Contains("Summarize", wire);
        Assert.DoesNotContain("image_url", wire);
    }
}
