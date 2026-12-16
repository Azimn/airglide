import AppKit
import XCTest
@testable import Airglide

/// A clock the test moves by hand, behind extra assistants that close by themselves.
@MainActor
private final class HandClock {
    private(set) var now = ContinuousClock.now
    private var sleepers: [(id: UUID, due: ContinuousClock.Instant, wake: CheckedContinuation<Void, Error>)] = []
    private var cancelled: Set<UUID> = []

    func sleep(until due: ContinuousClock.Instant) async throws {
        guard due > now else { return }
        let id = UUID()
        try await withTaskCancellationHandler {
            try await withCheckedThrowingContinuation { (wake: CheckedContinuation<Void, Error>) in
                if self.cancelled.remove(id) != nil {
                    wake.resume(throwing: CancellationError())
                } else {
                    self.sleepers.append((id: id, due: due, wake: wake))
                }
            }
        } onCancel: {
            Task { @MainActor in self.cancel(id) }
        }
    }

    private func cancel(_ id: UUID) {
        if let index = sleepers.firstIndex(where: { $0.id == id }) {
            sleepers.remove(at: index).wake.resume(throwing: CancellationError())
        } else {
            cancelled.insert(id)
        }
    }

    /// Lets waiting work start, moves the clock on and wakes every wait that has come due.
    func advance(by duration: Duration) async {
        for _ in 0..<20 { await Task.yield() }
        now += duration
        let time = now
        let due = sleepers.filter { $0.due <= time }
        sleepers.removeAll { $0.due <= time }
        for sleeper in due { sleeper.wake.resume() }
        for _ in 0..<20 { await Task.yield() }
    }
}

@MainActor
final class ParallelAssistantsTests: XCTestCase {
    /// Exact calculations run locally without a model, so a queued request has a real task to run.
    private func makeSession() throws -> Session {
        let session = Session(desktop: Desktop(screen: try XCTUnwrap(NSScreen.main)))
        session.launchSettings = Settings(provider: .custom, endpoint: "invalid")
        return session
    }

    private func closingSession() throws -> (Session, HandClock) {
        let session = try makeSession()
        let clock = HandClock()
        session.closeClock = { clock.now }
        session.closeWait = { try await clock.sleep(until: $0) }
        return (session, clock)
    }

    private func waitUntil(_ seconds: Double = 3, _ done: () -> Bool) async throws {
        let deadline = ContinuousClock.now + .seconds(seconds)
        while !done() && ContinuousClock.now < deadline {
            try await Task.sleep(for: .milliseconds(10))
        }
    }

    /// A second assistant that shows the task history. It waits for its review, so it stays busy until approved.
    private func busyAssistant(_ session: Session) async throws -> Worker {
        session.submit("Can you hear me?")
        session.submit("Show my task history")
        try await waitUntil { session.pending != nil }
        XCTAssertNotNil(session.pending)
        let busy = try XCTUnwrap(session.selected)
        XCTAssertTrue(busy.running)
        XCTAssertEqual(session.workers.count, 2)
        return busy
    }

    // MARK: Requests while an assistant is busy

    func testPlainRequestWhileBusyWaitsOnTheSameAssistant() async throws {
        let session = try makeSession()
        defer { session.stop() }
        let busy = try await busyAssistant(session)
        session.submit("84*36")
        XCTAssertEqual(session.workers.count, 2, "A request without a parallel cue opens no assistant.")
        XCTAssertEqual(busy.queue.map(\.input), ["84*36"])
        XCTAssertEqual(busy.queueCaption, "Next: 84*36")
        XCTAssertEqual(busy.title, "task history")

        session.approve()
        try await waitUntil { busy.result?.text == "84*36 = 3024" }
        XCTAssertEqual(busy.result?.text, "84*36 = 3024")
        XCTAssertTrue(busy.queue.isEmpty)
        XCTAssertEqual(busy.history.map(\.prompt), ["task history", "84*36"])
        XCTAssertEqual(session.workers.count, 2)
    }

    func testFullQueueRefusesAnotherRequest() async throws {
        let session = try makeSession()
        defer { session.stop() }
        let busy = try await busyAssistant(session)
        for request in ["1+1", "2+2", "3+3"] { session.submit(request) }
        XCTAssertEqual(busy.queue.map(\.input), ["1+1", "2+2", "3+3"])
        XCTAssertEqual(busy.queueCaption, "Next: 1+1 · 3 waiting")
        XCTAssertEqual(session.status, "")

        session.submit("4+4")
        XCTAssertEqual(busy.queue.map(\.input), ["1+1", "2+2", "3+3"])
        XCTAssertEqual(session.status, "Already 3 requests waiting. Wait or say stop.")
        XCTAssertEqual(session.workers.count, 2)

        // The waiting requests run in order once the task in hand ends.
        session.approve()
        try await waitUntil { busy.history.count == 4 && !busy.running }
        XCTAssertEqual(busy.history.map(\.prompt), ["task history", "1+1", "2+2", "3+3"])
        XCTAssertEqual(busy.result?.text, "3+3 = 6")
    }

    func testStopClearsTheQueue() async throws {
        let session = try makeSession()
        defer { session.stop() }
        let busy = try await busyAssistant(session)
        let review = busy.task
        session.submit("1+1")
        session.submit("2+2")
        XCTAssertEqual(busy.queue.count, 2)

        session.submit("Stop the task")
        await review?.value
        try await Task.sleep(for: .milliseconds(100))
        XCTAssertTrue(busy.queue.isEmpty)
        XCTAssertFalse(busy.running)
        XCTAssertEqual(busy.status, .cancelled)
        XCTAssertNil(busy.result, "Nothing that waited runs after a stop.")
        XCTAssertEqual(busy.history.map(\.prompt), ["task history"])

        // Stop All clears every queue.
        session.submit("Show my task history")
        try await waitUntil { session.pending != nil }
        let again = try XCTUnwrap(session.pendingWorker)
        session.submit("1+1")
        XCTAssertEqual(again.queue.count, 1)
        session.stop()
        XCTAssertTrue(again.queue.isEmpty)
        XCTAssertTrue(session.workers.isEmpty)
    }

    func testCorrectionStillCancelsAndReplaces() async throws {
        let session = try makeSession()
        defer { session.stop() }
        let busy = try await busyAssistant(session)
        let review = busy.task
        session.submit("1+1")

        session.submit("Actually, can you hear me?", spoken: true)
        await review?.value
        XCTAssertTrue(session.selected === busy)
        XCTAssertNil(session.pending)
        XCTAssertEqual(busy.history.first?.status, .cancelled)
        XCTAssertEqual(session.workers.count, 2)

        // The correction took the place of the task in hand; what waited behind it runs next.
        try await waitUntil { busy.result?.text == "1+1 = 2" }
        XCTAssertEqual(busy.history.map(\.prompt), ["task history", "can you hear me?", "1+1"])
    }

    func testCorrectionThatStartsNothingStillRunsWhatWaits() async throws {
        let (session, clock) = try closingSession()
        defer { session.stop() }
        let busy = try await busyAssistant(session)
        let review = busy.task
        session.submit("1+1")
        XCTAssertEqual(busy.queue.count, 1)

        // "Actually" alone stops the task and starts nothing, so what waited runs now.
        session.submit("Actually")
        await review?.value
        try await waitUntil { busy.result?.text == "1+1 = 2" }
        XCTAssertEqual(busy.result?.text, "1+1 = 2")
        XCTAssertTrue(busy.queue.isEmpty)
        XCTAssertEqual(busy.history.map(\.prompt), ["task history", "1+1"])

        // Then the extra assistant closes by itself as usual.
        await clock.advance(by: .seconds(8))
        try await waitUntil { session.workers.count == 1 }
        XCTAssertEqual(session.workers.count, 1)
        XCTAssertFalse(session.workers.contains { $0 === busy })

        // With nothing waiting, an extra assistant stopped that way closes after the delay of a stopped task.
        let again = try await busyAssistant(session)
        session.submit("Actually")
        XCTAssertFalse(again.running)
        XCTAssertEqual(again.status, .cancelled)
        await clock.advance(by: .seconds(11))
        XCTAssertEqual(session.workers.count, 2)
        await clock.advance(by: .seconds(1))
        try await waitUntil { session.workers.count == 1 }
        XCTAssertEqual(session.workers.count, 1)
        XCTAssertFalse(session.workers.contains { $0 === again })
    }

    func testQueuedRequestKeepsTheReplyBeforeItOnScreen() async throws {
        let session = try makeSession()
        defer { session.stop() }
        let busy = try await busyAssistant(session)
        busy.fly(Action(action: .point, x: 0.5, y: 0.5, message: "Here"), in: CGSize(width: 400, height: 300))
        let recording = "record a 3-second video of the animation"
        session.submit(recording)
        session.submit(recording)
        XCTAssertEqual(busy.queue.count, 2)

        // The task history stays on screen, with the pointer, while the first recording waits for its review.
        session.approve()
        try await waitUntil { busy.title == recording && session.pending != nil }
        XCTAssertTrue(busy.running)
        XCTAssertTrue(session.pendingWorker === busy)
        XCTAssertTrue(busy.result?.text.contains("HISTORY") == true, "The reply before stays until the next task has its own.")
        XCTAssertTrue(busy.localOnlyReply, "A private reply kept on screen never becomes the next request's context.")
        XCTAssertNotNil(busy.flight)
        XCTAssertEqual(busy.queue.count, 1)

        // A correction runs at once; the second recording then starts with that answer still on screen.
        session.submit("Actually, 84*36")
        try await waitUntil { busy.result?.text == "84*36 = 3024" && session.pending != nil }
        XCTAssertTrue(busy.running)
        XCTAssertEqual(busy.title, recording)
        XCTAssertEqual(busy.result?.text, "84*36 = 3024")
        XCTAssertFalse(busy.localOnlyReply)
        XCTAssertTrue(busy.queue.isEmpty)
        XCTAssertEqual(busy.history.map(\.prompt), ["task history", recording, "84*36", recording])
        session.denyReview()
    }

    func testHearingCheckWhileBusyAnswersAtOnce() async throws {
        let session = try makeSession()
        defer { session.stop() }
        let busy = try await busyAssistant(session)
        session.submit("Can you hear me?", spoken: true)
        XCTAssertEqual(session.status, "Yes, I can hear you")
        session.submit("Can you hear me?")
        XCTAssertEqual(session.status, "I can read your message")
        XCTAssertEqual(session.workers.count, 2)
        XCTAssertTrue(busy.queue.isEmpty)
        XCTAssertTrue(busy.running)
        XCTAssertNotNil(session.pending)
    }

    // MARK: Parallel requests and the task list

    func testExplicitParallelRequestsStopAtThreeAssistants() throws {
        let session = try makeSession()
        defer { session.stop() }
        session.submit("Can you hear me?")
        session.submit("Meanwhile, can you hear me?")
        session.submit("In parallel, can you hear me?")
        XCTAssertEqual(session.workers.count, 3)

        let held = session.workers
        for worker in held {
            worker.task = Task { _ = try? await Task.sleep(for: .seconds(30)) }
        }
        session.submit("Meanwhile, can you hear me?")
        XCTAssertEqual(session.workers.count, 3)
        XCTAssertEqual(session.status, "Three assistants are already working. Wait for one to finish or stop one.")

        // With no assistant free, the task list shows in the status instead of another panel.
        session.submit("List the current tasks")
        XCTAssertEqual(session.workers.count, 3)
        XCTAssertTrue(session.status.hasPrefix("CURRENT TASKS"))

        // At the limit, a finished extra assistant takes the next parallel request.
        // Like a new assistant, it keeps nothing of its earlier conversation: no diagram, no draft-only plan.
        let third = held[2]
        third.task?.cancel()
        third.task = nil
        _ = third.visual.startLiveDiagram(title: "Earlier talk")
        _ = try third.visual.ingestDiscussionTopic("Audio")
        third.plan.draftOnly = true
        session.submit("Meanwhile, can you hear me?")
        XCTAssertEqual(session.workers.count, 3)
        XCTAssertTrue(session.selected === third)
        XCTAssertEqual(third.history.count, 2)
        XCTAssertEqual(third.result?.text, "I can read your message")
        XCTAssertTrue(third.visual.diagram.nodes.isEmpty)
        XCTAssertFalse(third.visual.diagram.isDrawing)
        XCTAssertEqual(third.plan, PlanContext())
    }

    func testParallelRequestAtTheLimitSparesAnAssistantInUse() async throws {
        let session = try makeSession()
        defer { session.stop() }
        session.submit("Can you hear me?")
        session.submit("Meanwhile, can you hear me?")
        let older = try XCTUnwrap(session.selected)
        session.submit("In parallel, can you hear me?")
        let newer = try XCTUnwrap(session.selected)
        XCTAssertEqual(session.workers.count, 3)

        // The pointer rests on the older one, so the next parallel request takes the other finished one.
        session.hover(older, true)
        session.submit("Meanwhile, 7*6")
        XCTAssertTrue(session.selected === newer)
        await newer.task?.value
        XCTAssertEqual(newer.result?.text, "7*6 = 42")
        XCTAssertEqual(older.result?.text, "I can read your message")
        XCTAssertEqual(session.workers.count, 3)

        // With every finished one in use, the oldest still takes it.
        session.hover(newer, true)
        session.submit("In parallel, can you hear me?")
        XCTAssertTrue(session.selected === older)
        XCTAssertEqual(older.history.count, 2)
        XCTAssertEqual(session.workers.count, 3)
    }

    func testTaskListReusesOneReportAssistant() async throws {
        let session = try makeSession()
        defer { session.stop() }
        session.submit("Can you hear me?")
        session.submit("List the current tasks")
        XCTAssertEqual(session.workers.count, 2)
        let report = try XCTUnwrap(session.selected)
        XCTAssertEqual(report.title, "Tasks")
        let first = try XCTUnwrap(report.result)

        // Below the limit, where another assistant could still open, the list updates its own.
        session.submit("List the current tasks")
        XCTAssertEqual(session.workers.count, 2, "The task list updates its assistant instead of opening another.")
        XCTAssertTrue(session.selected === report)
        XCTAssertNotEqual(report.result?.reveal, first.reveal)
        XCTAssertTrue(report.localOnlyReply)

        // The task history shows in the same assistant after its review.
        session.submit("Show my task history")
        try await waitUntil { session.pending != nil }
        XCTAssertTrue(session.pendingWorker === report)
        XCTAssertEqual(session.workers.count, 2)
        session.approve()
        try await waitUntil { report.result?.text.contains("HISTORY") == true }
        XCTAssertTrue(report.result?.text.contains("HISTORY") == true)
        XCTAssertTrue(report.localOnlyReply)
        XCTAssertEqual(session.workers.count, 2)

        // After a stopped task the report counts as finished again, without the target of that task.
        session.submit("Show my task history")
        try await waitUntil { session.pending != nil }
        XCTAssertTrue(session.pendingWorker === report)
        XCTAssertEqual(session.workers.count, 2)
        session.denyReview()
        XCTAssertEqual(report.status, .cancelled)
        session.submit("List the current tasks")
        XCTAssertTrue(session.selected === report)
        XCTAssertEqual(report.title, "Tasks")
        XCTAssertEqual(report.status, .idle)
        XCTAssertNil(report.correctionTarget)
        XCTAssertEqual(session.workers.count, 2)
    }

    func testTaskListAtTheLimitUpdatesItsOwnAssistant() async throws {
        let session = try makeSession()
        defer { session.stop() }
        session.submit("Can you hear me?")
        session.submit("Meanwhile, can you hear me?")
        let older = try XCTUnwrap(session.selected)
        session.submit("List the current tasks")
        XCTAssertEqual(session.workers.count, 3)
        let report = try XCTUnwrap(session.selected)
        XCTAssertFalse(report === older)
        let first = try XCTUnwrap(report.result)

        // At the limit the older finished assistant would be the one to reuse,
        // but the list and the task history stay in the report assistant.
        session.submit("List the current tasks")
        XCTAssertEqual(session.workers.count, 3)
        XCTAssertTrue(session.selected === report)
        XCTAssertNotEqual(report.result?.reveal, first.reveal)
        session.submit("Show my task history")
        try await waitUntil { session.pending != nil }
        XCTAssertTrue(session.pendingWorker === report)
        XCTAssertEqual(session.workers.count, 3)
        XCTAssertEqual(older.result?.text, "I can read your message")
        XCTAssertEqual(older.history.count, 1)
        session.denyReview()
    }

    // MARK: Extra assistants close by themselves

    func testCloseDelayFollowsTheReply() {
        XCTAssertEqual(Session.closeDelay(characters: 0, failed: false), .seconds(8))
        XCTAssertEqual(Session.closeDelay(characters: 200, failed: false), .seconds(15))
        XCTAssertEqual(Session.closeDelay(characters: 2000, failed: false), .seconds(30))
        XCTAssertEqual(Session.closeDelay(characters: 0, failed: true), .seconds(12))
        XCTAssertEqual(Session.closeDelay(characters: 500, failed: true), .seconds(30))
    }

    func testFinishedExtraAssistantClosesAfterItsDelay() async throws {
        let (session, clock) = try closingSession()
        defer { session.stop() }
        session.submit("Can you hear me?")
        let primary = try XCTUnwrap(session.selected)
        session.submit("Meanwhile, 7*6")
        let extra = try XCTUnwrap(session.selected)
        XCTAssertFalse(extra === primary)
        await extra.task?.value
        XCTAssertEqual(extra.result?.text, "7*6 = 42")

        // A short reply keeps it the shortest time, 8 seconds.
        await clock.advance(by: .seconds(7))
        XCTAssertEqual(session.workers.count, 2)
        await clock.advance(by: .seconds(1))
        try await waitUntil { session.workers.count == 1 }
        XCTAssertEqual(session.workers.count, 1)
        XCTAssertTrue(session.workers.first === primary)

        // Closing archives its history, so the task history still lists it.
        session.submit("Show my task history")
        try await waitUntil { session.pending != nil }
        session.approve()
        try await waitUntil { session.reply?.text.contains("7*6") == true }
        XCTAssertTrue(session.reply?.text.contains("7*6") == true)
    }

    func testHoverKeepsAFinishedAssistantOpen() async throws {
        let (session, clock) = try closingSession()
        defer { session.stop() }
        session.submit("Can you hear me?")
        session.submit("Meanwhile, can you hear me?")
        let extra = try XCTUnwrap(session.selected)

        session.hover(extra, true)
        await clock.advance(by: .seconds(30))
        XCTAssertEqual(session.workers.count, 2, "It never closes under the pointer.")
        session.hover(extra, false)
        await clock.advance(by: .seconds(2))
        XCTAssertEqual(session.workers.count, 2, "It stays a few seconds after the pointer leaves.")
        await clock.advance(by: .seconds(1))
        try await waitUntil { session.workers.count == 1 }
        XCTAssertEqual(session.workers.count, 1)
    }

    func testHoverThatOutlivesThePointerStillLetsItClose() async throws {
        let (session, clock) = try closingSession()
        defer { session.stop() }
        session.submit("Can you hear me?")
        session.submit("Meanwhile, can you hear me?")
        let extra = try XCTUnwrap(session.selected)

        // The panel moved or hid under the pointer, so no hover end came.
        session.hover(extra, true)
        session.pointerOver = { _ in false }
        await clock.advance(by: .seconds(8))
        XCTAssertEqual(session.workers.count, 2, "It counts as just left, so it stays a few seconds more.")
        XCTAssertFalse(extra.hovered)
        await clock.advance(by: .seconds(3))
        try await waitUntil { session.workers.count == 1 }
        XCTAssertEqual(session.workers.count, 1)
    }

    func testPanelUnderARestingPointerStaysOpen() async throws {
        let (session, clock) = try closingSession()
        defer { session.stop() }
        session.submit("Can you hear me?")
        session.submit("Meanwhile, can you hear me?")
        let extra = try XCTUnwrap(session.selected)

        // The panel appeared under the pointer, so no hover start came.
        var resting = true
        session.pointerOver = { $0 === extra ? resting : false }
        await clock.advance(by: .seconds(30))
        XCTAssertEqual(session.workers.count, 2, "It never closes under the pointer.")
        resting = false
        await clock.advance(by: .seconds(3))
        XCTAssertEqual(session.workers.count, 2, "It stays a few seconds after the pointer leaves.")
        await clock.advance(by: .seconds(3))
        try await waitUntil { session.workers.count == 1 }
        XCTAssertEqual(session.workers.count, 1)
    }

    func testClickOnTheMarkKeepsAFinishedAssistantOpen() async throws {
        let (session, clock) = try closingSession()
        defer { session.stop() }
        session.submit("Can you hear me?")
        session.submit("Meanwhile, can you hear me?")
        let clicked = try XCTUnwrap(session.selected)
        session.submit("In parallel, can you hear me?")
        let other = try XCTUnwrap(session.selected)
        XCTAssertFalse(other === clicked)

        session.keepOpen(clicked)
        await clock.advance(by: .seconds(8))
        try await waitUntil { session.workers.count == 2 }
        XCTAssertFalse(session.workers.contains { $0 === other }, "Without a click it closes after its delay.")
        await clock.advance(by: .seconds(60))
        XCTAssertEqual(session.workers.count, 2)
        XCTAssertTrue(session.workers.contains { $0 === clicked })
    }

    func testOpenCommandFieldKeepsTheSelectedAssistantOpen() async throws {
        let (session, clock) = try closingSession()
        defer { session.stop() }
        session.submit("Can you hear me?")
        session.submit("Meanwhile, can you hear me?")
        let extra = try XCTUnwrap(session.selected)

        // The shortcut opens the field before anything is typed.
        session.expand()
        await clock.advance(by: .seconds(30))
        XCTAssertEqual(session.workers.count, 2)
        session.fold()
        await clock.advance(by: .seconds(3))
        try await waitUntil { session.workers.count == 1 }
        XCTAssertFalse(session.workers.contains { $0 === extra })
    }

    func testNewTaskAndReviewKeepAnAssistantOpen() async throws {
        let (session, clock) = try closingSession()
        defer { session.stop() }
        session.submit("Can you hear me?")
        session.submit("Meanwhile, can you hear me?")
        let extra = try XCTUnwrap(session.selected)

        // A new task that ends before the first deadline counts its delay from its own end.
        await clock.advance(by: .seconds(5))
        session.submit("Can you hear me?")
        XCTAssertEqual(extra.history.count, 2)
        await clock.advance(by: .seconds(4))
        XCTAssertEqual(session.workers.count, 2, "It outlives the deadline of the task before.")

        // A new task cancels the pending close, and its review keeps the assistant open.
        session.submit("record a 3-second video of the animation")
        try await waitUntil { session.pending != nil }
        XCTAssertTrue(session.pendingWorker === extra)
        await clock.advance(by: .seconds(60))
        XCTAssertEqual(session.workers.count, 2)

        // Once stopped, it stays at least 12 seconds.
        let recording = extra.task
        session.denyReview()
        await recording?.value
        await clock.advance(by: .seconds(11))
        XCTAssertEqual(session.workers.count, 2)
        await clock.advance(by: .seconds(1))
        try await waitUntil { session.workers.count == 1 }
        XCTAssertEqual(session.workers.count, 1)
        XCTAssertFalse(session.workers.contains { $0 === extra })
    }

    func testPrimaryAndLastAssistantNeverCloseByThemselves() async throws {
        let (session, clock) = try closingSession()
        defer { session.stop() }
        session.submit("Can you hear me?")
        let primary = try XCTUnwrap(session.selected)
        await clock.advance(by: .seconds(120))
        XCTAssertEqual(session.workers.count, 1)

        // The first assistant finishes a task while another is open, and stays.
        session.submit("Meanwhile, can you hear me?")
        let extra = try XCTUnwrap(session.selected)
        session.hover(extra, true)
        session.select(primary)
        session.submit("Can you hear me?")
        XCTAssertEqual(primary.history.count, 2)
        XCTAssertFalse(primary.running)
        await clock.advance(by: .seconds(60))
        XCTAssertEqual(session.workers.count, 2)
        XCTAssertTrue(session.workers.first === primary)

        // Closing the first with × makes the extra the first, and as the last one left it stays too.
        session.hover(extra, false)
        session.remove(primary)
        await clock.advance(by: .seconds(120))
        XCTAssertEqual(session.workers.count, 1)
        XCTAssertTrue(session.workers.first === extra)
    }

    // MARK: What the panel shows

    func testRunningAssistantShowsWhatWaits() throws {
        let presentation = StatusPresentation.resolve(
            workerTitle: "Open Calculator", workerProgress: "Working", workerRunning: true, workerError: nil,
            workerQueue: "Next: open Safari · 2 waiting", sessionStatus: "", selected: true, team: false,
            folded: true, pending: nil, listening: false, speaking: false, synthesizing: false, previewing: false
        )
        XCTAssertEqual(presentation.caption, "Working · Open Calculator")
        XCTAssertEqual(presentation.queue, "Next: open Safari · 2 waiting")

        // A status, such as the answer to a hearing check, takes the caption but keeps the line.
        let answered = StatusPresentation.resolve(
            workerTitle: "Open Calculator", workerProgress: "Working", workerRunning: true, workerError: nil,
            workerQueue: "Next: open Safari", sessionStatus: "Yes, I can hear you", selected: true, team: false,
            folded: true, pending: nil, listening: true, speaking: false, synthesizing: false, previewing: false
        )
        XCTAssertEqual(answered.caption, "Yes, I can hear you")
        XCTAssertEqual(answered.queue, "Next: open Safari")

        // A long task wraps to the two lines a folded caption shows, so what waits keeps a line of its own.
        let title = "Find the quarterly report in Finder and attach it to a new email to the whole team"
        let long = StatusPresentation.resolve(
            workerTitle: title, workerProgress: "Waiting for desktop", workerRunning: true, workerError: nil,
            workerQueue: "Next: open Safari", sessionStatus: "", selected: false, team: true,
            folded: true, pending: nil, listening: false, speaking: false, synthesizing: false, previewing: false
        )
        XCTAssertEqual(long.caption, "Waiting for desktop · " + title)
        XCTAssertEqual(long.queue, "Next: open Safari")
        XCTAssertTrue(long.showBadge)

        // Only a running assistant shows the line.
        let idle = StatusPresentation.resolve(
            workerTitle: "Open Calculator", workerProgress: "", workerRunning: false, workerError: nil,
            workerQueue: "Next: open Safari", sessionStatus: "", selected: true, team: false,
            folded: true, pending: nil, listening: false, speaking: false, synthesizing: false, previewing: false
        )
        XCTAssertNil(idle.queue)

        // The longest line still fits the widest badge, 340 points with its margin.
        let worker = Worker()
        for input in ["summarize the quarterly earnings report for the board", "1+1", "2+2"] {
            XCTAssertTrue(worker.enqueue(QueuedRequest(input: input, spoken: false)))
        }
        let line = try XCTUnwrap(worker.queueCaption)
        XCTAssertEqual(line, "Next: summarize the quarterly earning… · 3 waiting")
        let font = NSFont.systemFont(ofSize: StatusPresentation.queueFontSize, weight: .medium)
        XCTAssertLessThan((line as NSString).size(withAttributes: [.font: font]).width + 5, 340)
        XCTAssertEqual(QueuedRequest(input: "open safari and search for the weather in paris", spoken: false).preview,
                       "open safari and search for the…")
        XCTAssertEqual(QueuedRequest(input: "84*36", spoken: true).preview, "84*36")
    }
}
