using System.Net;

namespace Airglide;

public class KokoroSpeechTests
{
    const string Endpoint = "http://127.0.0.1:8880/v1/audio/speech";

    sealed class Receiver : HttpMessageHandler
    {
        public string? Body;
        public Uri? Target;
        public bool Auth;
        public HttpStatusCode Status = HttpStatusCode.OK;
        public byte[] Bytes = new byte[44];
        public Receiver()
        {
            Encoding.ASCII.GetBytes("RIFF").CopyTo(Bytes, 0);
            Encoding.ASCII.GetBytes("WAVE").CopyTo(Bytes, 8);
        }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Target = request.RequestUri;
            Auth = request.Headers.Authorization != null;
            Body = await request.Content!.ReadAsStringAsync(token);
            return new HttpResponseMessage(Status) { Content = new ByteArrayContent(Bytes) };
        }
    }

    [Fact]
    public async Task JessicaAndWavUseOnlyTheLocalEndpoint()
    {
        var receiver = new Receiver();
        using var http = new HttpClient(receiver);
        var speech = new KokoroSpeech(Endpoint, http);
        var result = await speech.Audio("Hello", new SpeechSettings { VoiceID = "ignored" });
        Assert.Equal(receiver.Bytes, result);
        Assert.Equal(Endpoint, receiver.Target!.AbsoluteUri);
        Assert.False(receiver.Auth);
        var body = JsonNode.Parse(receiver.Body!)!;
        Assert.Equal("af_jessica", body["voice"]!.GetValue<string>());
        Assert.Equal("kokoro", body["model"]!.GetValue<string>());
        Assert.Equal("wav", body["response_format"]!.GetValue<string>());
        Assert.Equal("Hello", body["input"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("https://example.com/v1/audio/speech")]
    [InlineData("http://localhost:8880/v1/audio/speech")]
    [InlineData("http://127.0.0.1:8880/other")]
    [InlineData("http://127.0.0.1:8880/v1/audio/speech?x=y")]
    [InlineData("http://user@127.0.0.1:8880/v1/audio/speech")]
    public void RefusesNonLocalOrUnexpectedEndpoint(string source) =>
        Assert.Throws<UserIssue>(() => new KokoroSpeech(source));

    [Fact]
    public async Task RefusesErrorAndMalformedAudio()
    {
        var receiver = new Receiver { Status = HttpStatusCode.BadGateway };
        using var http = new HttpClient(receiver);
        var speech = new KokoroSpeech(Endpoint, http);
        await Assert.ThrowsAsync<UserIssue>(() => speech.Audio("Hello", new SpeechSettings()));
        receiver.Status = HttpStatusCode.OK;
        receiver.Bytes = new byte[44];
        await Assert.ThrowsAsync<UserIssue>(() => speech.Audio("Hello", new SpeechSettings()));
    }

    [Fact]
    public async Task CancellationIsPropagated()
    {
        using var http = new HttpClient(new Receiver());
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new KokoroSpeech(Endpoint, http).Audio("Hello", new SpeechSettings(), cancel.Token));
    }
}
