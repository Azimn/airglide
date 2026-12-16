using System.Net.Http.Json;
using System.Threading.Channels;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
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

/// The desktop speech recognizer behind the streaming listener. The microphone stays open
/// across turns and feeds one recognizer, so only the recognition turn rotates.
sealed class WindowsSpeechBackend : SpeechBackend
{
    readonly SynchronizationContext? context = SynchronizationContext.Current;
    readonly string? file;
    volatile bool audioMuted;
    volatile bool live;
    volatile AudioPipe? pipe;
    WindowsMicrophone.Capture? engine;
    Guid capture = Guid.NewGuid();

    SpeechRecognitionEngine? recognizer;
    string culture = "";
    int opening;
    bool running;
    Action<SpeechRecognitionEvent>? handler;
    bool finalized, phraseInFlight, phraseReported, skipping;
    string? missed;

    static IReadOnlyList<RecognizerInfo>? installed;

    /// Pass a WAV file to hear it in place of the microphone.
    public WindowsSpeechBackend(string? file = null) => this.file = file;

    /// The speech recognizers installed with Windows, one per language.
    public static IReadOnlyList<RecognizerInfo> Recognizers()
    {
        if (installed != null) return installed;
        try { installed = SpeechRecognitionEngine.InstalledRecognizers().ToList(); }
        catch (Exception) { installed = Array.Empty<RecognizerInfo>(); }
        return installed;
    }

    static RecognizerInfo? Recognizer(Locale locale) => Recognizers().FirstOrDefault(info =>
        string.Equals(info.Culture.Name, locale.Identifier.Replace("_", "-"), StringComparison.OrdinalIgnoreCase));

    void Post(Action step)
    {
        if (context == null || context == SynchronizationContext.Current) step();
        else context.Post(_ => step(), null);
    }

    public void CheckPermissions()
    {
        if (file == null)
        {
            if (!WindowsMicrophone.Authorized()) throw new UserIssue("Enable Microphone in Airglide → Permissions.");
            if (!HasMicrophone()) throw new UserIssue("No microphone available.");
        }
        if (Recognizers().Count == 0)
            throw new UserIssue("Add a speech recognition language in Settings → Time & language → Speech, or install the Whisper model.");
    }

    public bool HasMicrophone() => file != null || WindowsMicrophone.Available();

    public IReadOnlySet<Locale> SupportedLocales() =>
        Recognizers().Select(info => new Locale(info.Culture.Name)).ToHashSet();

    public bool SupportsOnDeviceRecognition(Locale locale) => Recognizer(locale) != null;

    public void StartRecognition(Locale locale, Action<SpeechRecognitionEvent> onEvent)
    {
        var info = Recognizer(locale) ?? throw new UserIssue(
            $"On-device speech is unavailable for {locale.Identifier}. Check Speech Recognition access and your dictation language.");
        if (!running || !string.Equals(culture, info.Culture.Name, StringComparison.OrdinalIgnoreCase))
        {
            Open(info);
            missed = null;
        }
        // Words already shown to the previous turn belong to it. Drop the rest of that phrase.
        else skipping = phraseInFlight && (skipping || phraseReported);
        handler = onEvent;
        finalized = false;
        phraseReported = false;
        live = true;
        if (missed is { } text)
        {
            // A phrase that finished between two turns opens the new turn.
            missed = null;
            context?.Post(_ =>
            {
                if (handler != onEvent || finalized) return;
                finalized = true;
                onEvent(new SpeechRecognitionEvent.Result(text, true));
            }, null);
        }
    }

    public void CancelRecognition()
    {
        handler = null;
        live = false;
        missed = null;
        skipping = phraseInFlight;
        phraseReported = false;
    }

    public void SetAudioMuted(bool muted) => audioMuted = muted;

    public void EnsureEngineRunning(SoundMonitor sounds, Action<double> onLevel, Action onConfigurationChange)
    {
        if (engine != null) return;
        InstallAndStartEngine(sounds, onLevel, onConfigurationChange);
    }

    public void RestartEngine(SoundMonitor sounds, Action<double> onLevel, Action onConfigurationChange) =>
        InstallAndStartEngine(sounds, onLevel, onConfigurationChange);

    void InstallAndStartEngine(SoundMonitor sounds, Action<double> onLevel, Action onConfigurationChange)
    {
        engine?.Dispose();
        engine = null;
        if (!HasMicrophone()) throw new UserIssue("No microphone available.");
        var token = Guid.NewGuid();
        capture = token;
        bool changing = false;
        try
        {
            engine = new WindowsMicrophone.Capture(file, (chunk, bytes) =>
            {
                if (audioMuted)
                {
                    pipe?.Append(new byte[bytes.Length]);
                    Post(() => { if (capture == token) onLevel(0); });
                    return;
                }
                // Between turns the recognizer hears silence, so a discarded phrase can end.
                pipe?.Append(live ? bytes : new byte[bytes.Length]);
                sounds.Append(WindowsMicrophone.Rate, () => chunk);
                double power = 0;
                foreach (float sample in chunk) power += (double)sample * sample;
                double level = Math.Min(1, Math.Sqrt(power / Math.Max(1, chunk.Length)) * 10);
                Post(() => { if (capture == token) onLevel(level); });
            }, () => Post(() =>
            {
                // One device change arrives as several notices. Answer the first.
                if (capture != token || changing) return;
                changing = true;
                onConfigurationChange();
            }));
        }
        catch (Exception error)
        {
            StopAll();
            throw error is UserIssue ? error : new UserIssue("No microphone available.", error);
        }
    }

    public void StopAll()
    {
        capture = Guid.NewGuid();
        audioMuted = false;
        engine?.Dispose();
        engine = null;
        CancelRecognition();
        Close();
    }

    // Loading a recognizer takes a moment, so it happens off the interface thread.
    // Audio captured meanwhile waits in the pipe and is heard as soon as it is ready.
    void Open(RecognizerInfo info)
    {
        Close();
        int ticket = opening;
        var stream = new AudioPipe();
        pipe = stream;
        culture = info.Culture.Name;
        running = true;
        phraseInFlight = phraseReported = skipping = false;
        Task.Run(() =>
        {
            SpeechRecognitionEngine? created = null;
            try
            {
                created = new SpeechRecognitionEngine(info);
                created.LoadGrammar(new DictationGrammar());
                created.SetInputToAudioStream(stream,
                    new SpeechAudioFormatInfo(WindowsMicrophone.Rate, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
                created.SpeechHypothesized += (_, e) => { string text = e.Result?.Text ?? ""; Post(() => Hypothesized(ticket, text)); };
                created.SpeechRecognized += (_, e) => { string text = e.Result?.Text ?? ""; Post(() => Recognized(ticket, text)); };
                created.SpeechRecognitionRejected += (_, _) => Post(() => Rejected(ticket));
                created.RecognizeCompleted += (_, e) => { string? reason = e.Error?.Message; Post(() => Completed(ticket, reason)); };
                created.RecognizeAsync(RecognizeMode.Multiple);
            }
            catch (Exception error)
            {
                Release(created, stream);
                Post(() => Completed(ticket, error.Message));
                return;
            }
            Post(() =>
            {
                if (ticket == opening) recognizer = created;
                else Release(created, stream);
            });
        });
    }

    void Close()
    {
        opening++;
        var old = recognizer;
        var stream = pipe;
        recognizer = null;
        pipe = null;
        running = false;
        phraseInFlight = phraseReported = skipping = false;
        stream?.End();
        if (old != null) Task.Run(() => Release(old, stream));
    }

    static void Release(SpeechRecognitionEngine? old, AudioPipe? stream)
    {
        stream?.End();
        try
        {
            old?.RecognizeAsyncCancel();
            old?.Dispose();
        }
        catch (Exception) { }
    }

    void Hypothesized(int ticket, string text)
    {
        if (ticket != opening) return;
        phraseInFlight = true;
        if (skipping || handler == null || finalized) return;
        phraseReported = true;
        handler(new SpeechRecognitionEvent.Result(text, false));
    }

    void Recognized(int ticket, string text)
    {
        if (ticket != opening) return;
        bool skip = skipping;
        phraseInFlight = phraseReported = skipping = false;
        if (skip || handler == null) return;
        if (finalized)
        {
            missed = text;
            return;
        }
        finalized = true;
        handler(new SpeechRecognitionEvent.Result(text, true));
    }

    void Rejected(int ticket)
    {
        if (ticket != opening) return;
        phraseInFlight = phraseReported = skipping = false;
    }

    void Completed(int ticket, string? reason)
    {
        if (ticket != opening) return;
        var report = finalized ? null : handler;
        Close();
        report?.Invoke(new SpeechRecognitionEvent.Error(SpeechRecognitionError.Interrupted(reason)));
    }

    /// Hands captured audio to the recognizer, which reads it from its own thread.
    sealed class AudioPipe : Stream
    {
        const int Limit = WindowsMicrophone.Rate * 2 * 30;
        readonly object gate = new();
        readonly Queue<byte[]> chunks = new();
        int head, queued;
        long position;
        bool ended;

        public void Append(byte[] bytes)
        {
            lock (gate)
            {
                if (ended || bytes.Length == 0) return;
                chunks.Enqueue(bytes);
                queued += bytes.Length;
                while (queued > Limit && chunks.Count > 1)
                {
                    queued -= chunks.Dequeue().Length - head;
                    head = 0;
                }
                Monitor.PulseAll(gate);
            }
        }

        public void End()
        {
            lock (gate)
            {
                ended = true;
                Monitor.PulseAll(gate);
            }
        }

        // The recognizer treats a short read as the end of speech, so wait for all of it.
        public override int Read(byte[] buffer, int offset, int count)
        {
            lock (gate)
            {
                while (!ended && queued < count) Monitor.Wait(gate);
                int copied = 0;
                while (copied < count && chunks.Count > 0)
                {
                    var first = chunks.Peek();
                    int take = Math.Min(count - copied, first.Length - head);
                    Buffer.BlockCopy(first, head, buffer, offset + copied, take);
                    copied += take;
                    head += take;
                    if (head == first.Length)
                    {
                        chunks.Dequeue();
                        head = 0;
                    }
                }
                queued -= copied;
                position += copied;
                return copied;
            }
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => long.MaxValue;
        public override long Position { get => position; set { } }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => position;
        public override void SetLength(long value) { }
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

sealed partial class Speech
{
    public Speech(SoundMonitor sounds) : this(sounds, new WindowsSpeechBackend()) { }

    /// Whether Windows has a speech recognizer for the streaming listener.
    public static bool IsAvailable => WindowsSpeechBackend.Recognizers().Count > 0;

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
