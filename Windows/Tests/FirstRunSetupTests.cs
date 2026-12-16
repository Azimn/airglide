namespace Airglide;

file sealed class FakePermissionClient : PermissionClient
{
    public bool ScreenRecording, Accessibility;
    public PermissionGrant Microphone = PermissionGrant.NotDetermined;
    public PermissionGrant SpeechRecognition = PermissionGrant.NotDetermined;
    public PermissionGrant Shortcut = PermissionGrant.Granted;

    public readonly List<string> RequestOrder = new();
    public readonly List<string> OpenedPanes = new();
    public int RevealCount, RelaunchCount, ElevatedCount;

    public bool GrantMicOnRequest, GrantSpeechOnRequest, GrantAccessibilityOnRequest, GrantScreenOnRequest, GrantShortcutOnRequest;

    public PermissionSnapshot Snapshot(bool requestedScreen, bool requestedControl) =>
        new(ScreenRecording, Accessibility, Microphone, SpeechRecognition, requestedScreen, requestedControl) { Shortcut = Shortcut };

    public Task RequestMicrophone()
    {
        RequestOrder.Add("mic");
        Microphone = GrantMicOnRequest ? PermissionGrant.Granted : PermissionGrant.Denied;
        return Task.CompletedTask;
    }

    public Task RequestRecognition()
    {
        RequestOrder.Add("speech");
        SpeechRecognition = GrantSpeechOnRequest ? PermissionGrant.Granted : PermissionGrant.Denied;
        return Task.CompletedTask;
    }

    public bool RequestAccessibility()
    {
        RequestOrder.Add("accessibility");
        if (GrantAccessibilityOnRequest) Accessibility = true;
        return Accessibility;
    }

    public bool RequestScreenRecording()
    {
        RequestOrder.Add("screen");
        if (GrantScreenOnRequest) ScreenRecording = true;
        return ScreenRecording;
    }

    public bool RequestShortcut()
    {
        RequestOrder.Add("shortcut");
        if (GrantShortcutOnRequest) Shortcut = PermissionGrant.Granted;
        return Shortcut.IsGranted;
    }

    public void OpenSettings(string pane) => OpenedPanes.Add(pane);
    public void RevealAppInExplorer() => RevealCount++;
    public void RelaunchApp() => RelaunchCount++;
    public void RelaunchElevated() => ElevatedCount++;
}

public partial class FirstRunSetupTests
{
    static UserDefaults MakeDefaults() => new();

    [Fact]
    public async Task TestPermissionsPartialGrantsAndRecoveryHints()
    {
        var defaults = MakeDefaults();
        var client = new FakePermissionClient();
        var coordinator = new PermissionsCoordinator(client, defaults, TimeSpan.FromMilliseconds(5));

        // Fresh launch: typed prompts work immediately even with nothing granted.
        Assert.True(coordinator.Snapshot.CanTypeCommands);
        Assert.False(coordinator.Snapshot.CanCaptureScreen);
        Assert.False(coordinator.Snapshot.CanControlDesktop);
        Assert.False(coordinator.Snapshot.CanUseVoice);
        Assert.Equal(new[] { "Screen visibility", "Desktop editing & clicks", "Voice input" },
            coordinator.Snapshot.DisabledCapabilities);

        // Grant screen capture only; skip the microphone and leave desktop control refused.
        client.GrantScreenOnRequest = true;
        await coordinator.Request(PermissionKind.ScreenRecording);
        await coordinator.Request(PermissionKind.Accessibility);

        Assert.True(coordinator.Snapshot.CanCaptureScreen);
        Assert.False(coordinator.Snapshot.CanControlDesktop);
        Assert.False(coordinator.Snapshot.CanUseVoice);
        Assert.True(coordinator.Snapshot.CanTypeCommands);
        Assert.True(coordinator.Snapshot.HasPartialGrants);
        Assert.False(coordinator.Snapshot.NeedsRelaunchHint);

        var axStatus = coordinator.Snapshot.Status(PermissionKind.Accessibility);
        Assert.Equal(PermissionGrant.NeedsSettings, axStatus.Grant);
        Assert.True(axStatus.CanRevealApp);
        Assert.NotNull(axStatus.RecoveryHint);

        coordinator.OpenSettings(PermissionKind.Accessibility);
        coordinator.RevealAppInExplorer();
        Assert.Equal(new[] { PermissionKind.Accessibility.SettingsPane }, client.OpenedPanes);
        Assert.Equal(1, client.RevealCount);

        // Losing the screen (for example a disconnected remote session) surfaces the relaunch hint.
        client.ScreenRecording = false;
        coordinator.Refresh();
        Assert.True(coordinator.Snapshot.NeedsRelaunchHint);
        Assert.True(coordinator.Snapshot.Status(PermissionKind.ScreenRecording).NeedsRelaunch);
        coordinator.RelaunchApp();
        Assert.Equal(1, client.RelaunchCount);
    }

    [Fact]
    public async Task TestPermissionsSetupAllRequestsScreenLastAndSupportsCancellation()
    {
        var client = new FakePermissionClient
        {
            GrantMicOnRequest = true, GrantSpeechOnRequest = true,
            GrantAccessibilityOnRequest = true, GrantScreenOnRequest = true
        };

        var coordinator = new PermissionsCoordinator(client, MakeDefaults(), TimeSpan.FromMilliseconds(5));
        coordinator.SetupAll = true;
        await coordinator.RunSetupAll();

        Assert.Equal(new[] { "mic", "speech", "accessibility", "screen" }, client.RequestOrder);
        Assert.True(coordinator.Snapshot.AllGranted);
        Assert.False(coordinator.SetupAll);

        // Cancellation while waiting on desktop control stops before screen capture.
        var blockedClient = new FakePermissionClient { GrantMicOnRequest = true, GrantSpeechOnRequest = true };

        var coordinator2 = new PermissionsCoordinator(blockedClient, MakeDefaults(), TimeSpan.FromMilliseconds(10));
        coordinator2.StartSetupAll();
        await Task.Delay(40);
        Assert.True(coordinator2.WaitingForSettings);
        coordinator2.CancelSetupAll();
        Assert.False(coordinator2.SetupAll);
        Assert.False(coordinator2.WaitingForSettings);
        await Task.Delay(40);
        Assert.DoesNotContain("screen", blockedClient.RequestOrder);
    }
}

// What Windows adds to the Mac permission model: the gates that exist only here.
public class WindowsPermissionGateTests
{
    [Fact]
    public void MicrophoneConsentReadsTheThreeWindowsSwitches()
    {
        Assert.Equal(PermissionGrant.Granted, LivePermissionClient.MapConsent("Allow", "Allow", "Allow", true));
        Assert.Equal(PermissionGrant.Granted, LivePermissionClient.MapConsent(null, null, null, true));
        Assert.Equal(PermissionGrant.Restricted, LivePermissionClient.MapConsent("Deny", "Allow", "Allow", true));
        Assert.Equal(PermissionGrant.Denied, LivePermissionClient.MapConsent("Allow", "deny", "Allow", true));
        Assert.Equal(PermissionGrant.Denied, LivePermissionClient.MapConsent("Allow", "Allow", "Deny", true));
        Assert.Equal(PermissionGrant.NeedsSettings, LivePermissionClient.MapConsent("Allow", "Allow", "Allow", false));
        // A refusal is reported before a missing device, because consent is what the person can change in Settings.
        Assert.Equal(PermissionGrant.Denied, LivePermissionClient.MapConsent(null, "Deny", null, false));
    }

    [Fact]
    public void MicrophoneHintsSeparateConsentFromAMissingDevice()
    {
        var consent = PermissionSnapshot.Empty with { Microphone = PermissionGrant.Denied };
        Assert.Contains("denied", consent.Status(PermissionKind.Microphone).RecoveryHint);
        var missing = PermissionSnapshot.Empty with { Microphone = PermissionGrant.NeedsSettings, InputDevice = false };
        Assert.Contains("No microphone is connected", missing.Status(PermissionKind.Microphone).RecoveryHint);
        var busy = PermissionSnapshot.Empty with { Microphone = PermissionGrant.NeedsSettings };
        Assert.Contains("could not be opened", busy.Status(PermissionKind.Microphone).RecoveryHint);
        Assert.Null((PermissionSnapshot.Empty with { Microphone = PermissionGrant.Granted }).Status(PermissionKind.Microphone).RecoveryHint);
    }

    [Fact]
    public void SpeechRuntimeNeedsBothFilesAndOnlyNagsAfterARequest()
    {
        Assert.Equal(PermissionGrant.Granted, LivePermissionClient.MapSpeech(true, true));
        Assert.Equal(PermissionGrant.NotDetermined, LivePermissionClient.MapSpeech(true, false));
        Assert.Equal(PermissionGrant.NotDetermined, LivePermissionClient.MapSpeech(false, true));
        Assert.Equal(PermissionGrant.NeedsSettings, LivePermissionClient.MapSpeech(false, true, requested: true));
        var status = (PermissionSnapshot.Empty with { SpeechRecognition = PermissionGrant.NeedsSettings })
            .Status(PermissionKind.SpeechRecognition);
        Assert.Contains("Get-Media.ps1 -Whisper", status.RecoveryHint);
        Assert.Equal("runtime", PermissionKind.SpeechRecognition.SettingsPane);
    }

    [Fact]
    public void ElevatedWindowsAreNamedWithoutRevokingDesktopControl()
    {
        Assert.Equal("", LivePermissionClient.ElevatedSummary(Array.Empty<string>()));
        Assert.Equal("Taskmgr, regedit", LivePermissionClient.ElevatedSummary(new[] { "Taskmgr", "regedit", "taskmgr", " " }));
        Assert.Equal("a, b, c and 2 more", LivePermissionClient.ElevatedSummary(new[] { "a", "b", "c", "d", "e" }));

        var snapshot = new PermissionSnapshot(true, true, PermissionGrant.Granted, PermissionGrant.Granted, true, true)
            { ElevatedApps = "Taskmgr" };
        Assert.True(snapshot.AllGranted);
        var status = snapshot.Status(PermissionKind.Accessibility);
        Assert.Equal(PermissionGrant.Granted, status.Grant);
        Assert.True(status.CanElevate);
        Assert.False(status.CanRevealApp);
        Assert.Contains("Taskmgr", status.RecoveryHint);

        var refused = PermissionSnapshot.Empty with { RequestedControl = true };
        Assert.True(refused.Status(PermissionKind.Accessibility).CanElevate);
        Assert.Null((snapshot with { ElevatedApps = "" }).Status(PermissionKind.Accessibility).RecoveryHint);
    }

    [Fact]
    public void CaptureExclusionIsReportedWithoutBlockingCapture()
    {
        var snapshot = new PermissionSnapshot(true, true, PermissionGrant.Granted, PermissionGrant.Granted, false, false)
            { CaptureExclusion = false };
        var status = snapshot.Status(PermissionKind.ScreenRecording);
        Assert.Equal(PermissionGrant.Granted, status.Grant);
        Assert.False(status.NeedsRelaunch);
        Assert.Contains("cannot hide Airglide", status.RecoveryHint);
        Assert.True(snapshot.CanCaptureScreen);
    }

    [Fact]
    public async Task ShortcutIsItsOwnGateWithARetry()
    {
        var client = new FakePermissionClient { Shortcut = PermissionGrant.NeedsSettings };
        var coordinator = new PermissionsCoordinator(client, new UserDefaults(), TimeSpan.FromMilliseconds(5));
        Assert.Contains("Global shortcut", coordinator.Snapshot.DisabledCapabilities);
        Assert.False(coordinator.Snapshot.AllGranted);

        await coordinator.Request(PermissionKind.Shortcut);
        Assert.Equal(new[] { "shortcut" }, client.RequestOrder);
        Assert.Contains("Ctrl+Alt+G is in use", coordinator.StatusMessage);

        client.GrantShortcutOnRequest = true;
        await coordinator.Request(PermissionKind.Shortcut);
        Assert.True(coordinator.Snapshot.CanUseShortcut);
        Assert.Contains("Global shortcut", coordinator.Snapshot.EnabledCapabilities);
        Assert.Equal("", coordinator.StatusMessage);
    }

    [Fact]
    public async Task SetupAllRetriesTheShortcutBeforeScreenCapture()
    {
        var client = new FakePermissionClient
        {
            Shortcut = PermissionGrant.NeedsSettings, GrantShortcutOnRequest = true, GrantMicOnRequest = true,
            GrantSpeechOnRequest = true, GrantAccessibilityOnRequest = true, GrantScreenOnRequest = true
        };
        var coordinator = new PermissionsCoordinator(client, new UserDefaults(), TimeSpan.FromMilliseconds(5));
        int changes = 0;
        coordinator.Changed += () => changes++;
        coordinator.SetupAll = true;
        await coordinator.RunSetupAll();
        Assert.Equal(new[] { "mic", "speech", "accessibility", "shortcut", "screen" }, client.RequestOrder);
        Assert.True(coordinator.Snapshot.AllGranted);
        Assert.Equal("All permissions enabled.", coordinator.StatusMessage);
        Assert.True(changes > 0);
    }

    [Fact]
    public void EveryGateHasATitleDetailIconAndPlaceToFixIt()
    {
        Assert.Equal(5, PermissionKind.AllCases.Count);
        foreach (var kind in PermissionKind.AllCases)
        {
            Assert.NotEqual("", kind.Title);
            Assert.NotEqual("", kind.Detail);
            Assert.NotEqual("", kind.Icon);
            Assert.NotEqual("", kind.SettingsPane);
            Assert.Equal(kind.RawValue, kind.Id);
        }
        Assert.Equal("privacy-microphone", PermissionKind.Microphone.SettingsPane);
        Assert.True(PermissionKind.Microphone.IsOptionalForTyping);
        Assert.False(PermissionKind.ScreenRecording.IsOptionalForTyping);
    }

    [Fact]
    public void SetupIsRememberedAndAutomaticApprovalStartsOff()
    {
        var defaults = new UserDefaults();
        Assert.True(AccessSetup.NeedsSetup(defaults));
        Assert.False(AccessSetup.Automatic(defaults));
        defaults.Set(true, AccessSetup.CompletedKey);
        Assert.False(AccessSetup.NeedsSetup(defaults));
        // Finishing setup and granting every gate leaves automatic approval alone.
        Assert.False(AccessSetup.Automatic(defaults));
        defaults.Set(true, AccessSetup.AutomaticKey);
        Assert.True(AccessSetup.Automatic(defaults));
    }
}
