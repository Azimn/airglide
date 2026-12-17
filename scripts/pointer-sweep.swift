import AppKit
import ApplicationServices

// Drives the real pointer over the running app: a slow sweep across the display,
// repeated passes over the mark, a hover, a click and a drag of the mark.
// Exits 0 when the app is still running at the end, 1 when it died.
// Modes: idle, tasks, setup (the first-run window's checks, then the idle sweep)
// and setup-only (the first-run window's checks alone).

setvbuf(stdout, nil, _IOLBF, 0)

let arguments = CommandLine.arguments
guard arguments.count >= 2, let pid = pid_t(arguments[1]) else {
    print("usage: pointer-sweep <pid> [screenshot-directory] [idle|tasks|setup|setup-only]")
    exit(2)
}
let shots = arguments.count >= 3 ? arguments[2] : nil
let mode = arguments.count >= 4 ? arguments[3] : "idle"
/// Problems that fail the sweep once every other check has run.
var failures: [String] = []
let application = AXUIElementCreateApplication(pid)
_ = AXUIElementSetMessagingTimeout(application, 3)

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

if mode == "setup" || mode == "setup-only" {
    checkSetupWindow()
    if mode == "setup-only" {
        check("the first-run window")
        finish()
    }
}

if mode == "open-again" {
    runOpenAgain()
    check("the requests that open apps again")
    finish()
}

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
finish()

func finish() -> Never {
    for failure in failures {
        print("sweep: failed: \(failure)")
    }
    print(failures.isEmpty ? "sweep: finished" : "sweep: finished with \(failures.count) failed check(s)")
    exit(failures.isEmpty ? 0 : 1)
}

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

// MARK: - The first-run window

func fail(_ message: String) {
    print("sweep: FAILED: \(message)")
    failures.append(message)
}

/// A window on screen as the window server lists it, front to back; Quartz bounds, top left origin.
struct ListedWindow {
    let id: Int
    let pid: pid_t
    let owner: String
    let name: String
    let layer: Int
    let alpha: Double
    let bounds: CGRect

    var text: String {
        "#\(id) \(owner) (pid \(pid)) \"\(name)\" layer \(layer) alpha \(alpha) at \(describe(bounds))"
    }
}

func listedWindows() -> [ListedWindow] {
    let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly], kCGNullWindowID) as? [[String: Any]] ?? []
    return list.compactMap { entry in
        guard let dict = entry[kCGWindowBounds as String] as? NSDictionary,
              let bounds = CGRect(dictionaryRepresentation: dict) else { return nil }
        return ListedWindow(id: entry[kCGWindowNumber as String] as? Int ?? 0,
                            pid: entry[kCGWindowOwnerPID as String] as? pid_t ?? 0,
                            owner: entry[kCGWindowOwnerName as String] as? String ?? "?",
                            name: entry[kCGWindowName as String] as? String ?? "",
                            layer: entry[kCGWindowLayer as String] as? Int ?? 0,
                            alpha: entry[kCGWindowAlpha as String] as? Double ?? 1,
                            bounds: bounds)
    }
}

func describe(_ rect: CGRect) -> String {
    "\(Int(rect.minX.rounded())),\(Int(rect.minY.rounded())) \(Int(rect.width.rounded()))x\(Int(rect.height.rounded()))"
}

/// The app's largest normal window: the first-run window when setup has not been finished.
func setupWindow() -> ListedWindow? {
    listedWindows().filter { $0.pid == pid && $0.layer == 0 && $0.bounds.width > 100 }
        .max { $0.bounds.width * $0.bounds.height < $1.bounds.width * $1.bounds.height }
}

/// The first-run window's frame and its display's visible area as the app last reported them (Cocoa coordinates).
/// The app reads the visible area when it changes, as when the Dock resizes for an app that opened; the sweep's
/// own copy is read once when it starts.
func reportedFrames() -> (frame: CGRect, visible: CGRect)? {
    guard let shots else { return nil }
    let text = ["app-errors.log", "app.log"].compactMap { try? String(contentsOfFile: "\(shots)/\($0)", encoding: .utf8) }
        .joined(separator: "\n")
    let pattern = #"window "Airglide Permissions".*frame (-?\d+),(-?\d+) (\d+)x(\d+), visible area (-?\d+),(-?\d+) (\d+)x(\d+)"#
    guard let regex = try? NSRegularExpression(pattern: pattern) else { return nil }
    var last: (CGRect, CGRect)?
    for line in text.split(separator: "\n") {
        let line = String(line)
        guard let match = regex.firstMatch(in: line, range: NSRange(line.startIndex..., in: line)), match.numberOfRanges == 9 else { continue }
        let numbers = (1...8).compactMap { Range(match.range(at: $0), in: line).flatMap { Double(line[$0]) } }
        guard numbers.count == 8 else { continue }
        last = (CGRect(x: numbers[0], y: numbers[1], width: numbers[2], height: numbers[3]),
                CGRect(x: numbers[4], y: numbers[5], width: numbers[6], height: numbers[7]))
    }
    return last
}

/// Whether the first-run window lies inside the visible area: by the app's latest report when there is one,
/// otherwise by the window server's bounds against the sweep's own copy of the visible area.
func windowInside(_ listed: ListedWindow) -> Bool {
    if let reported = reportedFrames() {
        print("sweep: the app reports the window at \(describe(reported.frame)) in a visible area of \(describe(reported.visible)) (Cocoa)")
        return reported.visible.insetBy(dx: -0.5, dy: -0.5).contains(reported.frame)
    }
    return visibleQuartz.insetBy(dx: -0.5, dy: -0.5).contains(listed.bounds)
}

/// The display's visible area (without menu bar and Dock) in Quartz coordinates.
var visibleQuartz: CGRect {
    CGRect(x: visible.minX - frame.minX, y: frame.maxY - visible.maxY, width: visible.width, height: visible.height)
}

func axValue(_ element: AXUIElement, _ attribute: String) -> CFTypeRef? {
    var value: CFTypeRef?
    return AXUIElementCopyAttributeValue(element, attribute as CFString, &value) == .success ? value : nil
}

func axElement(_ value: CFTypeRef?) -> AXUIElement? {
    guard let value, CFGetTypeID(value) == AXUIElementGetTypeID() else { return nil }
    return (value as! AXUIElement)
}

func axString(_ element: AXUIElement, _ attribute: String) -> String? {
    axValue(element, attribute) as? String
}

func axBool(_ element: AXUIElement, _ attribute: String) -> String {
    guard let value = axValue(element, attribute) else { return "unknown" }
    return (value as? Bool).map { $0 ? "true" : "false" } ?? "unknown"
}

func axFrame(_ element: AXUIElement) -> CGRect? {
    guard let position = axValue(element, kAXPositionAttribute), let size = axValue(element, kAXSizeAttribute),
          CFGetTypeID(position) == AXValueGetTypeID(), CFGetTypeID(size) == AXValueGetTypeID() else { return nil }
    var point = CGPoint.zero
    var extent = CGSize.zero
    _ = AXValueGetValue(position as! AXValue, .cgPoint, &point)
    _ = AXValueGetValue(size as! AXValue, .cgSize, &extent)
    return CGRect(origin: point, size: extent)
}

func axChildren(_ element: AXUIElement) -> [AXUIElement] {
    (axValue(element, kAXChildrenAttribute) as? [AXUIElement]) ?? []
}

/// Everything an element says about itself in words.
func axText(_ element: AXUIElement) -> String {
    [kAXTitleAttribute, kAXDescriptionAttribute, kAXValueAttribute].compactMap { axString(element, $0) }
        .joined(separator: " ")
}

/// The first element under `root`, breadth first, that matches; its ancestors come with it, nearest last.
func axFind(_ root: AXUIElement, _ match: (AXUIElement) -> Bool) -> (element: AXUIElement, ancestors: [AXUIElement])? {
    var queue: [(AXUIElement, [AXUIElement])] = [(root, [])]
    var index = 0
    while index < queue.count && index < 4000 {
        let (element, ancestors) = queue[index]
        index += 1
        if match(element) { return (element, ancestors) }
        for child in axChildren(element) { queue.append((child, ancestors + [element])) }
    }
    return nil
}

func axSetupWindow(_ listed: ListedWindow) -> AXUIElement? {
    let windows = (axValue(application, kAXWindowsAttribute) as? [AXUIElement]) ?? []
    return windows.first { window in
        guard let frame = axFrame(window) else { return false }
        return abs(frame.minX - listed.bounds.minX) < 2 && abs(frame.minY - listed.bounds.minY) < 2
    } ?? windows.first
}

/// Whether the app is in front and the first-run window has the keyboard, as its traffic lights show it.
func isKey(_ window: AXUIElement?) -> Bool {
    guard let window, axBool(application, kAXFrontmostAttribute) == "true",
          let focused = axElement(axValue(application, kAXFocusedWindowAttribute)) else { return false }
    return CFEqual(focused, window)
}

func reportKeyState(_ stage: String, _ window: AXUIElement?) {
    RunLoop.current.run(until: Date(timeIntervalSinceNow: 0.05))
    let running = NSRunningApplication(processIdentifier: pid)
    let front = NSWorkspace.shared.frontmostApplication
    let started = Date()
    let windows = (axValue(application, kAXWindowsAttribute) as? [AXUIElement])?.count
    let latency = Int(Date().timeIntervalSince(started) * 1000)
    let focused = axElement(axValue(application, kAXFocusedWindowAttribute)).flatMap { axString($0, kAXTitleAttribute) }
    let main = axElement(axValue(application, kAXMainWindowAttribute)).flatMap { axString($0, kAXTitleAttribute) }
    let frontName = front?.localizedName ?? "?"
    let frontPid = front?.processIdentifier ?? 0
    let windowMain = window.map { axBool($0, kAXMainAttribute) } ?? "unknown"
    let windowFocused = window.map { axBool($0, kAXFocusedAttribute) } ?? "unknown"
    let count = windows.map { String($0) } ?? "no"
    let parts: [String] = [
        "sweep: first-run window \(stage): app frontmost (AX) \(axBool(application, kAXFrontmostAttribute))",
        "app active (Workspace) \(running?.isActive ?? false)",
        "front app \(frontName) (pid \(frontPid))",
        "focused window \"\(focused ?? "none")\"",
        "main window \"\(main ?? "none")\"",
        "window main \(windowMain)",
        "window focused \(windowFocused)",
        "the app answered AX in \(latency) ms with \(count) window(s)"
    ]
    print(parts.joined(separator: ", "))
}

/// What the window server and the accessibility hit test put under a point.
func reportHits(_ point: CGPoint) {
    let stack = listedWindows().filter { $0.bounds.contains(point) }
    print("sweep: windows under \(Int(point.x)),\(Int(point.y)), front first: "
          + (stack.prefix(4).map(\.text).joined(separator: " | ")))
    var hit: AXUIElement?
    let result = AXUIElementCopyElementAtPosition(AXUIElementCreateSystemWide(), Float(point.x), Float(point.y), &hit)
    if let hit {
        var owner: pid_t = 0
        _ = AXUIElementGetPid(hit, &owner)
        print("sweep: accessibility hit at \(Int(point.x)),\(Int(point.y)): pid \(owner)\(owner == pid ? " (the app)" : ""), "
              + "role \(axString(hit, kAXRoleAttribute) ?? "?"), \"\(axText(hit).prefix(80))\"")
    } else {
        print("sweep: accessibility hit at \(Int(point.x)),\(Int(point.y)): none (error \(result.rawValue))")
    }
}

func captureWindow(_ id: Int, _ name: String) -> Data? {
    guard let shots else { return nil }
    let path = "\(shots)/\(name).png"
    let task = Process()
    task.executableURL = URL(fileURLWithPath: "/usr/sbin/screencapture")
    task.arguments = ["-x", "-o", "-l\(id)", path]
    try? task.run()
    task.waitUntilExit()
    return FileManager.default.contents(atPath: path)
}

/// The walkthrough's lines are on screen only while it is open.
func walkthroughOpen(_ window: AXUIElement) -> Bool {
    axFind(window) { axText($0).contains("⌥⌘G") } != nil
}

func walkthroughControl(_ window: AXUIElement) -> (element: AXUIElement, ancestors: [AXUIElement])? {
    axFind(window) { axText($0).contains("Quick walkthrough") }
}

/// Where to click the walkthrough control: the middle of the element the accessibility tree gives for it.
/// Its left part can lie in the window's padding, outside what is drawn.
func walkthroughPoint(_ control: (element: AXUIElement, ancestors: [AXUIElement])) -> CGPoint? {
    guard let box = axFrame(control.element), box.width > 0, box.height > 0 else { return nil }
    return CGPoint(x: box.midX, y: box.midY)
}

/// The part of the window where the control can be seen: inside its scroll area if it sits in one, and on the display.
func shownArea(_ ancestors: [AXUIElement], window: ListedWindow) -> CGRect {
    var area = window.bounds.intersection(CGRect(origin: .zero, size: frame.size))
    if let scroll = ancestors.last(where: { axString($0, kAXRoleAttribute) == kAXScrollAreaRole }),
       let box = axFrame(scroll) {
        area = area.intersection(box)
    }
    return area
}

func scroll(at point: CGPoint, lines: Int32) {
    move(to: point)
    for _ in 0..<6 {
        guard let event = CGEvent(scrollWheelEvent2Source: nil, units: .line, wheelCount: 1,
                                  wheel1: lines, wheel2: 0, wheel3: 0) else { return }
        event.location = point
        event.post(tap: .cghidEventTap)
        usleep(40_000)
    }
    usleep(400_000)
}

/// The first-run window: where it opened, whether it has the keyboard, what is under its controls,
/// and whether one posted click on the walkthrough opens it.
func checkSetupWindow() {
    var listed = setupWindow()
    for _ in 0..<20 where listed == nil {
        usleep(250_000)
        listed = setupWindow()
    }
    capture("setup-1-opened")
    guard let window = listed else {
        fail("the first-run window did not open")
        return
    }
    print("sweep: first-run window \(window.text)")
    print("sweep: visible area \(describe(visibleQuartz)) (Quartz), \(describe(visible)) (Cocoa); display \(describe(frame))")
    let inside = windowInside(window)
    print("sweep: first-run window inside the visible area: \(inside)")
    if !inside { fail("the first-run window at \(describe(window.bounds)) is not inside the visible area \(describe(visibleQuartz))") }
    _ = captureWindow(window.id, "setup-1-window")

    guard AXIsProcessTrusted() else {
        fail("the sweep is not trusted for accessibility, so it can't find the first-run window's controls")
        return
    }
    let element = axSetupWindow(window)
    var key = isKey(element)
    for _ in 0..<8 where !key {
        usleep(250_000)
        key = isKey(element)
    }
    reportKeyState("when it opened", element)
    if !key && mode == "setup-only" {
        fail("the first-run window is not the key window of the front app after it opened")
    } else if !key {
        // macOS may take the keyboard back from an app started straight from a shell, which a person never does.
        print("sweep: the first-run window is not key; the app was started from the shell, not through Launch Services")
    }
    guard let element else {
        fail("the first-run window is not in the accessibility tree")
        return
    }
    var buttons: [String] = []
    _ = axFind(element) { node in
        if axString(node, kAXRoleAttribute) == kAXButtonRole {
            buttons.append("\"\(axText(node).prefix(40))\" at \(axFrame(node).map(describe) ?? "?")")
        }
        return false
    }
    print("sweep: buttons in the first-run window: \(buttons.prefix(16).joined(separator: ", "))")

    var found = walkthroughControl(element)
    if found == nil, let area = axFind(element, { axString($0, kAXRoleAttribute) == kAXScrollAreaRole })?.element,
       let box = axFrame(area) {
        print("sweep: the walkthrough control is not in the accessibility tree; scrolling the window's scroll area")
        for lines in [Int32(-10), 10] where found == nil {
            scroll(at: CGPoint(x: box.midX, y: box.midY), lines: lines)
            found = walkthroughControl(element)
        }
    }
    guard var control = found else {
        fail("the walkthrough control is not in the first-run window's accessibility tree")
        return
    }
    let role = axString(control.element, kAXRoleAttribute) ?? "?"
    let place = axFrame(control.element).map(describe) ?? "?"
    let inScroll = control.ancestors.contains { axString($0, kAXRoleAttribute) == kAXScrollAreaRole }
    print("sweep: walkthrough control: role \(role), at \(place), in a scroll area: \(inScroll)")
    if walkthroughOpen(element) { fail("the walkthrough was open before the click") }

    // Bring the control into view first if it sits below the fold of a scroll area. Scrolling is not a click.
    for lines in [Int32(-10), 10] {
        guard let point = walkthroughPoint(control),
              !shownArea(control.ancestors, window: window).insetBy(dx: 2, dy: 2).contains(point) else { break }
        print("sweep: the walkthrough control at \(Int(point.x)),\(Int(point.y)) is out of view; scrolling \(lines < 0 ? "down" : "up")")
        let over = shownArea(control.ancestors, window: window)
        scroll(at: CGPoint(x: over.midX, y: over.midY), lines: lines)
        if let again = walkthroughControl(element) { control = again }
    }
    guard let point = walkthroughPoint(control),
          shownArea(control.ancestors, window: window).insetBy(dx: 1, dy: 1).contains(point) else {
        fail("the walkthrough control can't be brought into view")
        return
    }
    // As on a Mac where another app is in front: the click below is the one that brings the window forward.
    if !bringAnotherAppForward(element) {
        fail("another app could not be put in front before the first click on the walkthrough")
    }
    reportHits(point)
    let before = captureWindow(window.id, "setup-2-window-before-click")
    glide(from: pointer(), to: point, steps: 16)
    usleep(150_000)
    post(.leftMouseDown, point)
    usleep(60_000)
    post(.leftMouseUp, point)
    print("sweep: one click on the walkthrough control at \(Int(point.x)),\(Int(point.y))")
    usleep(1_000_000)
    move(to: CGPoint(x: point.x, y: max(2, point.y - 40)))
    usleep(300_000)
    capture("setup-3-after-one-click")
    let after = setupWindow()
    let changed = after.flatMap { captureWindow($0.id, "setup-3-window") } != before
    let opened = walkthroughOpen(element)
    let now = after.map { describe($0.bounds) } ?? "gone"
    print("sweep: after one click: walkthrough open \(opened), window image changed \(changed), window \(now) (was \(describe(window.bounds)))")
    reportKeyState("after one click", element)
    if let after, !windowInside(after) {
        fail("after the click the first-run window at \(describe(after.bounds)) is not inside the visible area")
    }
    if !opened {
        fail("one click on the walkthrough control did not open it")
        // A second click tells a first click that only brought the window forward from clicks that never arrive.
        post(.leftMouseDown, point)
        usleep(60_000)
        post(.leftMouseUp, point)
        usleep(1_000_000)
        capture("setup-3b-after-a-second-click")
        print("sweep: after a second click: walkthrough open \(walkthroughOpen(element))")
        reportKeyState("after a second click", element)
    }
    checkSwitchIgnoresActivatingClick(element, window: window)
    if mode == "setup-only" { checkButtonClick(element) }
}

/// Puts another app in front, as when the person switches to it: Calculator, opened through Launch Services with
/// its window minimised so nothing covers the first-run window. A click on the wallpaper would not do: macOS can
/// move every window aside to show the desktop. Waits until the first-run window has lost the keyboard, then
/// watches that Airglide leaves the front to the other app for 2.5 seconds.
/// True when the next click on the window is the one that brings it forward.
func bringAnotherAppForward(_ window: AXUIElement) -> Bool {
    guard let listed = setupWindow() else { return false }
    let task = Process()
    task.executableURL = URL(fileURLWithPath: "/usr/bin/open")
    task.arguments = ["-a", "Calculator"]
    try? task.run()
    task.waitUntilExit()
    var lost = false
    for _ in 0..<15 where !lost {
        usleep(200_000)
        lost = !isKey(window)
    }
    if let calculator = NSRunningApplication.runningApplications(withBundleIdentifier: "com.apple.calculator").first {
        let app = AXUIElementCreateApplication(calculator.processIdentifier)
        for other in (axValue(app, kAXWindowsAttribute) as? [AXUIElement]) ?? [] {
            _ = AXUIElementSetAttributeValue(other, kAXMinimizedAttribute as CFString, kCFBooleanTrue)
        }
    }
    usleep(800_000)
    var kept = lost
    for _ in 0..<10 where kept {
        usleep(250_000)
        kept = !isKey(window) && axBool(application, kAXFrontmostAttribute) != "true"
    }
    // Still on screen where it was: listed by the window server, at the same left edge and width. Its height may
    // follow a visible area that changed when the Dock resized; macOS moving windows aside removes it from the list.
    let now = setupWindow()
    let shown = now.map { abs($0.bounds.minX - listed.bounds.minX) < 2 && abs($0.bounds.width - listed.bounds.width) < 2
        && $0.bounds.intersection(listed.bounds).height >= listed.bounds.height * 0.9 } ?? false
    if let now, now.bounds != listed.bounds {
        print("sweep: the window resized itself from \(describe(listed.bounds)) to \(describe(now.bounds))")
    }
    RunLoop.current.run(until: Date(timeIntervalSinceNow: 0.05))
    let front = NSWorkspace.shared.frontmostApplication?.localizedName ?? "?"
    print("sweep: Calculator opened and minimised: front app \(front), the window lost the keyboard \(lost), "
          + "Airglide left the front to it for 2.5 s \(kept), the window still on screen where it was \(shown)")
    if lost && !kept { fail("Airglide took the front back after another app was brought forward") }
    if !shown { fail("the first-run window is no longer on screen where it was after another app came forward") }
    return lost && kept && shown
}

/// One click on "Run desktop actions without asking each time" while another app is in front must not change it:
/// that click only brings the window forward.
func checkSwitchIgnoresActivatingClick(_ window: AXUIElement, window listed: ListedWindow) {
    guard let found = axFind(window, { axString($0, kAXRoleAttribute) == kAXCheckBoxRole && axText($0).contains("without asking") }),
          let box = axFrame(found.element) else {
        fail("the Run desktop actions without asking each time checkbox is not in the first-run window")
        return
    }
    let shown = shownArea(found.ancestors, window: listed).intersection(box)
    guard !shown.isNull, shown.width >= 4, shown.height >= 4 else {
        fail("the checkbox at \(describe(box)) is out of view")
        return
    }
    let before = (axValue(found.element, kAXValueAttribute) as? NSNumber)?.intValue
    guard bringAnotherAppForward(window) else {
        fail("another app could not be put in front, so the checkbox was not clicked")
        return
    }
    // The box itself, at the start of the control, where a person aims.
    let point = CGPoint(x: shown.minX + min(8, shown.width / 2), y: shown.midY)
    reportHits(point)
    glide(from: pointer(), to: point, steps: 16)
    usleep(150_000)
    post(.leftMouseDown, point)
    usleep(60_000)
    post(.leftMouseUp, point)
    usleep(1_000_000)
    capture("setup-4-after-one-click-on-the-checkbox")
    let after = (axValue(found.element, kAXValueAttribute) as? NSNumber)?.intValue
    print("sweep: checkbox before \(before.map(String.init) ?? "?"), after one click while another app was in front \(after.map(String.init) ?? "?")")
    reportKeyState("after the click on the checkbox", window)
    if before == nil || before != after {
        fail("one click on Run desktop actions without asking each time, while another app was in front, changed it")
    }
}

/// One click on the findings' Manage Models… button, a plain button of the same kind as the Enable buttons, whose
/// effect can't be missed and raises no system prompt: the first-run window closes and Settings opens.
func checkButtonClick(_ window: AXUIElement) {
    let title = "Manage Models"
    let find = { axFind(window, { axString($0, kAXRoleAttribute) == kAXButtonRole && axText($0).hasPrefix(title) }) }
    guard var found = find(), var box = axFrame(found.element) else {
        fail("there is no \(title)… button in the first-run window")
        return
    }
    // The findings sit at the top of the region the walkthrough check scrolled down: scroll back up first.
    if let listed = setupWindow(), !shownArea(found.ancestors, window: listed).insetBy(dx: 2, dy: 2).intersects(box) {
        let over = shownArea(found.ancestors, window: listed)
        print("sweep: \(title)… at \(describe(box)) is out of view; scrolling up")
        scroll(at: CGPoint(x: over.midX, y: over.midY), lines: 10)
        scroll(at: CGPoint(x: over.midX, y: over.midY), lines: 10)
        if let again = find(), let frame = axFrame(again.element) {
            found = again
            box = frame
        }
    }
    let shown = box.intersection(visibleQuartz)
    guard !shown.isNull, shown.width >= 4, shown.height >= 4 else {
        fail("\(title)… at \(describe(box)) is not on screen")
        return
    }
    let point = CGPoint(x: shown.midX, y: shown.midY)
    print("sweep: \(title)… at \(describe(box)); clicking \(Int(point.x)),\(Int(point.y))")
    if !bringAnotherAppForward(window) {
        fail("another app could not be put in front before the click on \(title)…")
    }
    reportHits(point)
    glide(from: pointer(), to: point, steps: 16)
    usleep(150_000)
    post(.leftMouseDown, point)
    usleep(60_000)
    post(.leftMouseUp, point)
    usleep(1_500_000)
    capture("setup-5-after-one-click-on-manage-models")
    let names = listedWindows().filter { $0.pid == pid && $0.layer == 0 }.map { "\"\($0.name)\"" }
    print("sweep: after one click on \(title)…, the app's windows: \(names.joined(separator: ", "))")
    if names.contains("\"Airglide Permissions\"") || !names.contains("\"Airglide Settings\"") {
        fail("one click on \(title)… on a window without the keyboard did not close setup and open Settings")
    }
}

// MARK: - Opening apps again in one session

/// A request typed in the command field as a person types it: one key down and up for each character, from the
/// hardware state, 30 ms apart. The field is read back before Return; when the keys did not land, its value is set
/// through accessibility. False when the request could not be typed.
func typeRequest(_ text: String) -> Bool {
    openField()
    let source = CGEventSource(stateID: .hidSystemState)
    for unit in text.utf16 {
        for down in [true, false] {
            guard let event = CGEvent(keyboardEventSource: source, virtualKey: 0, keyDown: down) else { continue }
            var character = unit
            event.keyboardSetUnicodeString(stringLength: 1, unicodeString: &character)
            event.post(tap: .cghidEventTap)
            usleep(30_000)
        }
    }
    usleep(300_000)
    let field = axFind(application) { axString($0, kAXRoleAttribute) == kAXTextFieldRole }?.element
    var typed = field.flatMap { axString($0, kAXValueAttribute) } ?? ""
    if !typed.contains(text), let field {
        _ = AXUIElementSetAttributeValue(field, kAXValueAttribute as CFString, text as CFString)
        usleep(300_000)
        typed = axString(field, kAXValueAttribute) ?? ""
    }
    print("sweep: the command field holds \"\(typed)\"\(field == nil ? " (no text field found)" : "")")
    guard typed.contains(text) else { return false }
    key(36)
    return true
}

/// Waits, checking every quarter second that the app is still running. False as soon as it is gone.
func staysAlive(for seconds: Double, until done: () -> Bool = { false }) -> Bool {
    let end = Date().addingTimeInterval(seconds)
    while Date() < end {
        guard alive() else { return false }
        if done() { return true }
        usleep(250_000)
    }
    return alive()
}

func frontApp() -> String {
    RunLoop.current.run(until: Date(timeIntervalSinceNow: 0.05))
    return NSWorkspace.shared.frontmostApplication?.localizedName ?? "?"
}

/// The words an app shows, as its accessibility elements give them.
func shownTexts(of element: AXUIElement, limit: Int = 8) -> [String] {
    var found: [String] = []
    _ = axFind(element) { node in
        if found.count < limit, axString(node, kAXRoleAttribute) == kAXStaticTextRole,
           let value = axString(node, kAXValueAttribute), !value.isEmpty {
            found.append("\"\(value.prefix(80))\"")
        }
        return false
    }
    return found
}

func calculatorDisplay() -> String {
    guard let calculator = NSRunningApplication.runningApplications(withBundleIdentifier: "com.apple.calculator").first else {
        return "Calculator is not running"
    }
    let texts = shownTexts(of: AXUIElementCreateApplication(calculator.processIdentifier), limit: 4)
    return texts.isEmpty ? "nothing readable" : texts.joined(separator: " ")
}

/// Copies the app's new crash reports into the sweep record and prints the start of each.
func keepCrashReports(since start: Date) {
    let folder = URL(fileURLWithPath: NSHomeDirectory()).appendingPathComponent("Library/Logs/DiagnosticReports")
    for _ in 0..<20 {
        let files = (try? FileManager.default.contentsOfDirectory(at: folder, includingPropertiesForKeys: [.contentModificationDateKey])) ?? []
        let reports = files.filter { file in
            let changed = (try? file.resourceValues(forKeys: [.contentModificationDateKey]).contentModificationDate) ?? .distantPast
            return file.lastPathComponent.hasPrefix("Airglide") && changed >= start
        }
        if !reports.isEmpty {
            for report in reports {
                if let shots {
                    try? FileManager.default.copyItem(at: report, to: URL(fileURLWithPath: shots).appendingPathComponent(report.lastPathComponent))
                }
                print("sweep: crash report \(report.lastPathComponent), first 40 lines:")
                let text = (try? String(contentsOf: report, encoding: .utf8)) ?? ""
                for line in text.split(separator: "\n", omittingEmptySubsequences: false).prefix(40) {
                    print("    \(line)")
                }
            }
            return
        }
        usleep(500_000)
    }
    print("sweep: no crash report from Airglide appeared within 10 seconds")
}

func died(after request: String, since start: Date) -> Never {
    fail("Airglide died after \u{201C}\(request)\u{201D}")
    keepCrashReports(since: start)
    finish()
}

/// The requests that crashed builds made with the Command Line Tools on a Mac: opening an app that is already
/// running, or opening apps again in the same session. Each is typed in the command field; the app must stay up.
/// Last, with Calculator quit, a sum after its launch must show in Calculator and in Airglide.
func runOpenAgain() {
    let start = Date()
    let steps: [(request: String, seconds: Double)] = [
        ("open calculator", 6), ("press 7", 3), ("can you hear me", 3),
        ("open safari and mail", 8), ("open calculator", 6), ("can you hear me", 3)
    ]
    var previous = "launch"
    for step in steps {
        guard alive() else { died(after: previous, since: start) }
        guard typeRequest(step.request) else {
            fail("could not type the request \u{201C}\(step.request)\u{201D}")
            previous = step.request
            continue
        }
        print("sweep: sent \"\(step.request)\"")
        let calculatorInFront = { frontApp() == "Calculator" }
        let up = step.request == "open calculator"
            ? staysAlive(for: step.seconds, until: calculatorInFront) && staysAlive(for: 1)
            : staysAlive(for: step.seconds)
        let texts = up ? shownTexts(of: application).joined(separator: " ") : "none"
        var line = "sweep: after \"\(step.request)\": Airglide running \(alive()), front app \(frontApp()), Airglide shows \(texts)"
        if step.request == "press 7" { line += ", Calculator shows \(calculatorDisplay())" }
        if step.request == "can you hear me" { line += ", reply read \(texts.contains("I can read your message"))" }
        print(line)
        guard up else { died(after: step.request, since: start) }
        previous = step.request
    }

    // Two steps in one request, the first launching Calculator: the sum waits for that launch and must finish with it.
    let sum = "open calculator and add 2 and 2"
    guard alive() else { died(after: previous, since: start) }
    quitCalculator()
    guard typeRequest(sum) else { return fail("could not type the request \u{201C}\(sum)\u{201D}") }
    print("sweep: sent \"\(sum)\"")
    let answer = "2 plus 2 is 4"
    let answered = { shownTexts(of: application, limit: 20).joined(separator: " ").contains(answer) }
    let up = staysAlive(for: 12, until: { answered() && calculatorShows("4") }) && staysAlive(for: 1)
    let texts = up ? shownTexts(of: application, limit: 20).joined(separator: " ") : "none"
    let display = calculatorDisplay()
    print("sweep: after \"\(sum)\": Airglide running \(alive()), front app \(frontApp()), Airglide shows \(texts), " +
          "Calculator shows \(display)")
    guard up else { died(after: sum, since: start) }
    if !texts.contains(answer) || !calculatorShows("4") {
        fail("after \u{201C}\(sum)\u{201D} Airglide showed \(texts.isEmpty ? "nothing readable" : texts) and Calculator showed \(display)")
    }
}

/// Quits Calculator and waits up to five seconds for it to go, so the next request launches it afresh.
func quitCalculator() {
    func running() -> [NSRunningApplication] {
        NSRunningApplication.runningApplications(withBundleIdentifier: "com.apple.calculator").filter { !$0.isTerminated }
    }
    running().forEach { $0.terminate() }
    let end = Date().addingTimeInterval(5)
    while Date() < end, !running().isEmpty {
        RunLoop.current.run(until: Date(timeIntervalSinceNow: 0.25))
    }
    running().forEach { $0.forceTerminate() }
    RunLoop.current.run(until: Date(timeIntervalSinceNow: 0.5))
    print("sweep: Calculator quit: \(running().isEmpty)")
}

/// True when one of the texts Calculator shows is the value, leaving out spaces and the direction marks it adds.
func calculatorShows(_ value: String) -> Bool {
    guard let calculator = NSRunningApplication.runningApplications(withBundleIdentifier: "com.apple.calculator").first else {
        return false
    }
    return axFind(AXUIElementCreateApplication(calculator.processIdentifier)) { node in
        guard axString(node, kAXRoleAttribute) == kAXStaticTextRole, let text = axString(node, kAXValueAttribute) else { return false }
        let bare = text.unicodeScalars.filter {
            !CharacterSet.whitespacesAndNewlines.contains($0) && $0.properties.generalCategory != .format
        }
        return String(String.UnicodeScalarView(bare)) == value
    } != nil
}
