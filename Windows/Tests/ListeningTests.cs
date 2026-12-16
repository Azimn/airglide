namespace Airglide;

/// A microphone that plays a script: partial transcripts and input levels, in real time.
sealed class ScriptedMic : Dictation
{
    public int Turns;
    Action<string, bool>? text;
    Action<double>? level;

    public Task Start(Action<string, bool> onText, Action<double> onLevel, Action<string> onError,
                      CancellationToken token = default)
    {
        Turns++;
        text = onText;
        level = onLevel;
        return Task.CompletedTask;
    }

    public void Stop()
    {
        text = null;
        level = null;
    }

    public void Partial(string words) => text?.Invoke(words, false);

    /// Feeds the input level every 20 ms, as the audio tap does.
    public async Task Sound(double value, TimeSpan duration)
    {
        var end = VoiceClock.Now + duration;
        while (VoiceClock.Now < end)
        {
            level?.Invoke(value);
            await Task.Delay(20);
        }
    }

    public Task Sound(double value, int milliseconds) => Sound(value, TimeSpan.FromMilliseconds(milliseconds));
}

public class ListeningTests
{
    static async Task<(VoiceLoop Session, ScriptedMic Mic, List<string> Commands)> Listen()
    {
        var mic = new ScriptedMic();
        var commands = new List<string>();
        var session = new VoiceLoop(mic, new LocalSpeech(), new SoundMonitor()) { OnCommand = commands.Add };
        session.ToggleMic();
        await VoiceTestThread.Until(() => mic.Turns > 0);
        Assert.Equal(1, mic.Turns);
        return (session, mic, commands);
    }

    [Fact]
    public void TestQuietMicrophoneHearsTheWholeSentence() => VoiceTestThread.Run(async () =>
    {
        var (session, mic, commands) = await Listen();
        // The level never reaches 0.08: a quiet microphone or low input gain.
        await mic.Sound(0.004, 300);
        foreach (string words in new[] { "Can", "Can you", "Can you hear", "Can you hear me?" })
        {
            mic.Partial(words);
            await mic.Sound(0.03, 300);
        }
        await mic.Sound(0.004, 2000);

        Assert.Equal(new[] { "Can you hear me?" }, commands);
        // One sentence is one command and one new turn.
        Assert.Equal(2, mic.Turns);
        Assert.True(session.Listening);
        session.StopVoice();
    });

    [Fact]
    public void TestShortPauseDoesNotSplitTheSentence() => VoiceTestThread.Run(async () =>
    {
        var (session, mic, commands) = await Listen();
        await mic.Sound(0.01, 200);
        mic.Partial("Can you");
        await mic.Sound(0.4, 300);
        // A breath in the middle of the sentence.
        await mic.Sound(0.01, 500);
        mic.Partial("Can you hear me?");
        await mic.Sound(0.4, 300);
        await mic.Sound(0.01, 2000);

        Assert.Equal(new[] { "Can you hear me?" }, commands);
        Assert.Equal(2, mic.Turns);
        session.StopVoice();
    });

    [Fact]
    public void TestLongPauseSeparatesTwoCommands() => VoiceTestThread.Run(async () =>
    {
        var (session, mic, commands) = await Listen();
        await mic.Sound(0.01, 200);
        mic.Partial("Can you hear");
        await mic.Sound(0.4, 300);
        mic.Partial("Can you hear me?");
        await mic.Sound(0.4, 200);
        await mic.Sound(0.01, 1800);
        mic.Partial("Meanwhile, can you");
        await mic.Sound(0.4, 300);
        mic.Partial("Meanwhile, can you hear me?");
        await mic.Sound(0.4, 200);
        await mic.Sound(0.01, 2000);

        // Two sentences are two commands.
        Assert.Equal(new[] { "Can you hear me?", "Meanwhile, can you hear me?" }, commands);
        Assert.Equal(3, mic.Turns);
        session.StopVoice();
    });

    [Fact]
    public void TestTypedCorrectionWinsOverPendingSentence() => VoiceTestThread.Run(async () =>
    {
        var (session, mic, commands) = await Listen();
        mic.Partial("While you're doing that, can you");
        await mic.Sound(0.4, 100);
        session.TypedInput("Can you hear me?");
        await mic.Sound(0.01, 2000);

        Assert.Empty(commands);
        Assert.Equal("", session.Partial);
        Assert.True(session.Listening);
        session.StopVoice();
    });
}

/// Plays levels and partial transcripts on a simulated clock, 20 ms at a time.
file sealed class Timeline
{
    public readonly VoiceEndpoint Endpoint = new();
    public readonly SoundFloor Room = new();
    public readonly List<string> Commands = new();
    public double Loudest;
    public TimeSpan Now = TimeSpan.FromHours(1);

    public void Partial(string words) => Endpoint.Hear(words, Now);

    public void Sound(double level, int milliseconds)
    {
        Loudest = Math.Max(Loudest, level);
        for (int step = 0; step < milliseconds / 20; step++)
        {
            Now += TimeSpan.FromMilliseconds(20);
            if (Room.Hears(level, 0.02)) Endpoint.HeardSound(Now);
            if (Endpoint.Deadline is { } due && Now >= due) Commands.Add(Endpoint.Finish());
        }
    }
}

public class VoiceEndpointTests
{
    static readonly string[] Sentence = { "open", "open the", "open the notes app", "open the notes app and write hello" };

    [Fact]
    public void TestQuietMicrophoneGivesOneWholeCommand()
    {
        var line = new Timeline();
        line.Sound(0.004, 300);
        foreach (string words in Sentence)
        {
            line.Partial(words);
            line.Sound(0.03, 300);
        }
        line.Sound(0.004, 2000);
        Assert.True(line.Loudest < 0.08);
        Assert.Equal(new[] { "open the notes app and write hello" }, line.Commands);
    }

    [Fact]
    public void TestQuietMicrophoneWaitsForASlowRecognizer()
    {
        var line = new Timeline();
        line.Sound(0.004, 300);
        foreach (string words in Sentence)
        {
            line.Partial(words);
            // The speaker keeps talking while the next partial is 1.2 seconds away.
            line.Sound(0.03, 1200);
        }
        line.Sound(0.004, 2000);
        Assert.True(line.Loudest < 0.08);
        Assert.Equal(new[] { "open the notes app and write hello" }, line.Commands);
    }

    [Fact]
    public void TestShortPauseKeepsOneCommand()
    {
        var line = new Timeline();
        line.Sound(0.01, 200);
        line.Partial("open the notes app");
        line.Sound(0.4, 300);
        line.Sound(0.01, 500);
        line.Partial("open the notes app and write hello");
        line.Sound(0.4, 300);
        line.Sound(0.01, 2000);
        Assert.Equal(new[] { "open the notes app and write hello" }, line.Commands);
    }

    [Fact]
    public void TestLongPauseGivesTwoCommands()
    {
        var line = new Timeline();
        line.Sound(0.01, 200);
        line.Partial("open the notes app");
        line.Sound(0.4, 400);
        line.Sound(0.01, 1500);
        line.Partial("write hello");
        line.Sound(0.4, 400);
        line.Sound(0.01, 2000);
        Assert.Equal(new[] { "open the notes app", "write hello" }, line.Commands);
    }

    [Fact]
    public void TestPauseIsMeasuredFromTheLastWordAndTheLastSound()
    {
        var timing = new VoiceEndpoint.Timing();
        var start = TimeSpan.FromHours(1);
        var ms = TimeSpan.FromMilliseconds;
        var endpoint = new VoiceEndpoint();
        Assert.Null(endpoint.Deadline);
        endpoint.Hear("open", start);
        Assert.Equal(start + timing.Pause, endpoint.Deadline);
        endpoint.HeardSound(start + ms(500));
        Assert.Equal(start + ms(500) + timing.Pause, endpoint.Deadline);
        endpoint.Hear("open the", start + ms(900));
        Assert.Equal(start + ms(900) + timing.Pause, endpoint.Deadline);
        // The same words again do not hold the sentence open.
        Assert.False(endpoint.Hear("open the", start + ms(1500)));
        Assert.Equal(start + ms(900) + timing.Pause, endpoint.Deadline);
        Assert.Equal("open the", endpoint.Finish());
        Assert.False(endpoint.IsOpen);
        Assert.Null(endpoint.Deadline);
    }

    [Fact]
    public void TestLoudRoomStillEndsTheCommand()
    {
        var line = new Timeline();
        line.Partial("play some music");
        line.Sound(0.5, 1900);
        Assert.Empty(line.Commands);
        line.Sound(0.5, 200);
        Assert.Equal(new[] { "play some music" }, line.Commands);
    }

    [Fact]
    public void TestVeryLongSpeechIsCutAtTheCeiling()
    {
        var line = new Timeline();
        string words = "word";
        for (int index = 0; index < 98; index++)
        {
            line.Partial(words);
            line.Sound(0.4, 300);
            words += " word";
        }
        Assert.Empty(line.Commands);
        for (int index = 0; index < 4; index++)
        {
            line.Partial(words);
            line.Sound(0.4, 300);
            words += " word";
        }
        Assert.Single(line.Commands);
    }

    [Fact]
    public void TestTranscriptThatStartsOverKeepsEarlierWords()
    {
        var start = TimeSpan.FromHours(1);
        var endpoint = new VoiceEndpoint();
        endpoint.Hear("open the nodes", start);
        endpoint.Hear("open the notes app", start);
        Assert.Equal("open the notes app", endpoint.Text);
        endpoint.Hear("and", start);
        endpoint.Hear("and write hello", start);
        Assert.Equal("open the notes app and write hello", endpoint.Finish());

        Assert.False(VoiceEndpoint.StartsOver("I scream for", "ice cream"));
        Assert.False(VoiceEndpoint.StartsOver("open the notes app", "open"));
        Assert.False(VoiceEndpoint.StartsOver("open the", "and"));
    }

    [Fact]
    public void TestNoiseFloorFollowsTheRoom()
    {
        var quiet = new SoundFloor();
        for (int index = 0; index < 50; index++) Assert.False(quiet.Hears(0.004, 0.02));
        Assert.True(quiet.Hears(0.03, 0.02));
        // A muted input says nothing about the room.
        for (int index = 0; index < 50; index++) Assert.False(quiet.Hears(0, 0.02));
        Assert.True(quiet.Hears(0.03, 0.02));
        Assert.False(quiet.Hears(0.004, 0.02));

        var fan = new SoundFloor();
        for (int index = 0; index < 50; index++) fan.Hears(0.01, 0.02);
        Assert.True(fan.Hears(0.2, 0.02));
        for (int index = 0; index < 1500; index++) fan.Hears(0.2, 0.02);
        Assert.False(fan.Hears(0.2, 0.02));
        Assert.True(fan.Hears(0.8, 0.02));
    }

    [Fact]
    public void TestLevelReadsTheLoudestChannel()
    {
        // A voice on the second channel of a two-channel buffer, the first channel silent.
        var samples = new float[640];
        for (int frame = 0; frame < 320; frame++) samples[frame * 2 + 1] = frame % 2 == 0 ? 0.02f : -0.02f;
        Assert.Equal(0.2, SoundFloor.Level(samples, 2), 6);
        Assert.Equal(0.2, SoundFloor.Level(samples.Where((_, index) => index % 2 == 1).ToArray()), 6);
        Assert.Equal(0, SoundFloor.Level(Array.Empty<float>()));
        Assert.Equal(1, SoundFloor.Level(Enumerable.Repeat(0.5f, 320).ToArray()));
    }
}
