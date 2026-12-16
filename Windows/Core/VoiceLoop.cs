namespace Airglide;

/// The voice half of a session: one open microphone across turns, pauses, typed
/// corrections and the assistant's own voice. Used from the interface thread.
sealed class VoiceLoop
{
    readonly Dictation speech;
    readonly LocalSpeech localSpeech;
    readonly SoundMonitor sounds;
    readonly string? model;
    readonly string? file;
    readonly Func<CancellationToken, Task> prepare;

    public bool Listening { get; private set; }
    /// Set while the assistant's voice plays, so its words are not heard as a request.
    public bool Speaking { get; set; }
    /// Words of the sentence still being spoken.
    public string Partial => endpoint.Text;
    public double Level { get; private set; }

    /// A finished spoken request, ready to run.
    public Action<string>? OnCommand { get; set; }
    /// The spoken word for stopping everything.
    public Action? OnStop { get; set; }
    public Action<string>? OnStatus { get; set; }
    public Action<double>? OnLevel { get; set; }
    /// Listening began or resumed, so sound cues can be watched too.
    public Action? OnListen { get; set; }
    public Func<string, bool>? ShouldIgnoreHeardInput { get; set; }
    /// Whether words still being spoken may be shown as status.
    public Func<bool>? ShowsPartial { get; set; }

    public TimeSpan IdleDelay = TimeSpan.FromMilliseconds(150);
    public TimeSpan Renewal = TimeSpan.FromSeconds(45);
    /// When a spoken sentence ends.
    public VoiceEndpoint.Timing Timing { get => endpoint.Timings; set => endpoint.Timings = value; }

    Guid voiceTurn = Guid.NewGuid();
    CancellationTokenSource? voiceTask;
    CancellationTokenSource? silence;
    readonly VoiceEndpoint endpoint = new();
    readonly SoundFloor room = new();
    TimeSpan? lastLevel;

    /// Pass a Whisper model to listen with the local engine, and a voice file to hear it in place of the microphone.
    public VoiceLoop(Dictation speech, LocalSpeech localSpeech, SoundMonitor sounds,
                     string? model = null, string? file = null, Func<CancellationToken, Task>? prepare = null)
    {
        this.speech = speech;
        this.localSpeech = localSpeech;
        this.sounds = sounds;
        this.model = model;
        this.file = file;
        this.prepare = prepare ?? (token => LocalSpeech.Transcribe(new float[16000], 16000, model!, token));
    }

    public void ToggleMic()
    {
        if (Listening)
        {
            StopVoice();
            return;
        }
        OnStatus?.Invoke("");
        Listening = true;
        OnListen?.Invoke();
        if (model == null)
        {
            StartDictation();
            return;
        }
        OnStatus?.Invoke("Preparing speech");
        voiceTask?.Cancel();
        var source = voiceTask = new CancellationTokenSource();
        _ = Run();

        async Task Run()
        {
            var token = source.Token;
            try
            {
                // Resolve model access and first-launch checks before starting the audio clock.
                await prepare(token);
                token.ThrowIfCancellationRequested();
                OnStatus?.Invoke("");
                await localSpeech.Start(model, file, sounds, VoiceCommand, UpdateLevel, VoiceError, StopVoice, token);
            }
            catch (Exception error)
            {
                if (!token.IsCancellationRequested) VoiceError(error.Message);
            }
        }
    }

    public void StartDictation(bool afterIdle = false)
    {
        voiceTask?.Cancel();
        var turn = Guid.NewGuid();
        voiceTurn = turn;
        var source = voiceTask = new CancellationTokenSource();
        _ = Run();

        async Task Run()
        {
            var token = source.Token;
            try
            {
                if (afterIdle) await Task.Delay(IdleDelay, token);
                else await Task.Yield();
                token.ThrowIfCancellationRequested();
                if (!Listening || Speaking) return;
                await speech.Start(
                    (words, final) => { if (voiceTurn == turn) Heard(words, final); },
                    level => { if (voiceTurn == turn) UpdateLevel(level); },
                    message => { if (voiceTurn == turn) VoiceError(message); },
                    token);
                // Renew an idle recognition task without disturbing a live utterance.
                await Task.Delay(Renewal, token);
                while (endpoint.IsOpen || endpoint.HeardSound(TimeSpan.FromSeconds(1), VoiceClock.Now))
                    await Task.Delay(TimeSpan.FromSeconds(1), token);
                if (Listening && !Speaking && !token.IsCancellationRequested) StartDictation();
            }
            catch (Exception error)
            {
                if (!token.IsCancellationRequested) VoiceError(error.Message);
            }
        }
    }

    void UpdateLevel(double input)
    {
        var now = VoiceClock.Now;
        double elapsed = lastLevel is { } last ? (now - last).TotalSeconds : 0;
        lastLevel = now;
        if (room.Hears(input, elapsed)) endpoint.HeardSound(now);
        double next = Level + (input - Level) * (input > Level ? 0.48 : 0.16);
        if (Math.Abs(next - Level) <= 0.002) return;
        Level = next;
        OnLevel?.Invoke(next);
    }

    void Heard(string words, bool final)
    {
        if (!Listening || Speaking) return;
        if (string.IsNullOrWhiteSpace(words))
        {
            if (final && !endpoint.IsOpen) StartDictation(afterIdle: true);
            return;
        }
        if (!endpoint.Hear(words, VoiceClock.Now) && !final) return;
        if (ShowsPartial?.Invoke() ?? true) OnStatus?.Invoke(endpoint.Text);
        silence?.Cancel();
        var source = silence = new CancellationTokenSource();
        _ = Wait();

        async Task Wait()
        {
            var token = source.Token;
            if (final) await Task.Yield();
            else
            {
                // The sentence ends on a real pause: no new words and no sound.
                try
                {
                    while (endpoint.Deadline is { } due && due - VoiceClock.Now is var wait && wait > TimeSpan.Zero)
                        await Task.Delay(wait, token);
                }
                catch (OperationCanceledException) { return; }
            }
            if (token.IsCancellationRequested || !endpoint.IsOpen) return;
            VoiceCommand(endpoint.Finish());
            if (Listening) StartDictation();
        }
    }

    void VoiceCommand(string words)
    {
        if (ShouldIgnoreHeardInput?.Invoke(words) ?? false) return;
        string normalized = TrimPunctuation(words.ToLowerInvariant());
        if (normalized is "stop listening" or "停止监听" or "停止聆听")
        {
            StopVoice();
            return;
        }
        if (normalized is "stop" or "disconnect" or "停止" or "取消")
        {
            OnStop?.Invoke();
            return;
        }
        OnCommand?.Invoke(words);
    }

    static string TrimPunctuation(string text)
    {
        var scalars = text.EnumerateRunes().ToList();
        int start = 0, end = scalars.Count;
        while (start < end && Rune.IsPunctuation(scalars[start])) start++;
        while (end > start && Rune.IsPunctuation(scalars[end - 1])) end--;
        return string.Concat(scalars.Skip(start).Take(end - start).Select(scalar => scalar.ToString()));
    }

    void VoiceError(string message)
    {
        StopVoice();
        OnStatus?.Invoke(message);
    }

    public void StopVoice()
    {
        voiceTurn = Guid.NewGuid();
        sounds.Stop();
        endpoint.Cancel();
        room.Reset();
        lastLevel = null;
        voiceTask?.Cancel();
        silence?.Cancel();
        speech.Stop();
        localSpeech.Stop();
        if (Listening) OnStatus?.Invoke("");
        Listening = false;
        Level = 0;
        OnLevel?.Invoke(0);
    }

    /// Call for every typed request. A typed correction supersedes a recognition
    /// hypothesis still waiting for silence. Its late final must never execute too.
    public void TypedInput(string input)
    {
        if (string.IsNullOrWhiteSpace(input) || !Listening) return;
        speech.NotifyTypedInput(input);
        localSpeech.NotifyTypedInput(input);
        if (!endpoint.IsOpen) return;
        silence?.Cancel();
        endpoint.Cancel();
        StartDictation();
    }

    public void SetLocale(Locale locale)
    {
        speech.SetLocale(locale);
        localSpeech.SetLocale(locale);
    }

    /// Closes the microphone while the assistant speaks and opens it again afterwards.
    public void GateMicrophone(bool gated)
    {
        if (!Listening) return;
        if (gated)
        {
            sounds.Stop();
            silence?.Cancel();
            endpoint.Cancel();
            if (model == null)
            {
                voiceTurn = Guid.NewGuid();
                voiceTask?.Cancel();
                speech.Stop();
            }
            else localSpeech.MuteMicrophone(true);
        }
        else
        {
            OnListen?.Invoke();
            if (model == null) StartDictation();
            else localSpeech.MuteMicrophone(false);
        }
    }
}
