namespace Airglide;

// A minimal mirror of the Mac Reply, built on the reply style that already exists here.
// It goes away once the full reply port is in place.
sealed record Reply(string Text)
{
    public ReplyStyle Style { get; init; } = new();

    public Reply Styled(ReplyStyle patch) => this with { Style = Style.Apply(patch) };
}
