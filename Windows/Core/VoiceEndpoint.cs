namespace Airglide;

/// Decides when a spoken sentence has ended. Every timing that ends an utterance lives here.
/// Moments are readings of VoiceClock.Now, so tests can pass their own.
sealed class VoiceEndpoint
{
    public sealed record Timing
    {
        /// Quiet needed after the last transcript change and after the last sound.
        public TimeSpan Pause { get; init; } = TimeSpan.FromMilliseconds(800);
        /// A transcript unchanged for this long ends even while the room stays loud.
        public TimeSpan Stall { get; init; } = TimeSpan.FromSeconds(2);
        /// The longest single utterance.
        public TimeSpan Ceiling { get; init; } = TimeSpan.FromSeconds(30);
    }

    public Timing Timings { get; set; }
    string earlier = "";
    string segment = "";
    TimeSpan? startedAt;
    TimeSpan? changedAt;
    public TimeSpan? LastSound { get; private set; }

    public VoiceEndpoint(Timing? timing = null) => Timings = timing ?? new Timing();

    public bool IsOpen => segment.Length > 0;

    /// Everything heard so far in this utterance.
    public string Text => earlier.Length == 0 ? segment : earlier + " " + segment;

    public void HeardSound(TimeSpan now) => LastSound = now;

    public bool HeardSound(TimeSpan within, TimeSpan now) => LastSound is { } last && now < last + within;

    /// Takes the recognizer's newest hypothesis. Returns false when nothing changed.
    public bool Hear(string words, TimeSpan now)
    {
        words = words.Trim();
        if (words.Length == 0 || words == segment) return false;
        // A recognizer can start its transcript over after a pause. Keep what it dropped.
        if (StartsOver(segment, words)) earlier = Text;
        segment = words;
        startedAt ??= now;
        changedAt = now;
        return true;
    }

    /// The earliest moment the utterance may end, given what has been heard so far.
    public TimeSpan? Deadline
    {
        get
        {
            if (startedAt is not { } started || changedAt is not { } changed) return null;
            var due = changed + Timings.Pause;
            if (LastSound is { } sound)
                due = Max(due, Min(sound + Timings.Pause, changed + Timings.Stall));
            return Min(due, started + Timings.Ceiling);
        }
    }

    public string Finish()
    {
        string spoken = Text;
        Cancel();
        return spoken;
    }

    public void Cancel()
    {
        earlier = "";
        segment = "";
        startedAt = null;
        changedAt = null;
    }

    /// A revision keeps its length or its opening word. A fresh start has neither.
    public static bool StartsOver(string previous, string next)
    {
        var before = previous.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var after = next.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (before.Length < 3 || after.Length == 0 || after.Length * 2 > before.Length) return false;
        return after[0] != before[0];
    }

    static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
    static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
}

/// Judges sound against the room's own noise floor, so a quiet microphone still counts.
sealed class SoundFloor
{
    /// Sound is this many times the floor, plus a margin.
    public double Ratio = 2.5;
    public double Margin = 0.004;
    /// Seconds for the floor to follow a louder room, and a quieter one.
    public double Rise = 30.0;
    public double Fall = 0.15;
    public double StartCeiling = 0.05;
    public double? Floor { get; private set; }

    public void Reset() => Floor = null;

    /// Takes one input level and the seconds since the previous one. Returns true for sound.
    public bool Hears(double level, double elapsed)
    {
        // A muted or gated input reports exact silence and says nothing about the room.
        if (!(level > 0)) return false;
        if (Floor is not { } current)
        {
            double first = Math.Min(level, StartCeiling);
            Floor = first;
            return level > first * Ratio + Margin;
        }
        double seconds = Math.Min(Math.Max(elapsed, 0), 0.5);
        double step = 1 - Math.Exp(-seconds / (level < current ? Fall : Rise));
        double next = current + (level - current) * step;
        Floor = next;
        return level > next * Ratio + Margin;
    }

    /// The input level of one buffer: the loudest channel's RMS, times ten, at most one.
    /// Samples are interleaved when there is more than one channel.
    public static double Level(ReadOnlySpan<float> samples, int channels = 1)
    {
        channels = Math.Max(1, channels);
        int frames = samples.Length / channels;
        if (frames == 0) return 0;
        double loudest = 0;
        for (int channel = 0; channel < channels; channel++)
        {
            double power = 0;
            for (int frame = 0; frame < frames; frame++)
            {
                double sample = samples[frame * channels + channel];
                power += sample * sample;
            }
            loudest = Math.Max(loudest, power);
        }
        return Math.Min(1, Math.Sqrt(loudest / frames) * 10);
    }
}
