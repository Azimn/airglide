#if DEBUG
using System.Windows.Automation;
using Microsoft.Win32;

namespace Airglide;

// Desktop checks for the microphone switches of Windows: what this machine says, what each switch reads as, and what
// pressing the microphone button shows while Windows keeps it off. The registry is put back as it was.
static class MicrophoneChecks
{
    internal sealed class Scripted : MicrophoneAccess.Source
    {
        public string? Device, Apps, DesktopApps, Installation = "Client";
        public int? Policy;
        public bool Present = true;
        public MicrophoneAccess.Capture Opens = MicrophoneAccess.Capture.Opened;
        public int Opened;
        public string? Text(bool machine, string key, string value) =>
            key == MicrophoneAccess.VersionKey ? Installation :
            machine ? Device : key.EndsWith("NonPackaged", StringComparison.Ordinal) ? DesktopApps : Apps;
        public int? Number(bool machine, string key, string value) => Policy;
        public bool HasCaptureDevice() => Present;
        public MicrophoneAccess.Capture OpenOnce() { Opened++; return Opens; }
    }

    /// This machine's registry, with a scripted capture device and a scripted answer to opening it.
    sealed class RealRegistry : MicrophoneAccess.Source
    {
        public bool Present = true;
        public MicrophoneAccess.Capture Opens = MicrophoneAccess.Capture.Opened;
        public int Opened;
        public string? Text(bool machine, string key, string value) => MicrophoneAccess.Windows.Text(machine, key, value);
        public int? Number(bool machine, string key, string value) => MicrophoneAccess.Windows.Number(machine, key, value);
        public bool HasCaptureDevice() => Present;
        public MicrophoneAccess.Capture OpenOnce() { Opened++; return Opens; }
    }

    static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject node) continue;
            if (node is T match) yield return match;
            foreach (var deeper in All<T>(node)) yield return deeper;
        }
    }

    static bool Says(DependencyObject root, string text) => All<TextBlock>(root).Any(block => block.Text.Contains(text) && block.IsVisible);

    static void Note(string line)
    {
        string folder = Path.Combine(Environment.CurrentDirectory, "artifacts");
        Directory.CreateDirectory(folder);
        File.AppendAllText(Path.Combine(folder, "microphone-state.txt"), line + "\n");
    }

    [Check]
    static void ThisMachineSaysWhyTheMicrophoneIsOnOrOff()
    {
        var readings = MicrophoneAccess.Readings.From(MicrophoneAccess.Windows);
        var state = MicrophoneAccess.Evaluate(readings);
        int build = MicrophoneAccess.Build;
        Note($"Windows {Environment.OSVersion.Version} build {build}: {readings}");
        Note($"State: {state} · “{MicrophoneAccess.Label(state)}”");
        Note($"Message: {MicrophoneAccess.Message(readings, build)}");
        var snapshot = new LivePermissionClient(new UserDefaults()) { Launch = _ => { }, Quit = () => { } }.Snapshot(false, false);
        Checks.Check(snapshot.MicrophoneReadings == readings && snapshot.Microphone == MicrophoneAccess.Grant(state) &&
            snapshot.InputDevice == readings.HasDevice &&
            WindowsMicrophone.Authorized() == !(MicrophoneAccess.SwitchedOff(state) || state == MicrophoneAccess.State.Policy),
            $"This machine's microphone reads as {state} (“{MicrophoneAccess.Label(state)}”) from {readings}");
    }

    // Writes one HKCU switch and puts it back exactly, even when the check fails.
    static void WithUserSwitch(string key, string value, Action check)
    {
        using var opened = Registry.CurrentUser.CreateSubKey(key, true);
        object? before = opened.GetValue("Value");
        var kind = before == null ? RegistryValueKind.String : opened.GetValueKind("Value");
        try
        {
            opened.SetValue("Value", value, RegistryValueKind.String);
            check();
        }
        finally
        {
            if (before == null) opened.DeleteValue("Value", false);
            else opened.SetValue("Value", before, kind);
        }
    }

    [Check]
    static void EachUserSwitchIsReadFromTheRegistry()
    {
        var original = MicrophoneAccess.Readings.From(MicrophoneAccess.Windows);
        int build = MicrophoneAccess.Build;
        bool deviceOff = original.Policy == 2 || original.Device?.Trim().Equals("Deny", StringComparison.OrdinalIgnoreCase) == true;
        try
        {
            WithUserSwitch(MicrophoneAccess.ConsentStore, "Deny", () =>
            {
                var readings = MicrophoneAccess.Readings.From(MicrophoneAccess.Windows);
                var state = MicrophoneAccess.Evaluate(readings);
                Checks.Check(readings.Apps == "Deny" && (deviceOff || state == MicrophoneAccess.State.AppsOff) &&
                    MicrophoneAccess.Message(readings, build).Contains(MicrophoneAccess.Step(MicrophoneAccess.State.AppsOff, build)),
                    $"“Let apps access your microphone” off in the registry reads as {state}: {MicrophoneAccess.Message(readings, build)}");
            });
            WithUserSwitch(MicrophoneAccess.DesktopAppsStore, "Deny", () =>
            {
                var readings = MicrophoneAccess.Readings.From(MicrophoneAccess.Windows);
                var state = MicrophoneAccess.Evaluate(readings);
                Checks.Check(readings.DesktopApps == "Deny" && (deviceOff || original.Apps == "Deny" || state == MicrophoneAccess.State.DesktopAppsOff) &&
                    !WindowsMicrophone.Authorized() &&
                    MicrophoneAccess.Message(readings, build).Contains(MicrophoneAccess.Step(MicrophoneAccess.State.DesktopAppsOff, build)),
                    $"“Let desktop apps access your microphone” off in the registry reads as {state}: {MicrophoneAccess.Message(readings, build)}");
            });
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException)
        {
            Checks.Skip("The microphone switches of this account cannot be written here: " + e.Message);
        }
        Checks.Check(MicrophoneAccess.Readings.From(MicrophoneAccess.Windows) == original,
            $"Both switches are back as they were ({original})");
    }

    // Removes or sets both HKCU switches, and puts each back exactly as it was, key and value, even when the check fails.
    static void WithUserSwitches(string? value, Action check)
    {
        var saved = new List<(string Key, bool Existed, object? Value, RegistryValueKind Kind)>();
        foreach (string key in new[] { MicrophoneAccess.ConsentStore, MicrophoneAccess.DesktopAppsStore })
        {
            using var existing = Registry.CurrentUser.OpenSubKey(key);
            object? before = existing?.GetValue("Value");
            saved.Add((key, existing != null, before, before == null ? RegistryValueKind.String : existing!.GetValueKind("Value")));
        }
        try
        {
            foreach (var (key, existed, _, _) in saved)
            {
                if (value == null)
                {
                    using var opened = existed ? Registry.CurrentUser.OpenSubKey(key, true) : null;
                    opened?.DeleteValue("Value", false);
                }
                else
                {
                    using var opened = Registry.CurrentUser.CreateSubKey(key, true);
                    opened.SetValue("Value", value, RegistryValueKind.String);
                }
            }
            check();
        }
        finally
        {
            foreach (var (key, existed, before, kind) in Enumerable.Reverse(saved))
            {
                if (!existed) { Registry.CurrentUser.DeleteSubKey(key, false); continue; }
                using var opened = Registry.CurrentUser.OpenSubKey(key, true);
                if (opened == null) continue;
                if (before == null) opened.DeleteValue("Value", false);
                else opened.SetValue("Value", before, kind);
            }
        }
    }

    [Check]
    static void SwitchesNeverSetAreNotTakenForOn()
    {
        var original = MicrophoneAccess.Readings.From(MicrophoneAccess.Windows, probe: false);
        int build = MicrophoneAccess.Build;
        var source = new RealRegistry();
        MicrophoneAccess.Readings Read(MicrophoneAccess.Capture opens)
        {
            source.Opens = opens;
            return MicrophoneAccess.Readings.From(source);
        }
        bool deviceOff = original.Policy == 2 || string.Equals(original.Device?.Trim(), "Deny", StringComparison.OrdinalIgnoreCase);
        string apps = MicrophoneAccess.Step(MicrophoneAccess.State.AppsOff, build), desktop = MicrophoneAccess.Step(MicrophoneAccess.State.DesktopAppsOff, build);
        try
        {
            WithUserSwitches(null, () =>
            {
                // This machine as it is, with both switches of this account never set.
                var here = MicrophoneAccess.Readings.From(MicrophoneAccess.Windows);
                var state = MicrophoneAccess.Evaluate(here);
                string message = MicrophoneAccess.Message(here, build);
                Checks.Check(here.Apps == null && here.DesktopApps == null && state != MicrophoneAccess.State.On &&
                    (!here.Server || deviceOff || message.Contains(apps) && message.Contains(desktop)),
                    $"With both switches never set this machine does not read as On but as {state}: {message}");
                var refused = Read(MicrophoneAccess.Capture.Denied);
                string words = MicrophoneAccess.Message(refused, build);
                Checks.Check(deviceOff || MicrophoneAccess.Evaluate(refused) == MicrophoneAccess.State.AppsOff && words.Contains(apps) && words.Contains(desktop) &&
                    MicrophoneAccess.Label(MicrophoneAccess.State.AppsOff) == "Off for apps",
                    $"Never set and refused when opened reads as Off for apps and names both switches: {words}");
                Checks.Check(deviceOff || MicrophoneAccess.Evaluate(Read(MicrophoneAccess.Capture.Opened)) == MicrophoneAccess.State.On,
                    "Never set and opened reads as On");
                var busy = Read(MicrophoneAccess.Capture.InUse);
                Checks.Check(deviceOff || MicrophoneAccess.Evaluate(busy) == MicrophoneAccess.State.CannotOpen &&
                    MicrophoneAccess.Message(busy, build) == "Another app is using the microphone. Close it, then press the microphone again.",
                    "Never set and in use by another app says so in plain words");
                Checks.Check(deviceOff || MicrophoneAccess.Evaluate(Read(MicrophoneAccess.Capture.NoDevice)) == MicrophoneAccess.State.NoDevice,
                    "Never set with no device to open reads as no microphone");
            });
            WithUserSwitches("Allow", () =>
            {
                // Set to Allow, the switches decide with the device-wide one: the state follows the device, and nothing is opened.
                source.Opened = 0;
                var allowed = Read(MicrophoneAccess.Capture.Denied);
                var here = MicrophoneAccess.Readings.From(MicrophoneAccess.Windows);
                bool everyAllow = string.Equals(original.Device?.Trim(), "Allow", StringComparison.OrdinalIgnoreCase) && original.Policy != 2;
                Checks.Check(here.Apps == "Allow" && here.DesktopApps == "Allow" &&
                    (!everyAllow || MicrophoneAccess.Evaluate(allowed) == MicrophoneAccess.State.On && source.Opened == 0 &&
                        MicrophoneAccess.Evaluate(here) == (here.HasDevice ? MicrophoneAccess.State.On : MicrophoneAccess.State.NoDevice)),
                    $"With both switches set to Allow the state follows the device without opening it: {MicrophoneAccess.Evaluate(allowed)} with one, " +
                    $"{MicrophoneAccess.Evaluate(here)} here");
            });
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException)
        {
            Checks.Skip("The microphone switches of this account cannot be written here: " + e.Message);
        }
        Checks.Check(MicrophoneAccess.Readings.From(MicrophoneAccess.Windows, probe: false) == original,
            $"Both switches are back exactly as they were ({original})");
    }

    [Check]
    static void TheListenerNeverShowsARawError()
    {
        try
        {
            using var capture = new WindowsMicrophone.Capture(null, (_, _) => { }, null);
            Checks.Skip("The microphone opened here, so no failure could be shown");
        }
        catch (UserIssue issue)
        {
            Checks.Check(!issue.Message.Contains("waveIn", StringComparison.OrdinalIgnoreCase) && !issue.Message.Contains("Error calling") &&
                issue.Message.EndsWith(".") && issue.InnerException != null,
                $"A microphone that cannot be opened is said in plain words (“{issue.Message}”), the code kept apart ({issue.InnerException?.Message})");
        }
        foreach (var (code, device, words) in new (int, bool, string)[]
        {
            (1, true, "Windows refused to open the microphone."), (2, true, "Windows finds no microphone."), (4, true, "Another app is using the microphone."),
            (32, true, "does not record in a format"), (6, true, "driver did not respond")
        })
            Checks.Check(MicrophoneAccess.Failure(MicrophoneAccess.FromWaveIn(code, device), MicrophoneAccess.Build).Contains(words),
                $"waveIn error {code} reads as “{words}”");
    }

    static Button Named(DependencyObject root, string name) =>
        All<Button>(root).First(button => AutomationProperties.GetName(button) == name);

    static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [Check]
    static async Task TheMicrophoneButtonSaysWhereToTurnItOnInTheBar()
    {
        var scripted = new Scripted { DesktopApps = "Deny" };
        var before = Application.Current.Windows.Cast<Window>().Where(window => window.IsVisible).ToHashSet();
        var bar = new Bar(new());
        var pages = new List<string>();
        bar.OpenSettingsPage = pages.Add;
        async Task Pressed(Button listen)
        {
            bar.Session.Status = "";
            Press(listen);
            await Checks.Until(() => bar.Session.Status != "" || bar.Session.Listening);
        }
        try
        {
            MicrophoneAccess.Live = scripted;
            bar.Open(expand:true);
            var listen = Named(bar, "Listen · Ctrl+D");
            await Pressed(listen);
            int build = MicrophoneAccess.Build;
            string step = MicrophoneAccess.Step(MicrophoneAccess.State.DesktopAppsOff, build);
            var opened = Application.Current.Windows.Cast<Window>().Where(window => window.IsVisible && !before.Contains(window) && window is not Bar).ToList();
            Checks.Check(!bar.Session.Listening && bar.Session.Status == "Windows keeps the microphone off for Airglide. Typing still works." &&
                bar.MicrophoneNote.Contains(step) && opened.Count == 0 && Named(bar, "Open microphone settings").IsVisible,
                "With desktop apps switched off the microphone button does not listen and opens no window: the bar names “" + step + "”");
            SetupChecks.Snap(bar, "microphone-off-pressed");
            Press(Named(bar, "Open microphone settings"));
            Checks.Check(pages.SequenceEqual(new[] { "privacy-microphone" }), "The note's button opens the microphone privacy page");
            scripted.Apps = "Deny";
            await bar.RecheckMicrophone();
            Checks.Check(bar.MicrophoneNote.Contains(MicrophoneAccess.Step(MicrophoneAccess.State.AppsOff, build)) && bar.Session.Status != "",
                "Coming back with another switch still off names that switch");
            scripted.Apps = scripted.DesktopApps = scripted.Device = "Allow";
            await bar.RecheckMicrophone();
            Checks.Check(bar.Session.Status == "" && bar.MicrophoneNote == "",
                "Once the switches are on, coming back to Airglide clears the status and the note by themselves");

            // Switches never set, as on a stock Windows Server: opening the microphone decides, never the default.
            scripted.Apps = scripted.DesktopApps = null;
            scripted.Installation = "Server";
            scripted.Opens = MicrophoneAccess.Capture.Denied;
            scripted.Opened = 0;
            await Pressed(listen);
            Checks.Check(!bar.Session.Listening && scripted.Opened == 1 && bar.Session.Status == "Windows keeps the microphone off for Airglide. Typing still works." &&
                bar.MicrophoneNote.StartsWith("Windows Server starts with the microphone off for apps.") &&
                bar.MicrophoneNote.Contains(MicrophoneAccess.Step(MicrophoneAccess.State.AppsOff, build) + ", then " + step) &&
                Named(bar, "Open microphone settings").IsVisible,
                "On Windows Server with the switches never set, a refused open names “Allow apps…” then “Allow desktop apps…”: " + bar.MicrophoneNote);
            SetupChecks.Snap(bar, "microphone-server-unset");
            scripted.Opens = MicrophoneAccess.Capture.InUse;
            await Pressed(listen);
            Checks.Check(!bar.Session.Listening && scripted.Opened == 2 &&
                bar.Session.Status == "Another app is using the microphone. Close it, then press the microphone again." &&
                Named(bar, "Open sound settings").IsVisible,
                "A microphone another app holds is said in plain words, with the sound page instead of the privacy page");
            Press(Named(bar, "Open sound settings"));
            Checks.Check(pages.Last() == "sound", "The note's button then opens the sound page");
            scripted.Opens = MicrophoneAccess.Capture.Opened;
            await bar.RecheckMicrophone();
            Checks.Check(bar.Session.Status == "" && bar.MicrophoneNote == "", "Once it opens, coming back clears the note");
            scripted.Installation = "Client";
            scripted.Apps = scripted.DesktopApps = "Allow";

            scripted.Device = "Deny";
            await Pressed(listen);
            Checks.Check(bar.MicrophoneNote.StartsWith("Microphone access is off for this device.") &&
                bar.MicrophoneNote.Contains(MicrophoneAccess.Step(MicrophoneAccess.State.DeviceOff, build)),
                "With the device-wide switch off the note names that switch first");
            scripted.Device = "Allow";
            await bar.RecheckMicrophone();
            scripted.Present = false;
            await Pressed(listen);
            Checks.Check(!bar.Session.Listening && bar.Session.Status == "Windows finds no microphone. Typing still works." &&
                bar.MicrophoneNote.Contains("Remote Desktop session"), "With no capture device the button says so, with what to do in a virtual machine");
            Press(Named(bar, "Dismiss microphone note"));
            Checks.Check(bar.MicrophoneNote == "" && bar.Session.Status == "" && !UserDefaults.Standard.Bool(FirstRun.RemindersOffKey),
                "Dismissing the note after a press clears it and changes nothing for later launches");
            scripted.Present = true;
            scripted.Policy = 2;
            await Pressed(listen);
            Checks.Check(!bar.Session.Listening && bar.Session.Status == "A group policy keeps the microphone off. Typing still works." &&
                bar.MicrophoneNote.Contains("Force Deny"), "A policy that forces the microphone off is named as a policy");
            Checks.Check(!Application.Current.Windows.Cast<Window>().Any(window => window.IsVisible && !before.Contains(window) && window is not Bar),
                "No press of the microphone button opened a window");
        }
        finally
        {
            MicrophoneAccess.Live = MicrophoneAccess.Windows;
            MicrophoneAccess.Forget();
            bar.Dispose();
            bar.Hide();
        }
    }
}
#endif
