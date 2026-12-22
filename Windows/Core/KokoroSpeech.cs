namespace Airglide;

/// Local OpenAI-compatible Kokoro speech, enabled explicitly for the Windows process.
/// Does not use the ElevenLabs credential or provider and never follows redirects.
sealed class KokoroSpeech : SpeechSynthesizing
{
    public const string EndpointVariable = "AIRGLIDE_KOKORO_ENDPOINT";
    public const string Voice = "af_jessica";
    const int MaxAudio = 16 * 1024 * 1024;
    static readonly HttpClient Network = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseProxy = false, UseCookies = false
    })
    {
        Timeout = TimeSpan.FromSeconds(60),
        MaxResponseContentBufferSize = MaxAudio
    };
    readonly Uri endpoint;
    readonly HttpClient http;

    public KokoroSpeech(string source, HttpClient? client = null)
    {
        if (!Uri.TryCreate(source, UriKind.Absolute, out var url) ||
            url.Scheme != "http" || url.Host != "127.0.0.1" ||
            url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0 ||
            url.AbsolutePath != "/v1/audio/speech")
            throw new UserIssue("Kokoro requires http://127.0.0.1:PORT/v1/audio/speech.");
        endpoint = url;
        http = client ?? Network;
    }

    public async Task<byte[]> Audio(string text, SpeechSettings settings, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 12000)
            throw new UserIssue("Kokoro needs 1 to 12000 characters of text.");
        using var content = new StringContent(JsonSerializer.Serialize(new
        {
            model = "kokoro", input = text, voice = Voice, response_format = "wav"
        }), Encoding.UTF8, "application/json");
        using var response = await http.PostAsync(endpoint, content, token);
        if (!response.IsSuccessStatusCode)
            throw new UserIssue($"Local Kokoro speech returned HTTP {(int)response.StatusCode}.");
        byte[] audio = await response.Content.ReadAsByteArrayAsync(token);
        if (audio.Length < 44 || audio.Length > MaxAudio ||
            Encoding.ASCII.GetString(audio, 0, 4) != "RIFF" ||
            Encoding.ASCII.GetString(audio, 8, 4) != "WAVE")
            throw new UserIssue("Local Kokoro did not return a valid WAV header.");
        return audio;
    }
}
