namespace Airglide;

/// One visible window of an app. Two states are the same window in the same place
/// whatever their titles say.
sealed record WindowState(int Pid, nint Id, CGRect Bounds, string Title = "")
{
    public bool Equals(WindowState? other) =>
        other is not null && Pid == other.Pid && Id == other.Id && Bounds == other.Bounds;
    public override int GetHashCode() => HashCode.Combine(Pid, Id, Bounds);
}
