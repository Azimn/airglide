using System.Net.Http.Json;
using NAudio.Wave;

namespace Airglide;

sealed class Voice
{
    public const string Account="ElevenLabs";
    public bool Playing {get;private set;}
    public Action<string>? Failure;
    readonly HttpClient client;
    readonly SemaphoreSlim queue = new(1);
    CancellationTokenSource session = new();
    public Voice(HttpClient? http=null) { client=http??Provider.Http; }
    public void Stop() { session.Cancel(); session = new(); }
    public static void Validate(string key,SpeechSettings settings)
    {
        if (key=="") throw new Exception("Enter your ElevenLabs API key in Voice.");
        if (!Regex.IsMatch(settings.Id,@"\A[A-Za-z0-9_-]{1,128}\z")) throw new Exception("Check the ElevenLabs voice ID.");
    }
    static HttpRequestMessage Request(string path,string key,bool post=false)
    {
        if (key=="") throw new Exception("Enter an ElevenLabs API key.");
        var request=new HttpRequestMessage(post?HttpMethod.Post:HttpMethod.Get,"https://api.elevenlabs.io/"+path);
        request.Headers.Add("xi-api-key",key);
        return request;
    }
    public async Task<string[]> Voices(string key)
    {
        string page="";
        var choices = new List<string>();
        for (int i=0;i<50;i++)
        {
            using var req=Request("v2/voices?page_size=100"+page,key);
            using var reply=await client.SendAsync(req);
            reply.EnsureSuccessStatusCode();
            var root=JsonNode.Parse(await reply.Content.ReadAsStringAsync())!;
            foreach (var v in root["voices"]!.AsArray()) choices.Add($"{v!["voice_id"]}   {v["name"]}");
            if (root["next_page_token"]?.ToString() is not {Length:>0} next) break;
            page="&next_page_token="+Uri.EscapeDataString(next);
        }
        return choices.OrderBy(v=>v.Substring(v.IndexOf(' '))).ToArray();
    }
    public async Task<byte[]> Audio(string text,SpeechSettings settings,string key,CancellationToken token)
    {
        Validate(key,settings);
        using var req=Request($"v1/text-to-speech/{settings.Id}?output_format=mp3_44100_128",key,true);
        req.Content=JsonContent.Create(new {text,model_id=settings.Model});
        using var reply=await client.SendAsync(req,token);
        if ((int)reply.StatusCode==404) throw new Exception("Check the ElevenLabs voice ID.");
        reply.EnsureSuccessStatusCode();
        return await reply.Content.ReadAsByteArrayAsync(token);
    }
    public async void Queue(string text,SpeechSettings settings,string? key=null,CancellationToken cancel=default)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(session.Token,cancel);
        var token=linked.Token;
        try
        {
            await queue.WaitAsync(token);
            try
            {
                var bytes=await Audio(text,settings,key??Vault.Read(Account),token);
                using var mp3=new Mp3FileReader(new MemoryStream(bytes));
                using var output=new WaveOutEvent();
                var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                output.PlaybackStopped+=(_,e)=>{ if (e.Exception!=null) done.TrySetException(e.Exception); else done.TrySetResult(); };
                output.Init(mp3);
                token.ThrowIfCancellationRequested();
                Playing=true;
                output.Play();
                await done.Task.WaitAsync(token);
                await Task.Delay(280,token);
            }
            finally { Playing=false; queue.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e) { Failure?.Invoke("Voice · "+e.Message); }
    }
}
