using System.Windows.Automation;

namespace Airglide;

// A microphone Windows keeps off is said in the bar itself: the status says what happened, a note below it names
// the exact switch with a button to its page of Settings. No window opens for it, and it clears by itself.
sealed partial class Bar
{
    Border? microphone;
    readonly TextBlock microphoneWords = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, MaxWidth = 300,
        Margin = new(8,2,4,2), VerticalAlignment = VerticalAlignment.Center, Foreground = Ink("#171A20") };
    Button? microphoneDismiss;
    // What the status says while the microphone is off, and the defaults a launch reminder is turned off in.
    string? blocked;
    UserDefaults? reminders;

    /// Opens a page of Settings. Checks replace it to see which page would open.
    internal Action<string> OpenSettingsPage = pane => new LivePermissionClient().OpenSettings(pane);

    /// The note, or nothing while the microphone works.
    internal string MicrophoneNote => microphone?.Visibility == Visibility.Visible ? microphoneWords.Text : "";

    Border MicrophoneHint()
    {
        AutomationProperties.SetName(microphoneWords,"Microphone note");
        var settings = Btn("Microphone settings",() => OpenSettingsPage(MicrophoneAccess.SettingsPane));
        settings.BorderThickness = new(1);
        settings.BorderBrush = Ink("#C9D1DB");
        settings.FontSize = 13;
        settings.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(settings,"Open microphone settings");
        microphoneDismiss = Glyph("\uE711",DismissMicrophone,"Dismiss microphone note");
        microphoneDismiss.VerticalAlignment = VerticalAlignment.Center;
        var note = Pill(Row(microphoneWords,settings,microphoneDismiss),"#F2FFF8EC",6);
        note.CornerRadius = new(14);
        note.Margin = new(0,4,0,0);
        note.Visibility = Visibility.Collapsed;
        AutomationProperties.SetName(note,"Microphone is off");
        return note;
    }

    /// Windows decides whether desktop apps hear the microphone. While it says no, pressing the microphone button
    /// shows why and where to turn it on, instead of a Listening that would never hear anything.
    bool MicrophoneOff()
    {
        if (Program.Option("--voice-file") != null) return false;
        var readings = MicrophoneAccess.Read();
        var access = MicrophoneAccess.Evaluate(readings);
        if (!MicrophoneAccess.BlocksListening(access)) return false;
        session.Status = blocked = MicrophoneAccess.Blocked(access);
        ShowMicrophone(readings,null);
        return true;
    }

    /// Shows the note. A note shown at launch can be turned off for later launches, one after a press only dismissed.
    void ShowMicrophone(MicrophoneAccess.Readings readings, UserDefaults? launch)
    {
        if (microphone == null || microphoneDismiss == null) return;
        reminders = launch;
        microphoneWords.Text = MicrophoneAccess.Message(readings,MicrophoneAccess.Build);
        string tip = launch != null ? "Don’t remind me at launch" : "Dismiss";
        microphoneDismiss.ToolTip = tip;
        AutomationProperties.SetName(microphoneDismiss,launch != null ? tip : "Dismiss microphone note");
        microphone.Visibility = Visibility.Visible;
    }

    void HideMicrophone()
    {
        if (microphone != null) microphone.Visibility = Visibility.Collapsed;
        if (blocked != null && session.Status == blocked) session.Status = "";
        blocked = null;
        reminders = null;
    }

    void DismissMicrophone()
    {
        reminders?.Set(true,FirstRun.RemindersOffKey);
        HideMicrophone();
    }

    /// Looks again when Airglide comes back to the front, which is when a person returns from Settings.
    internal void RecheckMicrophone()
    {
        foreach (var bar in agents.ToArray())
        {
            if (bar.microphone?.Visibility != Visibility.Visible && bar.blocked == null) continue;
            var readings = MicrophoneAccess.Read();
            if (!MicrophoneAccess.BlocksListening(MicrophoneAccess.Evaluate(readings))) bar.HideMicrophone();
            // Another switch may still be off: the note follows what Windows says now.
            else bar.microphoneWords.Text = MicrophoneAccess.Message(readings,MicrophoneAccess.Build);
        }
    }
}
