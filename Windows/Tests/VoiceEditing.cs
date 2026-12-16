namespace Airglide;

public class VoiceEditing
{
    [Fact]
    public void TestUtteranceUsesSilenceAndResets()
    {
        var detector = new Utterance();
        var chunk = Enumerable.Repeat(0.08f, 1600).ToArray();
        foreach (double level in new[] { 0.0, 0.8, 0.8, 0, 0, 0, 0.9, 0, 0, 0 })
            Assert.Null(detector.Append(chunk, 16000, level));
        Assert.NotNull(detector.Append(chunk, 16000, 0));
        Assert.Null(detector.Append(chunk, 16000, 0));
    }
}
