import AppKit

@MainActor
enum Calculator {
    private static let keys: [Character: CGKeyCode] = [
        "0": 82, "1": 83, "2": 84, "3": 85, "4": 86, "5": 87,
        "6": 88, "7": 89, "8": 91, "9": 92, "+": 69, "-": 78,
        "*": 67, "/": 75, "=": 76, "C": 53
    ]

    nonisolated static func evaluate(_ input: String) throws -> String {
        let expression = try MacTools.expression(input)
        let values = try expression.split(whereSeparator: { !$0.isNumber }).map { digits in
            guard let number = Decimal(string: String(digits)) else { throw UserIssue("Invalid number.") }
            return number
        }
        guard var term = values.first else { throw UserIssue("Enter a calculation.") }
        var total = Decimal.zero
        for (op, value) in zip(expression.filter({ !$0.isNumber }), values.dropFirst()) {
            switch op {
            case "*": term *= value
            case "/":
                guard value != 0 else { throw UserIssue("Cannot divide by zero.") }
                term /= value
            default:
                total += term
                term = op == "-" ? -value : value
            }
        }
        return "\(expression) = \(total + term)"
    }

    static let bundle = "com.apple.calculator"

    @discardableResult
    static func enter(_ expression: String, display: Desktop, point: (Action) -> Void) async throws -> KeyOutcome {
        try await press("C" + expression + "=", display: display, point: point)
    }

    /// Presses Calculator's keys in order, as "press 7, 8, 9" asks: digits, + − × ÷ and =, with nothing cleared first.
    /// The keys go only once Calculator has the keyboard, and what its display shows afterwards says whether they took.
    @discardableResult
    static func press(_ presses: String, display: Desktop, point: (Action) -> Void) async throws -> KeyOutcome {
        let app = try await AppTarget(name: "Calculator", bundle: bundle).open(display: display)
        for _ in 0..<40 {
            if app.isActive && app.isFinishedLaunching && Workspace(display).windows.contains(where: { $0.pid == app.processIdentifier }) { break }
            try await Task.sleep(for: .milliseconds(30))
        }
        let pid = app.processIdentifier
        let buttons = findButtons(AXUIElementCreateApplication(pid))
        let before = readout(pid)
        try await display.giveKeyboard(to: pid)
        for key in presses {
            try Task.checkCancellation()
            let label = String(key)
            let target = buttons[label] ?? buttons[["*": "×", "/": "÷", "-": "−"][label] ?? label]
            if let target, display.bounds.contains(target) {
                point(Action(action: .point, x: (target.x - display.bounds.minX) / display.bounds.width,
                             y: (target.y - display.bounds.minY) / display.bounds.height))
                try await Task.sleep(for: .milliseconds(95))
            }
            guard NSWorkspace.shared.frontmostApplication?.processIdentifier == pid,
                  let code = keys[key],
                  let down = CGEvent(keyboardEventSource: KeyStroke.source, virtualKey: code, keyDown: true),
                  let up = CGEvent(keyboardEventSource: KeyStroke.source, virtualKey: code, keyDown: false)
            else { throw UserIssue("Keep Calculator in front while entering a calculation.") }
            // Posted where a keyboard's keys go, now that Calculator has the keyboard, and held down for a moment.
            KeyReport.write("before", code: code, modifiers: [], pid: pid, note: "Calculator key \(key)")
            down.flags = key == "C" ? [] : .maskNumericPad
            up.flags = down.flags
            down.post(tap: .cghidEventTap)
            try? await Task.sleep(for: KeyStroke.hold)
            up.post(tap: .cghidEventTap)
            KeyReport.write("after", code: code, modifiers: [], pid: pid, note: "Calculator key \(key)")
            try await Task.sleep(for: .milliseconds(55))
        }
        // The display shows a key at once; a short wait covers a slow redraw.
        let deadline = ContinuousClock.now + .milliseconds(600)
        var seen = Self.outcome(after: presses, before: before, now: readout(pid))
        while seen != .confirmed, ContinuousClock.now < deadline {
            try await Task.sleep(for: .milliseconds(50))
            seen = Self.outcome(after: presses, before: before, now: readout(pid))
        }
        KeyReport.write("checked", code: 0, modifiers: [], pid: pid,
                        note: "Calculator display before \(before ?? []) now \(readout(pid) ?? []) saw \(seen)")
        return seen
    }

    /// The texts Calculator's window shows, its display among them, read over Accessibility. Nil when none can be read.
    static func readout(_ pid: pid_t) -> [String]? {
        guard AXIsProcessTrusted() else { return nil }
        func get(_ element: AXUIElement, _ name: String) -> CFTypeRef? {
            AXUIElementSetMessagingTimeout(element, 0.2)
            var value: CFTypeRef?
            return AXUIElementCopyAttributeValue(element, name as CFString, &value) == .success ? value : nil
        }
        guard let windows = get(AXUIElementCreateApplication(pid), kAXWindowsAttribute) as? [AXUIElement] else { return nil }
        var queue = windows
        var texts: [String] = []
        var visited = 0
        while !queue.isEmpty, visited < 300 {
            let node = queue.removeFirst()
            visited += 1
            if get(node, kAXRoleAttribute) as? String == kAXStaticTextRole as String,
               let text = get(node, kAXValueAttribute) as? String, !text.isEmpty {
                texts.append(text)
            }
            queue.append(contentsOf: get(node, kAXChildrenAttribute) as? [AXUIElement] ?? [])
        }
        return texts.isEmpty ? nil : texts
    }

    /// Whether Calculator's display shows the keys took: the result of a sum that ends in "=", or the digits last
    /// pressed at the end of the number shown. A display that did not change at all means the keys did not take.
    /// A display that changed in some other way, or cannot be read, cannot tell.
    nonisolated static func outcome(after presses: String, before: [String]?, now: [String]?) -> KeyOutcome {
        guard let now, !now.isEmpty else { return .unchecked }
        func plain(_ text: String) -> String {
            text.replacingOccurrences(of: "−", with: "-").filter { $0.isNumber || $0 == "." || $0 == "-" }
        }
        let shown = now.map(plain).filter { !$0.isEmpty }
        let changed = before.map { $0.map(plain).filter { !$0.isEmpty } != shown }
        let matches: Bool
        if presses.hasSuffix("=") {
            let sum = String(presses.drop(while: { $0 == "C" }).dropLast())
            guard let total = (try? evaluate(sum))?.components(separatedBy: "= ").last, let expected = Double(total) else {
                return changed == false ? .unseen : .unchecked
            }
            matches = shown.contains { Double($0).map { abs($0 - expected) <= max(1, abs(expected)) * 1e-9 } ?? false }
        } else {
            let digits = String(presses.reversed().prefix { $0.isNumber || $0 == "." }.reversed())
            matches = !digits.isEmpty && shown.contains { $0.hasSuffix(digits) }
        }
        switch (matches, changed) {
        case (true, true?), (true, nil): return .confirmed
        case (true, false?): return .unchecked
        case (false, false?): return .unseen
        default: return .unchecked
        }
    }

    private static func findButtons(_ app: AXUIElement) -> [String: CGPoint] {
        guard AXIsProcessTrusted() else { return [:] }
        func get(_ element: AXUIElement, _ name: String) -> CFTypeRef? {
            var value: CFTypeRef?
            AXUIElementCopyAttributeValue(element, name as CFString, &value)
            return value
        }
        guard let windows = get(app, kAXWindowsAttribute) as? [AXUIElement] else { return [:] }
        var queue = windows
        var buttons: [String: CGPoint] = [:]
        for _ in 0..<240 {
            guard let node = queue.popLast() else { break }
            queue.append(contentsOf: get(node, kAXChildrenAttribute) as? [AXUIElement] ?? [])
            guard get(node, kAXRoleAttribute) as? String == kAXButtonRole,
                  let value = get(node, "AXFrame"), CFGetTypeID(value) == AXValueGetTypeID() else { continue }
            var frame = CGRect.zero
            guard AXValueGetValue(value as! AXValue, .cgRect, &frame) else { continue }
            for name in [kAXTitleAttribute, kAXDescriptionAttribute, kAXValueAttribute] {
                if let title = get(node, name) as? String {
                    buttons[title] = CGPoint(x: frame.midX, y: frame.midY)
                }
            }
        }
        return buttons
    }
}
