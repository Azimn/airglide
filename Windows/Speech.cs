using System.Net.Http.Json;
using System.Threading.Channels;
using NAudio.Wave;

namespace Airglide;

static class External
{
    public static string Find(string file)
    {
        var local=Path.Combine(AppContext.BaseDirectory,"runtime",file);
        if (File.Exists(local)) return local;
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH")??"").Split(';'))
        {
            var full=Path.Combine(dir.Trim('"'),file);
            if (Path.IsPathFullyQualified(full) && File.Exists(full)) return full;
        }
        throw new Exception($"Install {file} in Airglide’s runtime folder or PATH.");
    }

    public static async Task<string> Run(string exe,CancellationToken token,params string[] args)
    {
        var info=new ProcessStartInfo(Find(exe)){UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8};
        foreach (string a in args) info.ArgumentList.Add(a);
        token.ThrowIfCancellationRequested();
        using var process=Process.Start(info)!;
        using var stop=token.Register(()=>{try {process.Kill(true);}catch(InvalidOperationException){}});
        var output=process.StandardOutput.ReadToEndAsync();
        var error=process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        token.ThrowIfCancellationRequested();
        if (process.ExitCode!=0) throw new Exception(exe+" · "+(await error).Split('\n',StringSplitOptions.RemoveEmptyEntries).LastOrDefault());
        return (await output).Trim();
    }
}

static class Speech
{
    const int Chunk=640;
    static readonly WaveFormat Format=new(16000,16,1);
    public static async Task Listen(string? file,Func<bool> muted,Action<double> level,Action<string> submit,CancellationToken token,bool realtime=true)
    {
        string model=Program.Option("--whisper")??Path.Combine(AppContext.BaseDirectory,"runtime","ggml-base.en.bin");
        if (!File.Exists(model)) throw new Exception("Install the Whisper model or supply --whisper.");
        External.Find("whisper-cli.exe");
        using var scope=CancellationTokenSource.CreateLinkedTokenSource(token);
        var audio=Channel.CreateUnbounded<byte[]>();
        var phrases=Channel.CreateUnbounded<byte[]>();
        using var mic=file==null?new WaveInEvent {WaveFormat=Format,BufferMilliseconds=20,NumberOfBuffers=4}:null;
        if (mic!=null)
        {
            mic.DataAvailable+=(_,e)=>audio.Writer.TryWrite(e.Buffer[..e.BytesRecorded]);
            mic.RecordingStopped+=(_,e)=>audio.Writer.TryComplete(e.Exception);
            mic.StartRecording();
        }
        else _=Feed(file!,audio.Writer,scope.Token,realtime);
        var detector=Detect(audio.Reader,phrases.Writer,level,muted,scope.Token);
        try
        {
            await foreach (var data in phrases.Reader.ReadAllAsync(token))
            {
                string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".wav");
                try
                {
                    using (var wav=new WaveFileWriter(path,Format)) wav.Write(data,0,data.Length);
                    string words=await External.Run("whisper-cli.exe",token,"-m",model,"-f",path,"-nt","-np","-l","en","-t",
                        Math.Clamp(Environment.ProcessorCount-1,1,6).ToString(),"-bs","1");
                    token.ThrowIfCancellationRequested();
                    if (!string.IsNullOrWhiteSpace(words) && !words.StartsWith('[')) submit(words);
                }
                finally { File.Delete(path); }
            }
            await detector;
        }
        finally { scope.Cancel(); mic?.StopRecording(); }
    }

    static async Task Feed(string file,ChannelWriter<byte[]> output,CancellationToken token,bool realtime)
    {
        try
        {
            using var wav=new WaveFileReader(file);
            if (!wav.WaveFormat.Equals(Format)) throw new Exception("Choose a mono 16 kHz 16-bit PCM WAV.");
            var clock=Stopwatch.StartNew();
            int elapsed=0;
            var bytes=new byte[Chunk];
            int count;
            while ((count=wav.Read(bytes,0,Chunk))>0)
            {
                token.ThrowIfCancellationRequested();
                output.TryWrite(bytes[..count]);
                elapsed+=20;
                if (realtime && elapsed>clock.ElapsedMilliseconds)
                    await Task.Delay(Math.Max(1,elapsed-(int)clock.ElapsedMilliseconds),token);
            }
            output.TryComplete();
        }
        catch (Exception e) { output.TryComplete(e); }
    }

    static async Task Detect(ChannelReader<byte[]> input,ChannelWriter<byte[]> output,Action<double> level,Func<bool> muted,CancellationToken token)
    {
        try
        {
            using var phrase=new MemoryStream();
            var lead=new Queue<byte[]>();
            int quiet=0,active=0;
            void Flush()
            {
                if (active>=6) output.TryWrite(phrase.ToArray());
                phrase.SetLength(0);
                quiet=active=0;
                lead.Clear();
            }
            await foreach (var bytes in input.ReadAllAsync(token))
            {
                double energy=0;
                for (int i=0;i+1<bytes.Length;i+=2) energy+=Math.Pow(BitConverter.ToInt16(bytes,i)/32768.0,2);
                double rms=Math.Sqrt(energy*2/bytes.Length);
                if (muted()) { active=0; Flush(); level(0); continue; }
                level(Math.Min(1,rms*12));
                if (rms>.012)
                {
                    while (lead.TryDequeue(out var prefix)) phrase.Write(prefix);
                    active++;
                    quiet=0;
                }
                else if (active==0)
                {
                    lead.Enqueue(bytes);
                    if (lead.Count>9) lead.Dequeue();
                    continue;
                }
                else quiet++;
                phrase.Write(bytes);
                if (quiet>=19 || phrase.Length>32000*20) Flush();
            }
            Flush();
            output.TryComplete();
        }
        catch (Exception e) { output.TryComplete(e); }
    }
}
