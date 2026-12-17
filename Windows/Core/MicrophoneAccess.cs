namespace Airglide;

// Whether Windows lets a desktop app hear the microphone, and where to turn it on when it does not. Windows keeps
// three switches, a policy can force them off, and with no capture device there is nothing to hear at all.
static partial class MicrophoneAccess
{
    public enum State { On, DeviceOff, AppsOff, DesktopAppsOff, Policy, NoDevice }

    public const string ConsentStore = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
    public const string DesktopAppsStore = ConsentStore + @"\NonPackaged";
    public const string PolicyKey = @"SOFTWARE\Policies\Microsoft\Windows\AppPrivacy";
    public const string PolicyValue = "LetAppsAccessMicrophone";
    /// The privacy page every state below is fixed on.
    public const string SettingsPane = "privacy-microphone";
    /// The first build with the Windows 11 Settings layout. Windows 10 and Windows Server 2022 use the older one.
    public const int Windows11 = 22000;

    /// Where the switches live: one reader for the registry, one for the capture devices. Tests supply both.
    public interface Source
    {
        string? Text(bool machine, string key, string value);
        int? Number(bool machine, string key, string value);
        bool HasCaptureDevice();
    }

    /// What Windows holds: the device-wide switch (HKLM), "let apps" (HKCU), "let desktop apps" (HKCU NonPackaged),
    /// the App Privacy policy (2 forces deny) and whether any capture device exists.
    public sealed record Readings(string? Device, string? Apps, string? DesktopApps, int? Policy, bool HasDevice)
    {
        public static Readings From(Source source) => new(
            source.Text(true, ConsentStore, "Value"),
            source.Text(false, ConsentStore, "Value"),
            source.Text(false, DesktopAppsStore, "Value"),
            source.Number(true, PolicyKey, PolicyValue),
            source.HasCaptureDevice());

        public override string ToString() =>
            $"device {Device ?? "(unset)"}, apps {Apps ?? "(unset)"}, desktop apps {DesktopApps ?? "(unset)"}, " +
            $"policy {Policy?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "(unset)"}, capture device {(HasDevice ? "yes" : "no")}";
    }

    static bool IsDeny(string? value) => string.Equals(value?.Trim(), "Deny", StringComparison.OrdinalIgnoreCase);

    /// The switches that are off, in the order Settings shows them. A missing value has never been set to refuse.
    public static IReadOnlyList<State> Off(Readings readings)
    {
        var off = new List<State>();
        if (IsDeny(readings.Device)) off.Add(State.DeviceOff);
        if (IsDeny(readings.Apps)) off.Add(State.AppsOff);
        if (IsDeny(readings.DesktopApps)) off.Add(State.DesktopAppsOff);
        return off;
    }

    /// The one reason that matters first. A policy overrides every switch, and the device-wide switch greys out the
    /// others. A switch comes before a missing device because Settings is where a person can change it.
    public static State Evaluate(Readings readings) =>
        readings.Policy == 2 ? State.Policy :
        Off(readings) is { Count: > 0 } off ? off[0] :
        readings.HasDevice ? State.On : State.NoDevice;

    /// Whether a person can turn it on in Settings themselves.
    public static bool SwitchedOff(State state) => state is State.DeviceOff or State.AppsOff or State.DesktopAppsOff;

    /// Listening would hear nothing: say so instead of "Listening".
    public static bool BlocksListening(State state) => state != State.On;

    public static PermissionGrant Grant(State state) => state switch
    {
        State.On => PermissionGrant.Granted,
        State.DeviceOff or State.Policy => PermissionGrant.Restricted,
        State.NoDevice => PermissionGrant.NeedsSettings,
        _ => PermissionGrant.Denied
    };

    /// The few words shown beside the microphone.
    public static string Label(State state) => state switch
    {
        State.On => "On",
        State.DeviceOff => "Off for this device",
        State.AppsOff => "Off for apps",
        State.DesktopAppsOff => "Off for desktop apps",
        State.Policy => "Blocked by policy",
        _ => "No microphone found"
    };

    /// What the status says when the microphone button is pressed and nothing could be heard.
    public static string Blocked(State state) => state switch
    {
        State.Policy => "A group policy keeps the microphone off. Typing still works.",
        State.NoDevice => "Windows finds no microphone. Typing still works.",
        _ => "Windows keeps the microphone off for Airglide. Typing still works."
    };

    static string Page(int build) => build >= Windows11 ? "Settings → Privacy & security → Microphone" : "Settings → Privacy → Microphone";

    /// The exact switch, in the words Windows uses on this build.
    public static string Step(State state, int build) => (state, build >= Windows11) switch
    {
        (State.DeviceOff, true) => "turn on “Microphone access”",
        (State.DeviceOff, false) => "under “Allow access to the microphone on this device” select Change and turn on “Microphone access for this device”",
        (State.AppsOff, true) => "turn on “Let apps access your microphone”",
        (State.AppsOff, false) => "turn on “Allow apps to access your microphone”",
        (State.DesktopAppsOff, true) => "turn on “Let desktop apps access your microphone”",
        (State.DesktopAppsOff, false) => "turn on “Allow desktop apps to access your microphone”",
        _ => ""
    };

    const string NoDevice = "Windows finds no microphone. Connect one. In a virtual machine or a Remote Desktop session, " +
        "turn on audio recording for the connection, then reconnect.";

    /// The whole sentence for the first-run window: what is off and every switch to turn on, in order.
    public static string Message(Readings readings, int build)
    {
        var state = Evaluate(readings);
        string message = state switch
        {
            State.On => "Windows lets Airglide hear the microphone.",
            State.Policy => "A group policy on this PC turns the microphone off for apps (“Let Windows apps access the microphone” is set to Force Deny). " +
                "Ask whoever manages this PC to allow it.",
            State.NoDevice => NoDevice,
            _ => Lead(state) + " In " + Page(build) + ", " + string.Join(", then ", Off(readings).Select(off => Step(off, build))) + "."
        };
        return SwitchedOff(state) && !readings.HasDevice ? message + " " + NoDevice : message;
    }

    static string Lead(State state) => state switch
    {
        State.DeviceOff => "Microphone access is off for this device.",
        State.AppsOff => "Apps may not use the microphone.",
        _ => "Desktop apps such as Airglide may not use the microphone."
    };
}
