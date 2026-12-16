namespace Airglide;

record Flight(CGPoint Origin, CGPoint Target)
{
    public DateTimeOffset Start { get; init; } = DateTimeOffset.Now;
    public double Duration { get; init; } = 0.23;
    public CGRect? Highlight { get; init; }
    public bool Click { get; init; }
    public string? Callout { get; init; }
    public string? WorkerLabel { get; init; }
    public bool Halo { get; init; } = true;

    public double SafeDuration => Math.Max(0.001, Duration);
    public double SettledElapsed => SafeDuration + 0.70;

    public CGPoint Point(double t)
    {
        double clamped = Math.Min(1, Math.Max(0, t));
        double progress = clamped * clamped * (3 - 2 * clamped);
        double arc = Math.Min(46, Math.Abs(Target.X - Origin.X) * 0.12);
        return new(Origin.X + (Target.X - Origin.X) * progress,
            Origin.Y + (Target.Y - Origin.Y) * progress - arc * 4 * progress * (1 - progress));
    }

    public double Progress(double elapsed, bool reduceMotion) =>
        reduceMotion ? 1 : Math.Min(1, Math.Max(0, elapsed / SafeDuration));

    public double Pulse(double elapsed, bool reduceMotion) =>
        reduceMotion ? 1 : Math.Min(1, Math.Max(0, (elapsed - SafeDuration) / 0.45));

    public double Reveal(double elapsed, bool reduceMotion) =>
        reduceMotion ? 1 : Math.Min(1, Math.Max(0, (elapsed - SafeDuration - 0.08) / 0.25));

    public double Fade(double elapsed, bool reduceMotion) =>
        reduceMotion ? 1 : Math.Min(1, Math.Max(0, (elapsed - SafeDuration - 0.54) / 0.14));
}
