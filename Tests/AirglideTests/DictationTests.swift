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

final class DictationTests: XCTestCase {
    /// What Apple's on-device recognizer reports when Siri and Dictation are off in System Settings.
    private let dictationOff = NSError(domain: "kLSRErrorDomain", code: 201,
                                       userInfo: [NSLocalizedDescriptionKey: "Siri and Dictation are disabled"])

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
        let speech = Speech(sounds: SoundMonitor(), backend: recognizer, locale: Locale(identifier: "en-US"))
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
