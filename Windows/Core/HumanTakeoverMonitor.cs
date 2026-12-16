namespace Airglide;

enum HumanTakeoverKind
{
    ExplicitUserTakeover,
    PointerMoved,
    HardwareInput,
    FrontAppSwitched
}

readonly record struct HumanTakeoverEvent(HumanTakeoverKind Kind, DateTimeOffset DetectedAt, string Detail);

/// Reads the person's real pointer and hardware input. The Windows probe tells
/// physical input from Airglide's own injected events.
interface HumanInputProbe
{
    CGPoint? CurrentPointerLocation();
    double? SecondsSinceLastHardwareInput();
}

/// The person's mouse and keyboard always win. Explicit control never expires on its own.
sealed class HumanTakeoverMonitor
{
    /// The probe a monitor uses when none is given. The Windows half installs the live one.
    public static Func<HumanInputProbe>? LiveProbe { get; set; }

    readonly HumanInputProbe probe;
    readonly Func<DateTimeOffset> now;
    public double PointerTolerance { get; }
    public TimeSpan SyntheticGraceWindow { get; }
    public TimeSpan YieldCooldown { get; }

    public bool ExplicitHumanControl { get; private set; }
    public HumanTakeoverEvent? LastTakeover { get; private set; }
    CGPoint? expectedPointer;
    DateTimeOffset? lastSyntheticInputAt;
    DateTimeOffset? yieldUntil;

    public HumanTakeoverMonitor(
        HumanInputProbe? probe = null,
        double pointerTolerance = 16,
        TimeSpan? syntheticGraceWindow = null,
        TimeSpan? yieldCooldown = null,
        Func<DateTimeOffset>? now = null)
    {
        this.probe = probe ?? LiveProbe?.Invoke() ?? new SilentProbe();
        PointerTolerance = pointerTolerance;
        SyntheticGraceWindow = syntheticGraceWindow ?? TimeSpan.FromMilliseconds(45);
        YieldCooldown = yieldCooldown ?? TimeSpan.FromMilliseconds(800);
        this.now = now ?? SteadyClock.Now;
    }

    public bool IsHumanInControl
    {
        get
        {
            if (ExplicitHumanControl) return true;
            if (yieldUntil is { } until && now() < until) return true;
            return false;
        }
    }

    public void MarkHumanControl(string reason = "User took control")
    {
        ExplicitHumanControl = true;
        LastTakeover = new HumanTakeoverEvent(HumanTakeoverKind.ExplicitUserTakeover, now(), reason);
    }

    public void ResumeAssistantControl()
    {
        ExplicitHumanControl = false;
        yieldUntil = null;
        LastTakeover = null;
        expectedPointer = probe.CurrentPointerLocation();
    }

    public void RecordSyntheticPointer(CGPoint at)
    {
        expectedPointer = at;
        lastSyntheticInputAt = now();
    }

    public void RecordSyntheticInput() => lastSyntheticInputAt = now();

    public HumanTakeoverEvent? CheckTakeover(int? expectedFrontPID = null, int? currentFrontPID = null)
    {
        var current = now();
        if (ExplicitHumanControl)
        {
            var held = LastTakeover ?? new HumanTakeoverEvent(HumanTakeoverKind.ExplicitUserTakeover, current, "User has control.");
            LastTakeover = held;
            return held;
        }
        if (yieldUntil is { } until && current < until) return LastTakeover;
        if (expectedFrontPID is { } expected && currentFrontPID is { } front && expected != front)
            return Yield(HumanTakeoverKind.FrontAppSwitched, current, $"Active application changed from {expected} to {front}.");
        if (expectedPointer is { } target && probe.CurrentPointerLocation() is { } actual)
        {
            double distance = Math.Sqrt(Math.Pow(actual.X - target.X, 2) + Math.Pow(actual.Y - target.Y, 2));
            if (distance > PointerTolerance)
                return Yield(HumanTakeoverKind.PointerMoved, current,
                    $"Pointer moved {(int)Math.Round(distance, MidpointRounding.AwayFromZero)} px away from assistant target.");
        }
        if (probe.SecondsSinceLastHardwareInput() is { } idleSeconds)
        {
            bool withinSyntheticGrace = lastSyntheticInputAt is { } synthetic && current - synthetic <= SyntheticGraceWindow;
            if (!withinSyntheticGrace && TimeSpan.FromSeconds(idleSeconds) <= TimeSpan.FromMilliseconds(120))
                return Yield(HumanTakeoverKind.HardwareInput, current, "Physical keyboard or mouse input detected.");
        }
        return null;
    }

    public void EnsureAssistantControl(int? expectedFrontPID = null, int? currentFrontPID = null)
    {
        if (CheckTakeover(expectedFrontPID, currentFrontPID) is { } taken)
            throw new UserIssue($"Paused because you took control ({taken.Detail}). Say “go ahead and take control” to resume.");
    }

    HumanTakeoverEvent Yield(HumanTakeoverKind kind, DateTimeOffset at, string detail)
    {
        var taken = new HumanTakeoverEvent(kind, at, detail);
        LastTakeover = taken;
        yieldUntil = at + YieldCooldown;
        return taken;
    }

    sealed class SilentProbe : HumanInputProbe
    {
        public CGPoint? CurrentPointerLocation() => null;
        public double? SecondsSinceLastHardwareInput() => null;
    }
}

/// A clock that never jumps when the system time is corrected.
static class SteadyClock
{
    static readonly DateTimeOffset origin = DateTimeOffset.UtcNow;
    static readonly Stopwatch elapsed = Stopwatch.StartNew();
    public static DateTimeOffset Now() => origin + elapsed.Elapsed;
}
