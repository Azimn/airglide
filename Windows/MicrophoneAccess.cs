using Microsoft.Win32;
using NAudio.Wave;

namespace Airglide;

// The Windows half: the registry and the capture devices, read afresh each time, because a person may flip a
// switch in Settings at any moment.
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
    }

    /// Windows itself. Checks put a scripted source here to see each state, and put this one back.
    public static readonly Source Windows = new WindowsSource();
    public static Source Live { get; set; } = Windows;

    public static Readings Read() => Readings.From(Live);
    public static State Current() => Evaluate(Read());
    public static int Build => Environment.OSVersion.Version.Build;
}
