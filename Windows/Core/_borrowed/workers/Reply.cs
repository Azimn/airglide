namespace Airglide;

record Reply(string Text)
{
    public ReplyStyle Style { get; init; } = new();
    public Guid Reveal { get; init; } = Guid.NewGuid();
    public DateTimeOffset ZoomStart { get; init; } = DateTimeOffset.MinValue;
    public double ZoomFrom { get; init; } = 1.0;
}
