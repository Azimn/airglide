namespace Airglide;

/// Listens for sound cues in the audio the microphone engines already capture.
sealed class SoundMonitor
{
    public void Append(double rate, Func<float[]> samples) { }
    public void Stop() { }
}
