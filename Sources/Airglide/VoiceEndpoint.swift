import Foundation

/// Decides when a spoken sentence has ended. Every timing that ends an utterance lives here.
struct VoiceEndpoint {
    struct Timing: Equatable, Sendable {
        /// Quiet needed after the last transcript change and after the last sound.
        var pause: Duration = .milliseconds(800)
        /// A transcript unchanged for this long ends even while the room stays loud.
        var stall: Duration = .seconds(2)
        /// The longest single utterance.
        var ceiling: Duration = .seconds(30)
    }

    var timing = Timing()
    private var earlier = ""
    private var segment = ""
    private var startedAt: ContinuousClock.Instant?
    private var changedAt: ContinuousClock.Instant?
    private(set) var lastSound: ContinuousClock.Instant?

    init(timing: Timing = Timing()) {
        self.timing = timing
    }

    var isOpen: Bool { !segment.isEmpty }

    /// Everything heard so far in this utterance.
    var text: String { earlier.isEmpty ? segment : earlier + " " + segment }

    mutating func heardSound(at now: ContinuousClock.Instant) {
        lastSound = now
    }

    func heardSound(within window: Duration, of now: ContinuousClock.Instant) -> Bool {
        guard let lastSound else { return false }
        return now < lastSound + window
    }

    /// Takes the recognizer's newest hypothesis. Returns false when nothing changed.
    @discardableResult
    mutating func hear(_ words: String, at now: ContinuousClock.Instant) -> Bool {
        let words = words.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !words.isEmpty, words != segment else { return false }
        // A recognizer can start its transcript over after a pause. Keep what it dropped.
        if Self.startsOver(from: segment, to: words) { earlier = text }
        segment = words
        if startedAt == nil { startedAt = now }
        changedAt = now
        return true
    }

    /// The earliest moment the utterance may end, given what has been heard so far.
    var deadline: ContinuousClock.Instant? {
        guard let startedAt, let changedAt else { return nil }
        var due = changedAt + timing.pause
        if let lastSound {
            due = max(due, min(lastSound + timing.pause, changedAt + timing.stall))
        }
        return min(due, startedAt + timing.ceiling)
    }

    mutating func finish() -> String {
        let spoken = text
        cancel()
        return spoken
    }

    mutating func cancel() {
        earlier = ""
        segment = ""
        startedAt = nil
        changedAt = nil
    }

    /// A revision keeps its length or its opening word. A fresh start has neither.
    static func startsOver(from previous: String, to next: String) -> Bool {
        let before = previous.lowercased().split(whereSeparator: \.isWhitespace)
        let after = next.lowercased().split(whereSeparator: \.isWhitespace)
        guard before.count >= 3, let first = after.first, after.count * 2 <= before.count else { return false }
        return first != before[0]
    }
}

/// Judges sound against the room's own noise floor, so a quiet microphone still counts.
struct SoundFloor {
    /// Sound is this many times the floor, plus a margin.
    var ratio = 2.5
    var margin = 0.004
    /// Seconds for the floor to follow a louder room, and a quieter one.
    var rise = 30.0
    var fall = 0.15
    var startCeiling = 0.05
    private(set) var floor: Double?

    mutating func reset() {
        floor = nil
    }

    /// Takes one input level and the seconds since the previous one. Returns true for sound.
    mutating func hears(_ level: Double, after elapsed: Double) -> Bool {
        // A muted or gated input reports exact silence and says nothing about the room.
        guard level > 0 else { return false }
        guard let current = floor else {
            let first = min(level, startCeiling)
            floor = first
            return level > first * ratio + margin
        }
        let seconds = min(max(elapsed, 0), 0.5)
        let step = 1 - exp(-seconds / (level < current ? fall : rise))
        let next = current + (level - current) * step
        floor = next
        return level > next * ratio + margin
    }
}

extension Duration {
    var inSeconds: Double {
        Double(components.seconds) + Double(components.attoseconds) / 1e18
    }
}
