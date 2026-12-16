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
    grip = CGPoint(x: min(frame.width - 60, max(60, stop.x)),
                   y: min(frame.height - 60, max(top + 2 + 14 + 31, stop.y)))
    glide(from: stop, to: CGPoint(x: frame.width / 2, y: frame.height / 2), steps: 20)
    glide(from: pointer(), to: grip, steps: 20)
    usleep(300_000)
}
capture("4-dragged")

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
