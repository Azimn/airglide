import AppKit
import SwiftUI

/// Where a titled window goes on a display's visible area, the part without the menu bar and the Dock.
enum WindowPlacement {
    /// A window of `size` centred on `area`, then kept inside it.
    static func centered(_ size: CGSize, in area: CGRect) -> CGRect {
        let visible = finite(area)
        let origin = CGPoint(x: visible.midX - size.width / 2, y: visible.midY - size.height / 2)
        return inside(CGRect(origin: origin, size: size), area: visible)
    }

    /// The window at a new size with its top edge where it was, so the content does not move under the pointer,
    /// then kept inside `area`.
    static func refit(_ frame: CGRect, to size: CGSize, in area: CGRect) -> CGRect {
        let top = frame.maxY.isFinite ? frame.maxY : finite(area).maxY
        return inside(CGRect(x: frame.minX, y: top - size.height, width: size.width, height: size.height), area: area)
    }

    /// The frame moved as little as it takes to lie inside `area`, in whole points. A frame wider or taller than
    /// the area keeps its left or top edge on the area's, so the title bar and the close button stay reachable.
    static func inside(_ frame: CGRect, area: CGRect) -> CGRect {
        let visible = finite(area)
        let width = frame.width.isFinite ? max(1, frame.width) : 1
        let height = frame.height.isFinite ? max(1, frame.height) : 1
        var left = frame.minX.isFinite ? frame.minX.rounded() : visible.minX
        var top = frame.maxY.isFinite ? frame.maxY.rounded() : visible.maxY
        if width >= visible.width {
            left = visible.minX
        } else {
            left = min(max(left, visible.minX.rounded(.up)), (visible.maxX - width).rounded(.down))
        }
        if height >= visible.height {
            top = visible.maxY
        } else {
            top = min(max(top, (visible.minY + height).rounded(.up)), visible.maxY.rounded(.down))
        }
        return CGRect(x: left, y: top - height, width: width, height: height)
    }

    /// The height a window's content may take on `area` below a title bar of `titleBar` points.
    static func contentRoom(in area: CGRect, titleBar: CGFloat) -> CGFloat {
        max(0, finite(area).height - max(0, titleBar.isFinite ? titleBar : 0))
    }

    private static func finite(_ area: CGRect) -> CGRect {
        let visible = area.standardized
        guard visible.minX.isFinite, visible.minY.isFinite, visible.width.isFinite, visible.height.isFinite else { return .zero }
        return visible
    }
}

/// What a window tells its content: the height its display leaves, and whether the click being handled is the one
/// that brought the window forward. The window keeps both up to date.
final class WindowRoom: ObservableObject {
    /// The height the content may take on the window's display; nil means no limit.
    @Published var height: CGFloat?
    /// True from a click that brought the window forward until the next click or key press. A switch that such a
    /// click must never change checks it.
    var activatingClick = false

    init(height: CGFloat? = nil) {
        self.height = height
    }
}

/// How a titled window handles clicks while it or the app is not active. By default, as everywhere on macOS, a click
/// in the content of such a window only brings it forward. A window that takes the first click lets that click reach
/// the control under it too, and marks it as activating until the next click or key press.
struct ClickRouting: Equatable {
    enum Outcome: Equatable {
        /// The event goes to the window as usual.
        case deliver
        /// The window comes forward with the keyboard and the click goes to the control under it.
        case bringForwardAndDeliver
        /// The window comes forward with the keyboard; the click goes nowhere.
        case bringForwardOnly
        /// The rest of a click that only brought the window forward.
        case drop
    }

    let takesFirstClick: Bool
    private(set) var swallowing = false
    private(set) var activating = false

    init(takesFirstClick: Bool) {
        self.takesFirstClick = takesFirstClick
    }

    /// Clicks in the title bar always act, so the window can be dragged or closed with its first click.
    mutating func route(_ type: NSEvent.EventType, inContent: Bool, windowIsKey: Bool, appIsActive: Bool) -> Outcome {
        switch type {
        case .leftMouseDown, .rightMouseDown, .otherMouseDown:
            if windowIsKey && appIsActive {
                swallowing = false
                activating = false
                return .deliver
            }
            if takesFirstClick || !inContent {
                swallowing = false
                activating = inContent
                return .bringForwardAndDeliver
            }
            swallowing = true
            activating = false
            return .bringForwardOnly
        case .leftMouseUp, .rightMouseUp, .otherMouseUp:
            guard swallowing else { return .deliver }
            swallowing = false
            return .drop
        case .leftMouseDragged, .rightMouseDragged, .otherMouseDragged:
            return swallowing ? .drop : .deliver
        case .keyDown:
            activating = false
            return .deliver
        default:
            return .deliver
        }
    }
}

/// Stacks a fixed top, a middle and a fixed bottom. The stack is as tall as all three, or as tall as `maxHeight`
/// when that is less, and then the middle gets the height left over. The middle is never shorter than `minMiddle`,
/// or than its own height when that is less, so it never collapses. Every height is measured, none is estimated.
struct ScrollingMiddleLayout: Layout {
    var maxHeight: CGFloat?
    var spacing: CGFloat
    var minMiddle: CGFloat

    private struct Parts {
        var width: CGFloat = 0
        var top: CGFloat = 0
        var middle: CGFloat = 0
        var floor: CGFloat = 0
        var bottom: CGFloat = 0
        var height: CGFloat = 0
    }

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        let parts = measure(width: proposal.width, subviews)
        return CGSize(width: parts.width, height: parts.height)
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        guard subviews.count == 3 else { return }
        let parts = measure(width: bounds.width, subviews)
        let left = bounds.height - parts.top - parts.bottom - 2 * spacing
        let middle = min(parts.middle, max(parts.floor, left))
        subviews[0].place(at: CGPoint(x: bounds.minX, y: bounds.minY), anchor: .topLeading,
                          proposal: ProposedViewSize(width: bounds.width, height: parts.top))
        subviews[1].place(at: CGPoint(x: bounds.minX, y: bounds.minY + parts.top + spacing), anchor: .topLeading,
                          proposal: ProposedViewSize(width: bounds.width, height: middle))
        subviews[2].place(at: CGPoint(x: bounds.minX, y: bounds.maxY - parts.bottom), anchor: .topLeading,
                          proposal: ProposedViewSize(width: bounds.width, height: parts.bottom))
    }

    private func measure(width: CGFloat?, _ subviews: Subviews) -> Parts {
        guard subviews.count == 3 else { return Parts() }
        let proposal = ProposedViewSize(width: width, height: nil)
        let sizes = subviews.map { $0.sizeThatFits(proposal) }
        var parts = Parts()
        parts.width = width ?? sizes.map(\.width).max() ?? 0
        parts.top = sizes[0].height
        parts.middle = sizes[1].height
        parts.bottom = sizes[2].height
        parts.floor = min(parts.middle, minMiddle)
        let fixed = parts.top + parts.bottom + 2 * spacing
        var height = fixed + parts.middle
        if let maxHeight, maxHeight.isFinite {
            height = min(height, max(maxHeight, fixed + parts.floor))
        }
        parts.height = height.rounded(.up)
        return parts
    }
}

/// A fixed top and bottom with a middle between them that scrolls only when the stack would be taller than
/// `maxHeight`. When `reveal` names a view in the middle, the middle scrolls it into view.
struct ScrollingMiddleStack<Top: View, Middle: View, Bottom: View>: View {
    let maxHeight: CGFloat?
    let spacing: CGFloat
    let minMiddle: CGFloat
    let reveal: String?
    let top: Top
    let middle: Middle
    let bottom: Bottom

    init(maxHeight: CGFloat?, spacing: CGFloat = 16, minMiddle: CGFloat = 120, reveal: String? = nil,
         @ViewBuilder top: () -> Top, @ViewBuilder middle: () -> Middle, @ViewBuilder bottom: () -> Bottom) {
        self.maxHeight = maxHeight
        self.spacing = spacing
        self.minMiddle = minMiddle
        self.reveal = reveal
        self.top = top()
        self.middle = middle()
        self.bottom = bottom()
    }

    var body: some View {
        ScrollingMiddleLayout(maxHeight: maxHeight, spacing: spacing, minMiddle: minMiddle) {
            VStack(alignment: .leading, spacing: spacing) { top }
            // The first view that fits the height it is given: the whole middle, or the middle in a scroll view.
            ViewThatFits(in: .vertical) {
                VStack(alignment: .leading, spacing: spacing) { middle }
                ScrollViewReader { proxy in
                    ScrollView {
                        VStack(alignment: .leading, spacing: spacing) { middle }
                            .frame(maxWidth: .infinity, alignment: .leading)
                    }
                    .onAppear { scroll(proxy, to: reveal) }
                    .onChange(of: reveal) { _, id in scroll(proxy, to: id) }
                }
            }
            VStack(alignment: .leading, spacing: spacing) { bottom }
        }
    }

    private func scroll(_ proxy: ScrollViewProxy, to id: String?) {
        guard let id else { return }
        // After the view that just opened has its height.
        DispatchQueue.main.async {
            withAnimation(.easeOut(duration: 0.2)) { proxy.scrollTo(id, anchor: .bottom) }
        }
    }
}

/// The hosting view of a titled window. It takes the click that brings its window forward only when the window does.
final class TitledHostingView<Content: View>: NSHostingView<Content> {
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool {
        (window as? TitledWindow)?.clicks.takesFirstClick ?? false
    }
}

/// Reports the ideal size of a window's content, so the window can fit it.
struct FittedContent<Content: View>: View {
    let content: Content
    let fit: (CGSize) -> Void

    var body: some View {
        content
            .fixedSize()
            .onGeometryChange(for: CGSize.self) { proxy in
                proxy.size
            } action: { size in
                DispatchQueue.main.async { fit(size) }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
    }
}

/// A window with a title bar and a close button around a SwiftUI view, for setup, settings and rules.
/// It takes the size of its content, opens centred on the display Airglide is on, stays inside that display's
/// visible area when its content changes height, and tells the content how much height the display leaves.
/// Only a window made to take the first click lets the click that brings it forward act on a control.
@MainActor
final class TitledWindow: NSWindow {
    /// The content height the display leaves below the title bar, and whether a click is the one that activated.
    let room = WindowRoom()
    /// How clicks are handled while the window or the app is not active.
    private(set) var clicks = ClickRouting(takesFirstClick: false)
    /// The display the window opens on.
    private weak var home: NSScreen?
    /// Whether the window has been placed on its display since it was last presented.
    private var placed = false

    /// Builds the window for the display `screen`; `present()` shows it. The content gets the window's room.
    /// With `firstClick`, the click that brings the window forward also acts on the control under it.
    static func make<Content: View>(title: String, on screen: NSScreen?, firstClick: Bool = false,
                                    content: (WindowRoom) -> Content) -> TitledWindow {
        let window = TitledWindow(contentRect: CGRect(x: 0, y: 0, width: 480, height: 320),
                                  styleMask: [.titled, .closable], backing: .buffered, defer: false)
        window.title = title
        window.isReleasedWhenClosed = false
        window.clicks = ClickRouting(takesFirstClick: firstClick)
        window.home = screen ?? NSScreen.main
        window.updateRoom()
        let view = content(window.room)
        let host = TitledHostingView(rootView: FittedContent(content: view) { [weak window] size in
            window?.fit(size)
        })
        // Gives the content's ideal size before the window is shown, so it opens at its final size.
        host.sizingOptions = [.intrinsicContentSize]
        host.safeAreaRegions = []
        window.contentView = host
        NotificationCenter.default.addObserver(window, selector: #selector(TitledWindow.screenChanged(_:)),
                                               name: NSWindow.didChangeScreenNotification, object: window)
        NotificationCenter.default.addObserver(window, selector: #selector(TitledWindow.screenChanged(_:)),
                                               name: NSApplication.didChangeScreenParametersNotification, object: nil)
        NotificationCenter.default.addObserver(window, selector: #selector(TitledWindow.resized(_:)),
                                               name: NSWindow.didResizeNotification, object: window)
        return window
    }

    /// Shows the window centred on its display at its content's size, in front, with the keyboard when macOS
    /// lets Airglide take it.
    func present() {
        place()
        bringForward()
    }

    /// Sizes the window to its content and centres it on its display, without showing it.
    func place() {
        placed = false
        contentView?.layoutSubtreeIfNeeded()
        if let ideal = contentView?.intrinsicContentSize, ideal.width > 0, ideal.height > 0 {
            fit(ideal)
        }
    }

    /// Brings the window in front and gives it the keyboard.
    func bringForward() {
        NSApp.activate(ignoringOtherApps: true)
        makeKeyAndOrderFront(nil)
        orderFrontRegardless()
    }

    /// Sizes the window to its content. The first time after `present()` it centres the window on its display,
    /// later it keeps the top edge; either way the whole window stays inside the display's visible area.
    func fit(_ size: CGSize) {
        guard size.width.isFinite, size.height.isFinite, size.width >= 1, size.height >= 1 else { return }
        let content = CGSize(width: size.width.rounded(.up), height: size.height.rounded(.up))
        let outer = frameRect(forContentRect: CGRect(origin: .zero, size: content)).size
        let area = visibleArea
        let target = placed ? WindowPlacement.refit(frame, to: outer, in: area) : WindowPlacement.centered(outer, in: area)
        placed = true
        if target != frame { setFrame(target, display: isVisible) }
    }

    /// A click on a window that is not key makes it key first. In a window that takes the first click the click
    /// then goes on to the control under it; otherwise, in the content, it goes nowhere.
    override func sendEvent(_ event: NSEvent) {
        let mouse: [NSEvent.EventType] = [.leftMouseDown, .rightMouseDown, .otherMouseDown, .leftMouseUp, .rightMouseUp,
                                          .otherMouseUp, .leftMouseDragged, .rightMouseDragged, .otherMouseDragged]
        let inContent = mouse.contains(event.type) && contentLayoutRect.contains(event.locationInWindow)
        let outcome = clicks.route(event.type, inContent: inContent, windowIsKey: isKeyWindow, appIsActive: NSApp.isActive)
        room.activatingClick = clicks.activating
        if outcome == .bringForwardAndDeliver || outcome == .bringForwardOnly { bringForward() }
        if outcome == .deliver || outcome == .bringForwardAndDeliver { super.sendEvent(event) }
    }

    private var visibleArea: CGRect {
        ((placed ? screen : nil) ?? home ?? screen ?? NSScreen.main)?.visibleFrame ?? .zero
    }

    private func updateRoom() {
        let titleBar = frameRect(forContentRect: CGRect(x: 0, y: 0, width: 100, height: 100)).height - 100
        let height = WindowPlacement.contentRoom(in: visibleArea, titleBar: titleBar)
        if room.height != height { room.height = height }
    }

    @objc private func screenChanged(_ notification: Notification) {
        if let screen { home = screen }
        updateRoom()
        keepInside()
    }

    @objc private func resized(_ notification: Notification) {
        // After AppKit has finished this resize.
        DispatchQueue.main.async { [weak self] in self?.keepInside() }
    }

    private func keepInside() {
        guard placed else { return }
        let target = WindowPlacement.inside(frame, area: visibleArea)
        if target != frame { setFrame(target, display: isVisible) }
    }
}
