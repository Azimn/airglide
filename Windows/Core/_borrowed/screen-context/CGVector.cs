namespace Airglide;

/// A displacement in the same units as CGPoint.
readonly record struct CGVector(double Dx, double Dy)
{
    public static readonly CGVector Zero = new(0, 0);
}
