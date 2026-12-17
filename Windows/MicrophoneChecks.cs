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
        public string? Device, Apps, DesktopApps;
        public int? Policy;
        public bool Present = true;
        public string? Text(bool machine, string key, string value) =>
            machine ? Device : key.EndsWith("NonPackaged", StringComparison.Ordinal) ? DesktopApps : Apps;
        public int? Number(bool machine, string key, string value) => Policy;
        public bool HasCaptureDevice() => Present;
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
            snapshot.InputDevice == readings.HasDevice && WindowsMicrophone.Authorized() == !MicrophoneAccess.SwitchedOff(state) && state != MicrophoneAccess.State.Policy,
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
        try
        {
            MicrophoneAccess.Live = scripted;
            bar.Open(expand:true);
            var listen = Named(bar, "Listen · Ctrl+D");
            Press(listen);
            await Task.Delay(150);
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
            bar.RecheckMicrophone();
            Checks.Check(bar.MicrophoneNote.Contains(MicrophoneAccess.Step(MicrophoneAccess.State.AppsOff, build)) && bar.Session.Status != "",
                "Coming back with another switch still off names that switch");
            scripted.Apps = scripted.DesktopApps = "Allow";
            bar.RecheckMicrophone();
            Checks.Check(bar.Session.Status == "" && bar.MicrophoneNote == "",
                "Once the switches are on, coming back to Airglide clears the status and the note by themselves");

            scripted.Device = "Deny";
            Press(listen);
            Checks.Check(bar.MicrophoneNote.StartsWith("Microphone access is off for this device.") &&
                bar.MicrophoneNote.Contains(MicrophoneAccess.Step(MicrophoneAccess.State.DeviceOff, build)),
                "With the device-wide switch off the note names that switch first");
            scripted.Device = null;
            bar.RecheckMicrophone();
            scripted.Present = false;
            Press(listen);
            Checks.Check(!bar.Session.Listening && bar.Session.Status == "Windows finds no microphone. Typing still works." &&
                bar.MicrophoneNote.Contains("Remote Desktop session"), "With no capture device the button says so, with what to do in a virtual machine");
            Press(Named(bar, "Dismiss microphone note"));
            Checks.Check(bar.MicrophoneNote == "" && bar.Session.Status == "" && !UserDefaults.Standard.Bool(FirstRun.RemindersOffKey),
                "Dismissing the note after a press clears it and changes nothing for later launches");
            scripted.Present = true;
            scripted.Policy = 2;
            Press(listen);
            Checks.Check(!bar.Session.Listening && bar.Session.Status == "A group policy keeps the microphone off. Typing still works." &&
                bar.MicrophoneNote.Contains("Force Deny"), "A policy that forces the microphone off is named as a policy");
            Checks.Check(!Application.Current.Windows.Cast<Window>().Any(window => window.IsVisible && !before.Contains(window) && window is not Bar),
                "No press of the microphone button opened a window");
        }
        finally
        {
            MicrophoneAccess.Live = MicrophoneAccess.Windows;
            bar.Dispose();
            bar.Hide();
        }
    }
}
#endif
