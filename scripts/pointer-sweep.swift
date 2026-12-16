import AppKit
import ApplicationServices

// Drives the real pointer over the running app: a slow sweep across the display,
// repeated passes over the mark, a hover, a click and a drag of the mark.
// Exits 0 when the app is still running at the end, 1 when it died.

setvbuf(stdout, nil, _IOLBF, 0)

let arguments = CommandLine.arguments
guard arguments.count >= 2, let pid = pid_t(arguments[1]) else {
    print("usage: pointer-sweep <pid> [screenshot-directory]")
    exit(2)
}
let shots = arguments.count >= 3 ? arguments[2] : nil
let mode = arguments.count >= 4 ? arguments[3] : "idle"

guard let screen = NSScreen.main else {
    print("sweep: no display attached")
    exit(3)
}

func alive() -> Bool { kill(pid, 0) == 0 }

func pointer() -> CGPoint { CGEvent(source: nil)?.location ?? .zero }

func post(_ type: CGEventType, _ point: CGPoint) {
    guard let event = CGEvent(mouseEventSource: nil, mouseType: type, mouseCursorPosition: point, mouseButton: .left) else {
        return
    }
    if type == .leftMouseDown || type == .leftMouseUp {
        event.setIntegerValueField(.mouseEventClickState, value: 1)
    }
    event.post(tap: .cghidEventTap)
}

func move(to point: CGPoint, type: CGEventType = .mouseMoved) {
    CGWarpMouseCursorPosition(point)
    post(type, point)
    usleep(8_000)
}

func glide(from start: CGPoint, to end: CGPoint, steps: Int = 40, type: CGEventType = .mouseMoved) {
    for step in 1...max(1, steps) {
        let t = CGFloat(step) / CGFloat(max(1, steps))
        move(to: CGPoint(x: start.x + (end.x - start.x) * t, y: start.y + (end.y - start.y) * t), type: type)
    }
}

func capture(_ name: String) {
    guard let shots else { return }
    let task = Process()
    task.executableURL = URL(fileURLWithPath: "/usr/sbin/screencapture")
    task.arguments = ["-x", "\(shots)/\(name).png"]
    try? task.run()
    task.waitUntilExit()
}

func check(_ stage: String) {
    guard alive() else {
        print("sweep: the app died during: \(stage)")
        exit(1)
    }
    print("sweep: alive after \(stage)")
}

// The app's command panels float at the pop-up menu level; Quartz bounds, top left origin.
func panels() -> [CGRect] {
    let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly], kCGNullWindowID) as? [[String: Any]] ?? []
    return list.compactMap { entry in
        guard entry[kCGWindowOwnerPID as String] as? pid_t == pid,
              entry[kCGWindowLayer as String] as? Int == Int(CGWindowLevelForKey(.popUpMenuWindow)),
              let dict = entry[kCGWindowBounds as String] as? NSDictionary,
              let bounds = CGRect(dictionaryRepresentation: dict) else { return nil }
        return bounds
    }.sorted { $0.minX < $1.minX }
}

func markCenters() -> [CGPoint] {
    panels().map { CGPoint(x: $0.midX, y: $0.minY + 14 + 31) }
}

func distance(_ a: CGPoint, _ b: CGPoint) -> CGFloat {
    hypot(a.x - b.x, a.y - b.y)
}

func describePanels(_ stage: String) {
    let list = panels().map { "\(Int($0.minX)),\(Int($0.minY)) \(Int($0.width))x\(Int($0.height))" }
    print("sweep: panels after \(stage): \(list.joined(separator: " | "))")
}

// Quartz measures from the top left of the primary display.
let frame = screen.frame
let visible = screen.visibleFrame
let top = frame.maxY - visible.maxY
let mark = CGPoint(x: visible.midX - frame.minX, y: top + 2 + 14 + 31)
print("sweep: display \(Int(frame.width))x\(Int(frame.height)), menu bar \(Int(top)), mark at \(Int(mark.x)),\(Int(mark.y))")
print("sweep: accessibility trusted: \(AXIsProcessTrusted())")

let probe = CGPoint(x: 200, y: 300)
move(to: probe)
usleep(200_000)
let landed = pointer()
let moved = hypot(landed.x - probe.x, landed.y - probe.y) < 4
print("sweep: pointer follows posted events: \(moved) (at \(Int(landed.x)),\(Int(landed.y)))")
capture("1-start")
check("first move")

// Across the whole display, corner to corner and along every edge.
let inset: CGFloat = 3
let corners = [
    CGPoint(x: inset, y: inset), CGPoint(x: frame.width - inset, y: inset),
    CGPoint(x: frame.width - inset, y: frame.height - inset), CGPoint(x: inset, y: frame.height - inset)
]
for index in 0..<corners.count {
    glide(from: corners[index], to: corners[(index + 1) % corners.count], steps: 60)
}
glide(from: corners[0], to: corners[2], steps: 60)
glide(from: corners[1], to: corners[3], steps: 60)
check("display sweep")

// In and out of the mark from every side, fast and slow.
for pass in 0..<24 {
    let angle = CGFloat(pass) * .pi / 6
    let outside = CGPoint(x: mark.x + cos(angle) * 170, y: max(inset, mark.y + sin(angle) * 170))
    glide(from: outside, to: mark, steps: pass % 2 == 0 ? 6 : 30)
    usleep(pass % 3 == 0 ? 180_000 : 20_000)
    glide(from: mark, to: outside, steps: pass % 2 == 0 ? 30 : 6)
}
check("passes over the mark")

// Rest on the mark, then skim its edges where hover flips.
glide(from: pointer(), to: mark)
usleep(1_200_000)
capture("2-hover")
for _ in 0..<40 {
    for offset in [-58, -52, -33, -29, 0, 29, 33, 52, 58] as [CGFloat] {
        move(to: CGPoint(x: mark.x + offset, y: mark.y))
    }
}
usleep(600_000)
check("hover on the mark")

// Along the column under the mark, where the status and reply appear.
glide(from: mark, to: CGPoint(x: mark.x, y: mark.y + 320), steps: 80)
glide(from: CGPoint(x: mark.x - 240, y: mark.y + 90), to: CGPoint(x: mark.x + 240, y: mark.y + 90), steps: 80)
check("sweep under the mark")

// Open the command field, cross it, fold it again.
glide(from: pointer(), to: mark)
post(.leftMouseDown, mark)
usleep(60_000)
post(.leftMouseUp, mark)
usleep(900_000)
capture("3-open")
check("click on the mark")
glide(from: mark, to: CGPoint(x: mark.x - 190, y: mark.y + 60), steps: 30)
glide(from: pointer(), to: CGPoint(x: mark.x + 190, y: mark.y + 60), steps: 60)
glide(from: pointer(), to: mark, steps: 30)
check("sweep over the command field")
post(.leftMouseDown, mark)
usleep(60_000)
post(.leftMouseUp, mark)
usleep(900_000)
check("second click on the mark")

// Drag the mark around the display and drop it in each corner and back at the top.
var grip = mark
let stops = [
    CGPoint(x: frame.width / 2, y: frame.height / 2),
    CGPoint(x: 20, y: top + 30), CGPoint(x: frame.width - 20, y: top + 30),
    CGPoint(x: frame.width - 20, y: frame.height - 20), CGPoint(x: 20, y: frame.height - 20),
    CGPoint(x: frame.width / 2, y: top + 30)
]
for (index, stop) in stops.enumerated() {
    glide(from: pointer(), to: grip, steps: 20)
    usleep(150_000)
    post(.leftMouseDown, grip)
    usleep(80_000)
    glide(from: grip, to: stop, steps: 70, type: .leftMouseDragged)
    usleep(80_000)
    post(.leftMouseUp, stop)
    usleep(700_000)
    check("drag \(index + 1)")
    // The mark sits under the pointer unless the display edge held it back.
    let predicted = CGPoint(x: min(frame.width - 60, max(60, stop.x)),
                            y: min(frame.height - 60, max(top + 2 + 14 + 31, stop.y)))
    if let actual = markCenters().first {
        print("sweep: drag \(index + 1) dropped at \(Int(stop.x)),\(Int(stop.y)); mark at \(Int(actual.x)),\(Int(actual.y)), \(Int(hypot(actual.x - stop.x, actual.y - stop.y))) pt from the pointer")
        grip = actual
    } else {
        grip = predicted
    }
    glide(from: stop, to: CGPoint(x: frame.width / 2, y: frame.height / 2), steps: 20)
    glide(from: pointer(), to: grip, steps: 20)
    usleep(300_000)
}
capture("4-dragged")

if mode == "tasks" { runTasks() }

// Leave the pointer wandering for a while.
for step in 0..<300 {
    let t = CGFloat(step) / 12
    move(to: CGPoint(x: frame.width / 2 + cos(t) * frame.width * 0.4,
                     y: frame.height / 2 + sin(t * 1.3) * frame.height * 0.4))
}
usleep(1_500_000)
capture("5-end")
check("the whole sweep")
print("sweep: finished")

// MARK: - Work in progress while the pointer moves

func key(_ code: CGKeyCode, flags: CGEventFlags = []) {
    for down in [true, false] {
        guard let event = CGEvent(keyboardEventSource: nil, virtualKey: code, keyDown: down) else { continue }
        event.flags = flags
        event.post(tap: .cghidEventTap)
        usleep(12_000)
    }
}

func typeText(_ text: String) {
    for unit in text.utf16 {
        for down in [true, false] {
            guard let event = CGEvent(keyboardEventSource: nil, virtualKey: 0, keyDown: down) else { continue }
            var character = unit
            event.keyboardSetUnicodeString(stringLength: 1, unicodeString: &character)
            event.post(tap: .cghidEventTap)
            usleep(10_000)
        }
    }
}

func click(_ point: CGPoint) {
    glide(from: pointer(), to: point, steps: 16)
    post(.leftMouseDown, point)
    usleep(60_000)
    post(.leftMouseUp, point)
}

// Every command folds the field when it is sent, so a click on the mark opens it again.
// Escape on a folded, idle field hides the overlay; Option-Command-G brings it back open.
func openField() {
    guard let center = markCenters().first else {
        print("sweep: the overlay is hidden; showing it with the shortcut")
        key(5, flags: [.maskCommand, .maskAlternate])
        usleep(900_000)
        return
    }
    click(center)
    usleep(900_000)
}

func command(_ text: String) {
    openField()
    typeText(text)
    key(36)
    print("sweep: sent \"\(text)\"")
}

func wander(_ seconds: Double, around center: CGPoint? = nil, radius: CGFloat = 0) {
    let end = Date().addingTimeInterval(seconds)
    var step = 0.0
    while Date() < end {
        step += 1
        let t = CGFloat(step) / 9
        let point: CGPoint
        if let center {
            point = CGPoint(x: center.x + cos(t) * radius, y: max(inset, center.y + sin(t * 1.7) * radius * 0.6))
        } else {
            point = CGPoint(x: frame.width / 2 + cos(t) * frame.width * 0.45,
                            y: frame.height / 2 + sin(t * 1.3) * frame.height * 0.45)
        }
        move(to: CGPoint(x: min(frame.width - 2, max(2, point.x)), y: min(frame.height - 2, max(2, point.y))))
    }
}

func hoverMarks() {
    for center in markCenters() {
        glide(from: pointer(), to: center, steps: 12)
        usleep(400_000)
        for _ in 0..<15 {
            for offset in [-58, -52, -33, -29, 0, 29, 33, 52, 58] as [CGFloat] {
                move(to: CGPoint(x: center.x + offset, y: center.y))
            }
        }
    }
}

func dragMark(by offset: CGSize) {
    guard let grip = markCenters().first else { return }
    let drop = CGPoint(x: min(frame.width - 10, max(10, grip.x + offset.width)),
                       y: min(frame.height - 10, max(10, grip.y + offset.height)))
    glide(from: pointer(), to: grip, steps: 12)
    usleep(120_000)
    post(.leftMouseDown, grip)
    usleep(80_000)
    glide(from: grip, to: drop, steps: 50, type: .leftMouseDragged)
    post(.leftMouseUp, drop)
    usleep(400_000)
    if let landed = markCenters().first {
        print("sweep: dragged mark to \(Int(drop.x)),\(Int(drop.y)); it sits at \(Int(landed.x)),\(Int(landed.y))")
    }
}

func runTasks() {
    // An offline preview flies the worker pointer; move the real one and drag the mark meanwhile.
    command("/demo")
    usleep(1_000_000)
    wander(1.2)
    dragMark(by: CGSize(width: 220, height: 160))
    hoverMarks()
    dragMark(by: CGSize(width: -220, height: -160))
    wander(1.5)
    capture("t1-demo")
    check("pointer moves during the offline preview")
    describePanels("the offline preview")

    // A reply under the mark: hover it, skim its edges, rest on the dismiss corner.
    command("can you hear me")
    usleep(1_200_000)
    describePanels("a reply")
    if panels().isEmpty { print("sweep: no panel on screen after the reply") }
    let reply = markCenters().first ?? mark
    for row in stride(from: CGFloat(40), through: 220, by: 12) {
        glide(from: CGPoint(x: reply.x - 260, y: reply.y + row), to: CGPoint(x: reply.x + 260, y: reply.y + row), steps: 30)
    }
    wander(2, around: CGPoint(x: reply.x, y: reply.y + 90), radius: 200)
    capture("t2-reply")
    check("hovering a reply")

    // Two assistants at once. A finished extra assistant closes by itself a few seconds later,
    // but never under the pointer: skim both marks and the second panel, rest on the second
    // one past the delay, then leave it.
    let before = markCenters().first ?? mark
    command("in parallel can you hear me")
    usleep(1_500_000)
    describePanels("a second assistant")
    hoverMarks()
    let team = markCenters()
    if team.count > 1,
       let second = team.max(by: { distance($0, before) < distance($1, before) }),
       let first = team.min(by: { distance($0, before) < distance($1, before) }) {
        glide(from: pointer(), to: second, steps: 12)
        // Skim the whole second panel, its reply included, without leaving it.
        let near = { (rect: CGRect) in distance(CGPoint(x: rect.midX, y: rect.minY + 14 + 31), second) }
        if let panel = panels().min(by: { near($0) < near($1) }) {
            let radius = max(20, min(panel.width / 2, panel.height / 2 / 0.6) - 12)
            wander(3, around: CGPoint(x: panel.midX, y: panel.midY), radius: radius)
        }
        wander(10, around: CGPoint(x: second.x, y: second.y + 30), radius: 40)
        capture("t3-team")
        describePanels("ten seconds on the second assistant")
        check("two assistants")
        glide(from: pointer(), to: first, steps: 20)
        wander(6, around: CGPoint(x: first.x, y: first.y + 80), radius: 160)
        describePanels("leaving the second assistant")
    } else {
        print("sweep: no second assistant to rest on")
    }
    check("the second assistant closing by itself")

    // A native task that opens an app while the pointer moves.
    command("Open Calculator")
    wander(3)
    check("pointer moves while an app opens")
    command("where is the 7 button")
    wander(3)
    capture("t4-coaching")
    check("a coaching overlay")
    command("click 7")
    usleep(1_200_000)
    describePanels("a click that may need review")
    hoverMarks()
    if let center = markCenters().first {
        wander(2, around: CGPoint(x: center.x, y: center.y + 70), radius: 220)
    }
    capture("t5-review")
    check("a pending review")
    // The field folded when the command was sent, so the panel is no longer the key window.
    // A click on the review text under the mark makes it key without pressing anything.
    if let center = markCenters().first {
        click(CGPoint(x: center.x, y: center.y + 62))
        usleep(300_000)
    }
    key(53)  // Stops the task waiting for review.
    usleep(400_000)
    describePanels("stopping the review")

    // Listening without a microphone.
    openField()
    key(2, flags: .maskCommand)
    usleep(800_000)
    wander(2)
    hoverMarks()
    capture("t6-listening")
    check("listening switched on")
    openField()
    key(2, flags: .maskCommand)
    usleep(400_000)
    check("listening switched off")

    // A second preview, stopped while the pointer moves.
    command("/demo")
    usleep(1_400_000)
    wander(0.8)
    key(53)  // Stops the preview while the pointer moves.
    wander(1.5)
    describePanels("the task scenes")
    check("the task scenes")
}
