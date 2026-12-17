import AVFoundation
import XCTest
@testable import Airglide

/// Apple speech without a microphone: each recognition task waits for the test to answer it.
@MainActor
private final class RecognizerStandIn: SpeechBackend {
    var onDeviceLocales: Set<String> = ["en-US"]
    private(set) var starts: [Locale] = []
    private var handler: (@Sendable (SpeechRecognitionEvent) -> Void)?

    func checkPermissions() throws {}
    func hasMicrophone() -> Bool { true }
    func supportedLocales() -> Set<Locale> { [Locale(identifier: "en-US"), Locale(identifier: "fr-FR")] }

    func supportsOnDeviceRecognition(for locale: Locale) -> Bool {
        onDeviceLocales.contains(locale.identifier.replacingOccurrences(of: "_", with: "-"))
    }

    func startRecognition(locale: Locale, onEvent: @escaping @Sendable (SpeechRecognitionEvent) -> Void) throws {
        starts.append(locale)
        handler = onEvent
    }

    func cancelRecognition() { handler = nil }
    func setAudioMuted(_ muted: Bool) {}
    func ensureEngineRunning(sounds: SoundMonitor, onLevel: @escaping @MainActor (Double) -> Void,
                             onConfigurationChange: @escaping @MainActor () -> Void) throws {}
    func restartEngine(sounds: SoundMonitor, onLevel: @escaping @MainActor (Double) -> Void,
                       onConfigurationChange: @escaping @MainActor () -> Void) throws {}
    func stopAll() { handler = nil }

    func answer(_ event: SpeechRecognitionEvent) { handler?(event) }
}

/// Permissions that are all granted, and a record of the settings panes opened.
private final class GrantedPermissions: PermissionClient {
    var keyboardOpened = 0

    func snapshot(requestedScreen: Bool, requestedControl: Bool) -> PermissionSnapshot {
        PermissionSnapshot(screenRecording: true, accessibility: true, microphone: .granted, speechRecognition: .granted,
                           requestedScreen: requestedScreen, requestedControl: requestedControl)
    }

    func requestMicrophone() async {}
    func requestRecognition() async {}
    func requestAccessibility() -> Bool { true }
    func requestScreenRecording() -> Bool { true }
    func openSettings(pane: String) {}
    func openKeyboardSettings() { keyboardOpened += 1 }
    func revealAppInFinder() {}
    func relaunchApp() {}
}

/// What the injected Dictation check answers, and how often it was asked.
@MainActor
private final class DictationAnswers {
    var status: DictationStatus = .off
    var checks = 0
}

final class DictationTests: XCTestCase {
    /// What Apple's on-device recognizer reports when Siri and Dictation are off in System Settings.
    private let dictationOff = NSError(domain: "kLSRErrorDomain", code: 201,
                                       userInfo: [NSLocalizedDescriptionKey: "Siri and Dictation are disabled"])

    /// A remote model with a saved key, screen context and desktop actions, and every permission granted.
    private let ready = Settings(provider: .gemini, endpoint: Provider.gemini.endpoint, model: "gemini-2.5-flash",
                                 allowActions: true, screenContext: true, keyScope: UUID())
    private let granted = PermissionSnapshot(screenRecording: true, accessibility: true, microphone: .granted,
                                             speechRecognition: .granted, requestedScreen: true, requestedControl: true)

    private func facts(_ dictation: DictationStatus, microphone: PermissionGrant = .granted,
                       appleSpeech: Bool = true) -> SetupFacts {
        var permissions = granted
        permissions.microphone = microphone
        return SetupFacts(permissions: permissions, settings: ready, keyStored: true, appleSpeech: appleSpeech,
                          dictation: dictation)
    }

    /// A defaults domain of its own, so nothing the tests remember reaches the app's.
    private func scratchDefaults() -> UserDefaults {
        let name = "DictationTests-\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: name)!
        addTeardownBlock { defaults.removePersistentDomain(forName: name) }
        return defaults
    }

    func testDictationOffSaysWhatToTurnOnAndWhere() {
        XCTAssertTrue(SpeechErrorPolicy.isDictationOff(dictationOff))
        XCTAssertEqual(SpeechErrorPolicy.classify(dictationOff),
                       .fatal("Dictation is off. Turn it on in System Settings, under Keyboard, then tap the mic."))
        XCTAssertEqual(SpeechErrorPolicy.dictationOffMessage,
                       "Dictation is off. Turn it on in System Settings, under Keyboard, then tap the mic.")
        // Only that domain and code mean Dictation is off.
        XCTAssertFalse(SpeechErrorPolicy.isDictationOff(NSError(domain: "kLSRErrorDomain", code: 300)))
        XCTAssertFalse(SpeechErrorPolicy.isDictationOff(NSError(domain: "kAFAssistantErrorDomain", code: 201)))
    }

    func testUnknownErrorsNameTheirDomainAndCode() {
        let unknown: [(NSError, String)] = [
            (NSError(domain: "kLSRErrorDomain", code: 300),
             "Speech recognition stopped (kLSRErrorDomain 300). Tap the mic to retry."),
            (NSError(domain: "kAFAssistantErrorDomain", code: 1700),
             "Speech recognition stopped (kAFAssistantErrorDomain 1700). Tap the mic to retry."),
            (NSError(domain: NSURLErrorDomain, code: -1009),
             "Speech recognition stopped (NSURLErrorDomain -1009). Tap the mic to retry."),
            (NSError(domain: NSCocoaErrorDomain, code: 4),
             "Speech recognition stopped (NSCocoaErrorDomain 4). Tap the mic to retry.")
        ]
        for (error, message) in unknown {
            XCTAssertEqual(SpeechErrorPolicy.classify(error), .fatal(message), message)
        }
    }

    func testKnownSpeechErrorsKeepTheirClasses() {
        XCTAssertEqual(SpeechErrorPolicy.classify(CancellationError()), .cancelled)
        XCTAssertEqual(SpeechErrorPolicy.classify(UserIssue("No microphone available.")), .fatal("No microphone available."))
        XCTAssertEqual(SpeechErrorPolicy.classify(NSError(domain: "kAFAssistantErrorDomain", code: 1110)), .idleNoSpeech)
        for code in [209, 216, 301] {
            XCTAssertEqual(SpeechErrorPolicy.classify(NSError(domain: "kAFAssistantErrorDomain", code: code)), .cancelled, "\(code)")
        }
        for code in [203, 1101, 1107] {
            XCTAssertEqual(SpeechErrorPolicy.classify(NSError(domain: "kAFAssistantErrorDomain", code: code)), .transient, "\(code)")
        }
        XCTAssertEqual(SpeechErrorPolicy.classify(NSError(domain: NSCocoaErrorDomain, code: NSUserCancelledError)), .cancelled)
        XCTAssertEqual(SpeechErrorPolicy.classify(NSError(domain: "SFSpeechErrorDomain", code: 1)), .transient)
        XCTAssertEqual(SpeechErrorPolicy.classify(NSError(domain: "com.apple.Speech", code: 2)), .transient)
    }

    @MainActor
    func testMicShowsTheDictationMessageInsteadOfRetrying() async throws {
        let recognizer = RecognizerStandIn()
        let speech = Speech(sounds: SoundMonitor(), backend: recognizer, locale: Locale(identifier: "en-US"),
                            dictation: DictationMemory(defaults: scratchDefaults()))
        var errors: [String] = []
        try await speech.start(onText: { _, _ in }, onLevel: { _ in }, onError: { errors.append($0) })
        XCTAssertEqual(recognizer.starts.count, 1)

        recognizer.answer(.error(dictationOff))
        try await waitUntil { !errors.isEmpty }
        XCTAssertEqual(errors, ["Dictation is off. Turn it on in System Settings, under Keyboard, then tap the mic."])
        XCTAssertEqual(speech.state, .failed("Dictation is off. Turn it on in System Settings, under Keyboard, then tap the mic."))
        XCTAssertEqual(recognizer.starts.count, 1)
        speech.stop()
    }

    // MARK: - The setup check names Dictation off

    func testDictationFindingAppearsOnlyWhenTheRecognizerSaysItIsOff() {
        let off = SetupFinding(kind: .dictation, title: "Dictation is off",
                               effect: "Airglide can’t hear you while it’s off. Typing still works. Turn it on in System Settings, under Keyboard.",
                               fix: .dictationSettings)
        XCTAssertEqual(SetupCheck.findings(facts(.off)), [off])
        XCTAssertEqual(SetupCheck.summary([off]),
                       "Dictation is off. Airglide can’t hear you while it’s off. Typing still works. Turn it on in System Settings, under Keyboard.")
        XCTAssertEqual(SetupCheck.findings(facts(.offLastTime)), [
            SetupFinding(kind: .dictation, title: "Dictation was off the last time you used the mic",
                         effect: "Airglide can’t hear you while it’s off. Typing still works. Turn it on in System Settings, under Keyboard.",
                         fix: .dictationSettings)
        ])
        XCTAssertEqual(SetupCheck.findings(facts(.on)), [])
        XCTAssertEqual(SetupCheck.findings(facts(.unknown)), [])
        // Whisper does not use Apple speech, so Dictation does not matter to it.
        XCTAssertEqual(SetupCheck.findings(facts(.off, appleSpeech: false)), [])
        // Voice comes last, after the microphone it also needs.
        XCTAssertEqual(SetupCheck.findings(facts(.off, microphone: .denied)).map(\.kind), [.microphone, .dictation])

        XCTAssertEqual(SetupFix.dictationSettings.button, "Open Settings")
        XCTAssertEqual(SetupFix.dictationSettings.place, "System Settings → Keyboard → Dictation")
        XCTAssertEqual(LivePermissionClient.keyboardSettingsURL, "x-apple.systempreferences:com.apple.Keyboard-Settings.extension")
    }

    func testReportNamesDictationOnlyWhenItIsKnown() {
        XCTAssertEqual(SetupCheck.report(facts(.off), testRequested: false, fromShell: false), [
            "Airglide setup check",
            "Accessibility: Enabled",
            "Screen Recording: Enabled",
            "Microphone: Enabled",
            "Speech Recognition: Enabled",
            "Dictation: off",
            "Model: Gemini",
            "API key: saved",
            "Screen context: on",
            "Desktop actions: on",
            "Connection: not tested (add --test-connection to test it)",
            "To fix, most important first:",
            "1. Dictation is off. Airglide can’t hear you while it’s off. Typing still works. Turn it on in System Settings, under Keyboard.",
            "   Fix: System Settings → Keyboard → Dictation"
        ])
        XCTAssertTrue(SetupCheck.report(facts(.offLastTime), testRequested: false, fromShell: false)
            .contains("Dictation: off the last time the mic was used"))
        let on = SetupCheck.report(facts(.on), testRequested: false, fromShell: false)
        XCTAssertTrue(on.contains("Dictation: on"))
        XCTAssertEqual(on.last, "Everything is set up.")
        XCTAssertFalse(SetupCheck.report(facts(.unknown), testRequested: false, fromShell: false)
            .contains(where: { $0.hasPrefix("Dictation") }))
        XCTAssertFalse(SetupCheck.report(facts(.off, appleSpeech: false), testRequested: false, fromShell: false)
            .contains(where: { $0.hasPrefix("Dictation") }))
    }

    func testCheckRemembersWhatTheMicFoundWhenTheRecognizerCannotTell() async {
        let memory = DictationMemory(defaults: scratchDefaults())
        XCTAssertFalse(memory.wasOff)
        let unknown = await SetupCheck.dictationStatus(probe: { .unknown }, memory: memory, micRecognizing: false)
        XCTAssertEqual(unknown, .unknown)

        let off = await SetupCheck.dictationStatus(probe: { .off }, memory: memory, micRecognizing: false)
        XCTAssertEqual(off, .off)
        XCTAssertTrue(memory.wasOff)
        let remembered = await SetupCheck.dictationStatus(probe: { .unknown }, memory: memory, micRecognizing: false)
        XCTAssertEqual(remembered, .offLastTime)

        // Once the recognizer works, the finding goes and stays gone.
        let on = await SetupCheck.dictationStatus(probe: { .on }, memory: memory, micRecognizing: false)
        XCTAssertEqual(on, .on)
        XCTAssertFalse(memory.wasOff)
        let after = await SetupCheck.dictationStatus(probe: { .unknown }, memory: memory, micRecognizing: false)
        XCTAssertEqual(after, .unknown)
    }

    func testCheckLeavesTheRecognizerAloneWhileTheMicRecognizesOnThisMac() async {
        let memory = DictationMemory(defaults: scratchDefaults())
        memory.recordOff()
        let status = await SetupCheck.dictationStatus(probe: {
            XCTFail("No second request beside the mic's")
            return .off
        }, memory: memory, micRecognizing: true)
        XCTAssertEqual(status, .on)
        XCTAssertFalse(memory.wasOff)
    }

    func testProbeTrustsOnlyTheRecognizersOwnAnswers() {
        XCTAssertEqual(DictationProbe.status(for: dictationOff), .off)
        XCTAssertEqual(DictationProbe.status(for: NSError(domain: "kAFAssistantErrorDomain", code: 1110)), .on)
        XCTAssertEqual(DictationProbe.status(for: NSError(domain: "kLSRErrorDomain", code: 300)), .unknown)
        XCTAssertEqual(DictationProbe.status(for: NSError(domain: "kAFAssistantErrorDomain", code: 203)), .unknown)
        XCTAssertEqual(DictationProbe.status(for: CancellationError()), .unknown)
    }

    @MainActor
    func testSetupViewFindingComesAndGoesWithTheCheck() async throws {
        let answers = DictationAnswers()
        let model = SetupCheckModel(settings: { self.ready }, keyLookup: { _ in true },
                                    testAction: { _ in XCTFail("No test request"); return nil }, appleSpeech: true,
                                    dictationCheck: {
                                        answers.checks += 1
                                        return answers.status
                                    })
        try await waitUntil { model.dictation == .off }
        XCTAssertEqual(SetupCheck.findings(model.facts(permissions: granted)).map(\.kind), [.dictation])

        // Back from System Settings with Dictation on, the check runs again and the finding goes.
        answers.status = .on
        model.refresh()
        try await waitUntil { model.dictation == .on }
        XCTAssertEqual(SetupCheck.findings(model.facts(permissions: granted)), [])
        XCTAssertEqual(answers.checks, 2)

        // With Whisper the check never runs.
        let whisper = SetupCheckModel(settings: { self.ready }, keyLookup: { _ in true }, testAction: { _ in nil },
                                      appleSpeech: false, dictationCheck: {
                                          answers.checks += 1
                                          return .off
                                      })
        whisper.refresh()
        try await Task.sleep(for: .milliseconds(50))
        XCTAssertEqual(whisper.dictation, .unknown)
        XCTAssertEqual(answers.checks, 2)
    }

    @MainActor
    func testOpenSettingsGoesToKeyboard() {
        let client = GrantedPermissions()
        let coordinator = PermissionsCoordinator(client: client, defaults: scratchDefaults())
        coordinator.openDictationSettings()
        XCTAssertEqual(client.keyboardOpened, 1)
        XCTAssertEqual(coordinator.statusMessage,
                       "Opened System Settings for Keyboard. Turn on Dictation, then return here or click Refresh.")
    }

    @MainActor
    func testMicRemembersDictationOffUntilRecognitionWorks() async throws {
        let memory = DictationMemory(defaults: scratchDefaults())
        let recognizer = RecognizerStandIn()
        let speech = Speech(sounds: SoundMonitor(), backend: recognizer, locale: Locale(identifier: "en-US"),
                            dictation: memory)
        var errors: [String] = []
        try await speech.start(onText: { _, _ in }, onLevel: { _ in }, onError: { errors.append($0) })
        recognizer.answer(.error(dictationOff))
        try await waitUntil { !errors.isEmpty }
        XCTAssertTrue(memory.wasOff)
        speech.stop()

        // Other errors leave it as it is.
        try await speech.start(onText: { _, _ in }, onLevel: { _ in }, onError: { errors.append($0) })
        recognizer.answer(.error(NSError(domain: "kLSRErrorDomain", code: 300)))
        try await waitUntil { errors.count == 2 }
        XCTAssertEqual(errors.last, "Speech recognition stopped (kLSRErrorDomain 300). Tap the mic to retry.")
        XCTAssertTrue(memory.wasOff)
        speech.stop()

        var heard: [String] = []
        try await speech.start(onText: { text, final in if final { heard.append(text) } }, onLevel: { _ in },
                               onError: { errors.append($0) })
        recognizer.answer(.result("Open calculator", isFinal: true))
        try await waitUntil { !heard.isEmpty }
        XCTAssertEqual(heard, ["Open calculator"])
        XCTAssertFalse(memory.wasOff)
        XCTAssertTrue(DictationMemory.micRecognizing.withLock { $0 })
        speech.stop()
        XCTAssertFalse(DictationMemory.micRecognizing.withLock { $0 })
    }

    @MainActor
    private func waitUntil(timeout: Duration = .seconds(2), condition: @MainActor () -> Bool) async throws {
        let deadline = ContinuousClock.now + timeout
        while !condition() {
            if ContinuousClock.now >= deadline {
                XCTFail("Timed out waiting for condition")
                return
            }
            try await Task.sleep(for: .milliseconds(10))
        }
    }
}
