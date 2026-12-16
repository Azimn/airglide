using Microsoft.Win32;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;

namespace Airglide;

/// The live microphone, captured as 16 kHz mono for both listeners.
sealed class WindowsMicrophone : LocalSpeechMicrophone
{
    public const int Rate = 16000;
    const string Consent = @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";

    /// Whether Settings → Privacy & security → Microphone lets desktop apps listen.
    public static bool Authorized()
    {
        try
        {
            foreach (var (hive, path) in new[] { (Registry.LocalMachine, Consent), (Registry.CurrentUser, Consent),
                         (Registry.CurrentUser, Consent + @"\NonPackaged") })
            {
                using var key = hive.OpenSubKey(path);
                if (key?.GetValue("Value") is string value && value.Equals("Deny", StringComparison.OrdinalIgnoreCase))
                    return false;
            }
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return true;
    }

    public static bool Available()
    {
        try { return WaveInEvent.DeviceCount > 0; }
        catch (Exception) { return false; }
    }

    public bool IsAuthorized() => Authorized();
    public bool HasMicrophone() => Available();

    public IDisposable Start(Action<float[], double> onChunk)
    {
        var context = SynchronizationContext.Current;
        return new Capture(null, (chunk, _) =>
        {
            if (context == null) onChunk(chunk, Rate);
            else context.Post(_ => onChunk(chunk, Rate), null);
        }, null);
    }

    /// One open input. Audio arrives on a capture thread as samples and as the same 16-bit bytes.
    internal sealed class Capture : IDisposable, IMMNotificationClient
    {
        readonly WaveInEvent? device;
        readonly CancellationTokenSource playing = new();
        readonly Action? onChange;
        MMDeviceEnumerator? devices;
        bool disposed;

        public Capture(string? file, Action<float[], byte[]> onData, Action? onChange)
        {
            this.onChange = onChange;
            if (file != null)
            {
                var (samples, rate) = LocalSpeech.ReadAudio(file);
                if (rate != Rate) throw new UserIssue("Choose a mono 16 kHz 16-bit PCM WAV.");
                _ = Play(samples, onData, playing.Token);
                return;
            }
            device = new WaveInEvent { WaveFormat = new WaveFormat(Rate, 16, 1), BufferMilliseconds = 30, NumberOfBuffers = 4 };
            device.DataAvailable += (_, e) =>
            {
                if (e.BytesRecorded < 2) return;
                var bytes = e.Buffer[..(e.BytesRecorded & ~1)];
                onData(Samples(bytes), bytes);
            };
            device.RecordingStopped += (_, e) =>
            {
                if (e.Exception != null && !disposed) onChange?.Invoke();
            };
            try { device.StartRecording(); }
            catch (Exception)
            {
                device.Dispose();
                throw;
            }
            if (onChange == null) return;
            try
            {
                devices = new MMDeviceEnumerator();
                devices.RegisterEndpointNotificationCallback(this);
            }
            catch (Exception) { devices = null; }
        }

        static float[] Samples(byte[] bytes)
        {
            var chunk = new float[bytes.Length / 2];
            for (int i = 0; i < chunk.Length; i++) chunk[i] = BitConverter.ToInt16(bytes, i * 2) / 32768f;
            return chunk;
        }

        // A file plays at the speed it was recorded, then the line stays open and quiet.
        static async Task Play(float[] samples, Action<float[], byte[]> onData, CancellationToken token)
        {
            const int frames = Rate * 30 / 1000;
            var clock = Stopwatch.StartNew();
            try
            {
                for (long position = 0; !token.IsCancellationRequested; position += frames)
                {
                    var bytes = new byte[frames * 2];
                    for (int i = 0; i < frames && position + i < samples.Length; i++)
                        BitConverter.TryWriteBytes(bytes.AsSpan(i * 2),
                            (short)Math.Round(Math.Clamp(samples[position + i], -1f, 1f) * short.MaxValue));
                    onData(Samples(bytes), bytes);
                    var wait = TimeSpan.FromSeconds((double)(position + frames) / Rate) - clock.Elapsed;
                    if (wait > TimeSpan.Zero) await Task.Delay(wait, token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            playing.Cancel();
            try { devices?.UnregisterEndpointNotificationCallback(this); }
            catch (Exception) { }
            devices = null;
            if (device == null) return;
            // Closing an input can wait on the driver. Keep that off the interface thread.
            Task.Run(() =>
            {
                try
                {
                    device.StopRecording();
                    device.Dispose();
                }
                catch (Exception) { }
            });
        }

        void Changed(DataFlow? flow = null)
        {
            if (!disposed && flow != DataFlow.Render) onChange?.Invoke();
        }

        void IMMNotificationClient.OnDeviceStateChanged(string deviceId, DeviceState newState) => Changed();
        void IMMNotificationClient.OnDeviceAdded(string pwstrDeviceId) { }
        void IMMNotificationClient.OnDeviceRemoved(string deviceId) => Changed();
        void IMMNotificationClient.OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId) => Changed(flow);
        void IMMNotificationClient.OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }
    }
}

sealed partial class LocalSpeech
{
    public LocalSpeech() : this(null, true,
        CommandLine.Value("--whisper-lang") is { } language ? new Locale(language) : null,
        microphone: new WindowsMicrophone()) { }

    /// The Whisper model to listen with: the one named by --whisper, or the bundled one when its
    /// decoder is installed too. Nothing means Whisper is not set up and the desktop recognizer listens.
    public static string? Model()
    {
        if (CommandLine.Value("--whisper") is { } chosen) return chosen;
        string bundled = Path.Combine(AppContext.BaseDirectory, "runtime", "ggml-base.en.bin");
        return File.Exists(bundled) && LocalProcess.Whisper.Executable() != null ? bundled : null;
    }
}
