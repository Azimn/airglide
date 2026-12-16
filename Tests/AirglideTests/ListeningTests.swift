import AppKit
import Combine
import XCTest
@testable import Airglide

/// A microphone that plays a script: partial transcripts and input levels, in real time.
@MainActor
private final class ScriptedMic: Dictation {
    var turns = 0
    private var text: ((String, Bool) -> Void)?
    private var level: ((Double) -> Void)?

    func start(onText: @escaping (String, Bool) -> Void, onLevel: @escaping (Double) -> Void,
               onError: @escaping (String) -> Void) async throws {
        turns += 1
        text = onText
        level = onLevel
    }

    func stop() {
        text = nil
        level = nil
    }

    func partial(_ words: String) {
        text?(words, false)
    }

    /// Feeds the input level every 20 ms, as the audio tap does.
    func sound(_ value: Double, for duration: Duration) async throws {
        let end = ContinuousClock.now + duration
        while ContinuousClock.now < end {
            level?(value)
            try await Task.sleep(for: .milliseconds(20))
        }
    }
}

@MainActor
final class ListeningTests: XCTestCase {
    private var statuses: [String] = []
    private var watching: AnyCancellable?

    private func listen() async throws -> (Session, ScriptedMic) {
        let mic = ScriptedMic()
        let session = Session(desktop: Desktop(screen: try XCTUnwrap(NSScreen.main)), speech: mic)
        session.launchSettings = Settings()
        statuses = []
        watching = session.$status.sink { [weak self] in self?.statuses.append($0) }
        session.toggleMic()
        let deadline = ContinuousClock.now + .seconds(2)
        while mic.turns == 0 && ContinuousClock.now < deadline {
            try await Task.sleep(for: .milliseconds(5))
        }
        XCTAssertEqual(mic.turns, 1)
        return (session, mic)
    }

    /// A fragment sent as a command has no answer in the offline preview and asks for a model.
    private var fragments: [String] { statuses.filter { $0.hasPrefix("Choose a model") } }

    func testQuietMicrophoneHearsTheWholeSentence() async throws {
        let (session, mic) = try await listen()
        // The level never reaches 0.08: a quiet microphone or low input gain.
        try await mic.sound(0.004, for: .milliseconds(300))
        for words in ["Can", "Can you", "Can you hear", "Can you hear me?"] {
            mic.partial(words)
            try await mic.sound(0.03, for: .milliseconds(300))
        }
        try await mic.sound(0.004, for: .seconds(2))

        XCTAssertEqual(fragments, [])
        XCTAssertEqual(mic.turns, 2, "One sentence is one command and one new turn.")
        XCTAssertEqual(session.workers.count, 1)
        XCTAssertEqual(session.reply?.text, "Yes, I can hear you")
        XCTAssertTrue(session.listening)
        session.stop()
    }

    func testShortPauseDoesNotSplitTheSentence() async throws {
        let (session, mic) = try await listen()
        try await mic.sound(0.01, for: .milliseconds(200))
        mic.partial("Can you")
        try await mic.sound(0.4, for: .milliseconds(300))
        // A breath in the middle of the sentence.
        try await mic.sound(0.01, for: .milliseconds(500))
        mic.partial("Can you hear me?")
        try await mic.sound(0.4, for: .milliseconds(300))
        try await mic.sound(0.01, for: .seconds(2))

        XCTAssertEqual(fragments, [])
        XCTAssertEqual(mic.turns, 2, "One sentence is one command and one new turn.")
        XCTAssertEqual(session.workers.count, 1)
        XCTAssertEqual(session.reply?.text, "Yes, I can hear you")
        session.stop()
    }

    func testLongPauseSeparatesTwoCommands() async throws {
        let (session, mic) = try await listen()
        try await mic.sound(0.01, for: .milliseconds(200))
        mic.partial("Can you hear")
        try await mic.sound(0.4, for: .milliseconds(300))
        mic.partial("Can you hear me?")
        try await mic.sound(0.4, for: .milliseconds(200))
        try await mic.sound(0.01, for: .milliseconds(1800))
        mic.partial("Meanwhile, can you")
        try await mic.sound(0.4, for: .milliseconds(300))
        mic.partial("Meanwhile, can you hear me?")
        try await mic.sound(0.4, for: .milliseconds(200))
        try await mic.sound(0.01, for: .seconds(2))

        XCTAssertEqual(fragments, [])
        XCTAssertEqual(mic.turns, 3, "Two sentences are two commands.")
        XCTAssertEqual(session.workers.count, 2)
        XCTAssertTrue(session.workers.allSatisfy { $0.result?.text == "Yes, I can hear you" })
        session.stop()
    }

    func testTypedCorrectionWinsOverPendingSentence() async throws {
        let (session, mic) = try await listen()
        mic.partial("While you're doing that, can you")
        try await mic.sound(0.4, for: .milliseconds(100))
        session.submit("Can you hear me?")
        try await mic.sound(0.01, for: .seconds(2))

        XCTAssertEqual(fragments, [])
        XCTAssertEqual(session.workers.count, 1)
        XCTAssertEqual(session.reply?.text, "I can read your message")
        XCTAssertTrue(session.listening)
        session.stop()
    }
}
