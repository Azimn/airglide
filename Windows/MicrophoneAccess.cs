using System.Runtime.InteropServices;
using Microsoft.Win32;
using NAudio.Wave;

namespace Airglide;

// The Windows half: the registry, the capture devices and one brief open of the default input, the way the listener
// opens it. The registry is read afresh each time; what opening said is kept for a short while.
static partial class MicrophoneAccess
{
    sealed class WindowsSource : Source
    {
        static object? Value(bool machine, string key, string value)
        {
            try
            {
                using var opened = (machine ? Registry.LocalMachine : Registry.CurrentUser).OpenSubKey(key);
                return opened?.GetValue(value);
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
        }

        public string? Text(bool machine, string key, string value) => Value(machine, key, value) as string;
        public int? Number(bool machine, string key, string value) => Value(machine, key, value) is int number ? number : null;

        public bool HasCaptureDevice()
        {
            try { return WaveInEvent.DeviceCount > 0; }
            catch (Exception) { return false; }
        }

        // Opened and closed on a worker thread at once. A driver that never answers is given up on, never waited for.
        public Capture OpenOnce()
        {
            var open = Task.Run(() =>
            {
                using var input = new WaveInEvent { WaveFormat = new WaveFormat(WindowsMicrophone.Rate, 16, 1), BufferMilliseconds = 30 };
                input.StartRecording();
                input.StopRecording();
            });
            try
            {
                if (!open.Wait(TimeSpan.FromMilliseconds(2500))) { Note("open did not answer in 2500 ms"); return Capture.NoAnswer; }
                return Capture.Opened;
            }
            catch (AggregateException e) when (e.InnerException is { } failure) { return Classify(failure, HasCaptureDevice(), false); }
        }
    }

    /// What a failed open means. The raw code goes to the --timings log, not to the screen.
    public static Capture Classify(Exception failure, bool hasDevice, bool allowed)
    {
        Note(failure.Message);
        return failure switch
        {
            NAudio.MmException mm => FromWaveIn((int)mm.Result, hasDevice, allowed),
            COMException com => FromHResult(com.HResult, hasDevice, allowed),
            UnauthorizedAccessException => Capture.Denied,
            _ => Capture.Failed
        };
    }

    static void Note(string detail) => Timings.Active?.MicrophoneFailed(detail);

    /// Windows itself. Checks put a scripted source here to see each state, and put this one back.
    public static readonly Source Windows = new WindowsSource();
    public static Source Live { get; set; } = Windows;

    // What the last open said, and when. A new open happens when Airglide comes back to the front, when the microphone
    // button is pressed and after a short while.
    static readonly object gate = new();
    static (Source Source, DateTime At, Capture Probe)? opened;
    static (Source Source, Task<Capture> Task)? opening;
    static readonly TimeSpan keep = TimeSpan.FromSeconds(20);

    /// The registry now, with what opening the microphone said when the registry cannot tell.
    public static Readings Read(bool fresh = false)
    {
        var source = Live;
        var readings = Readings.From(source, probe: false);
        if (readings.Settled) return readings;
        Task<Capture> probe;
        lock (gate)
        {
            if (!fresh && opened is { } last && last.Source == source && DateTime.UtcNow - last.At < keep)
                return readings with { Probe = last.Probe };
            // An open already under way answers this reading too: two at once would refuse each other.
            if (opening is { } running && running.Source == source && !running.Task.IsCompleted) probe = running.Task;
            else
            {
                probe = Task.Run(() =>
                {
                    var result = source.OpenOnce();
                    lock (gate) opened = (source, DateTime.UtcNow, result);
                    return result;
                });
                opening = (source, probe);
            }
        }
        return readings with { Probe = probe.GetAwaiter().GetResult() };
    }

    /// Starts the open early, at launch, so the first window does not wait for it.
    public static void Prefetch() => _ = Task.Run(() => Read());

    /// Forgets what the last open said, so the next reading opens the microphone again.
    public static void Forget() { lock (gate) opened = null; }

    public static State Current(bool fresh = false) => Evaluate(Read(fresh));
    public static int Build => Environment.OSVersion.Version.Build;
}
