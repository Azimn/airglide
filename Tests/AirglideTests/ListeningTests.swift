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

/// Plays levels and partial transcripts on a simulated clock, 20 ms at a time.
private struct Timeline {
    var endpoint = VoiceEndpoint()
    var room = SoundFloor()
    var commands: [String] = []
    var loudest = 0.0
    var now = ContinuousClock.now

    mutating func partial(_ words: String) {
        endpoint.hear(words, at: now)
    }

    mutating func sound(_ level: Double, for milliseconds: Int) {
        loudest = max(loudest, level)
        for _ in 0..<(milliseconds / 20) {
            now += .milliseconds(20)
            if room.hears(level, after: 0.02) { endpoint.heardSound(at: now) }
            if let due = endpoint.deadline, now >= due { commands.append(endpoint.finish()) }
        }
    }
}

final class VoiceEndpointTests: XCTestCase {
    private let sentence = ["open", "open the", "open the notes app", "open the notes app and write hello"]

    func testQuietMicrophoneGivesOneWholeCommand() {
        var line = Timeline()
        line.sound(0.004, for: 300)
        for words in sentence {
            line.partial(words)
            line.sound(0.03, for: 300)
        }
        line.sound(0.004, for: 2000)
        XCTAssertLessThan(line.loudest, 0.08)
        XCTAssertEqual(line.commands, ["open the notes app and write hello"])
    }

    func testQuietMicrophoneWaitsForASlowRecognizer() {
        var line = Timeline()
        line.sound(0.004, for: 300)
        for words in sentence {
            line.partial(words)
            // The speaker keeps talking while the next partial is 1.2 seconds away.
            line.sound(0.03, for: 1200)
        }
        line.sound(0.004, for: 2000)
        XCTAssertLessThan(line.loudest, 0.08)
        XCTAssertEqual(line.commands, ["open the notes app and write hello"])
    }

    func testShortPauseKeepsOneCommand() {
        var line = Timeline()
        line.sound(0.01, for: 200)
        line.partial("open the notes app")
        line.sound(0.4, for: 300)
        line.sound(0.01, for: 500)
        line.partial("open the notes app and write hello")
        line.sound(0.4, for: 300)
        line.sound(0.01, for: 2000)
        XCTAssertEqual(line.commands, ["open the notes app and write hello"])
    }

    func testLongPauseGivesTwoCommands() {
        var line = Timeline()
        line.sound(0.01, for: 200)
        line.partial("open the notes app")
        line.sound(0.4, for: 400)
        line.sound(0.01, for: 1500)
        line.partial("write hello")
        line.sound(0.4, for: 400)
        line.sound(0.01, for: 2000)
        XCTAssertEqual(line.commands, ["open the notes app", "write hello"])
    }

    func testPauseIsMeasuredFromTheLastWordAndTheLastSound() {
        let timing = VoiceEndpoint.Timing()
        let start = ContinuousClock.now
        var endpoint = VoiceEndpoint()
        XCTAssertNil(endpoint.deadline)
        endpoint.hear("open", at: start)
        XCTAssertEqual(endpoint.deadline, start + timing.pause)
        endpoint.heardSound(at: start + .milliseconds(500))
        XCTAssertEqual(endpoint.deadline, start + .milliseconds(500) + timing.pause)
        endpoint.hear("open the", at: start + .milliseconds(900))
        XCTAssertEqual(endpoint.deadline, start + .milliseconds(900) + timing.pause)
        // The same words again do not hold the sentence open.
        XCTAssertFalse(endpoint.hear("open the", at: start + .milliseconds(1500)))
        XCTAssertEqual(endpoint.deadline, start + .milliseconds(900) + timing.pause)
        XCTAssertEqual(endpoint.finish(), "open the")
        XCTAssertFalse(endpoint.isOpen)
        XCTAssertNil(endpoint.deadline)
    }

    func testLoudRoomStillEndsTheCommand() {
        var line = Timeline()
        line.partial("play some music")
        line.sound(0.5, for: 1900)
        XCTAssertEqual(line.commands, [])
        line.sound(0.5, for: 200)
        XCTAssertEqual(line.commands, ["play some music"])
    }

    func testVeryLongSpeechIsCutAtTheCeiling() {
        var line = Timeline()
        var words = "word"
        for _ in 0..<98 {
            line.partial(words)
            line.sound(0.4, for: 300)
            words += " word"
        }
        XCTAssertEqual(line.commands, [])
        for _ in 0..<4 {
            line.partial(words)
            line.sound(0.4, for: 300)
            words += " word"
        }
        XCTAssertEqual(line.commands.count, 1)
    }

    func testTranscriptThatStartsOverKeepsEarlierWords() {
        let start = ContinuousClock.now
        var endpoint = VoiceEndpoint()
        endpoint.hear("open the nodes", at: start)
        endpoint.hear("open the notes app", at: start)
        XCTAssertEqual(endpoint.text, "open the notes app")
        endpoint.hear("and", at: start)
        endpoint.hear("and write hello", at: start)
        XCTAssertEqual(endpoint.finish(), "open the notes app and write hello")

        XCTAssertFalse(VoiceEndpoint.startsOver(from: "I scream for", to: "ice cream"))
        XCTAssertFalse(VoiceEndpoint.startsOver(from: "open the notes app", to: "open"))
        XCTAssertFalse(VoiceEndpoint.startsOver(from: "open the", to: "and"))
    }

    func testNoiseFloorFollowsTheRoom() {
        var quiet = SoundFloor()
        for _ in 0..<50 { XCTAssertFalse(quiet.hears(0.004, after: 0.02)) }
        XCTAssertTrue(quiet.hears(0.03, after: 0.02))
        // A muted input says nothing about the room.
        for _ in 0..<50 { XCTAssertFalse(quiet.hears(0, after: 0.02)) }
        XCTAssertTrue(quiet.hears(0.03, after: 0.02))
        XCTAssertFalse(quiet.hears(0.004, after: 0.02))

        var fan = SoundFloor()
        for _ in 0..<50 { _ = fan.hears(0.01, after: 0.02) }
        XCTAssertTrue(fan.hears(0.2, after: 0.02))
        for _ in 0..<1500 { _ = fan.hears(0.2, after: 0.02) }
        XCTAssertFalse(fan.hears(0.2, after: 0.02))
        XCTAssertTrue(fan.hears(0.8, after: 0.02))
    }
}
