import AppKit
import SwiftUI
import XCTest
@testable import Airglide

/// A Mac where nothing has been granted yet, as on a fresh install.
private final class NothingGranted: PermissionClient {
    func snapshot(requestedScreen: Bool, requestedControl: Bool) -> PermissionSnapshot {
        PermissionSnapshot(screenRecording: false, accessibility: false, microphone: .notDetermined,
                           speechRecognition: .notDetermined, requestedScreen: false, requestedControl: false)
    }
    func requestMicrophone() async {}
    func requestRecognition() async {}
    func requestAccessibility() -> Bool { false }
    func requestScreenRecording() -> Bool { false }
    func openSettings(pane: String) {}
    func revealAppInFinder() {}
    func relaunchApp() {}
}

final class TitledWindowTests: XCTestCase {
    /// A 1024 by 768 display with a 25 point menu bar and a 70 point Dock, as on the test runners.
    private let small = CGRect(x: 0, y: 70, width: 1024, height: 673)
    private let titledStyle: NSWindow.StyleMask = [.titled, .closable]

    private var titleBar: CGFloat {
        NSWindow.frameRect(forContentRect: CGRect(x: 0, y: 0, width: 100, height: 100), styleMask: titledStyle).height - 100
    }

    @MainActor
    private func idealHeight<V: View>(_ view: V) -> CGFloat {
        let host = NSHostingView(rootView: view)
        host.layoutSubtreeIfNeeded()
        return host.intrinsicContentSize.height
    }

    // MARK: - Placement

    func testWindowCentredOnASmallDisplayStaysInsideItsVisibleArea() {
        for size in [CGSize(width: 640, height: 600), CGSize(width: 640, height: 673), CGSize(width: 812, height: 618),
                     CGSize(width: 580, height: 588)] {
            let frame = WindowPlacement.centered(size, in: small)
            XCTAssertTrue(small.contains(frame), "\(size) at \(frame)")
            XCTAssertEqual(frame.size, size)
            XCTAssertEqual(frame.midX, small.midX, accuracy: 1)
            XCTAssertEqual(frame.midY, small.midY, accuracy: 1)
        }
    }

    /// A window centred while it was still empty and then grown to the right had its left edge at the middle
    /// of the display and ran off its right edge. Placement brings it back.
    func testWindowRunningOffTheRightEdgeMovesBackInside() {
        let frame = WindowPlacement.inside(CGRect(x: 512, y: 290, width: 640, height: 450), area: small)
        XCTAssertTrue(small.contains(frame))
        XCTAssertEqual(frame, CGRect(x: 384, y: 290, width: 640, height: 450))
    }

    func testWindowTallerThanTheDisplayKeepsItsTitleBarOnScreen() {
        let frame = WindowPlacement.centered(CGSize(width: 640, height: 900), in: small)
        XCTAssertEqual(frame.maxY, small.maxY)
        XCTAssertEqual(frame.minX, 192)
    }

    func testTinyAndUltrawideDisplays() {
        let tiny = CGRect(x: 0, y: 0, width: 500, height: 360)
        let cramped = WindowPlacement.centered(CGSize(width: 640, height: 700), in: tiny)
        XCTAssertEqual(cramped.minX, tiny.minX)
        XCTAssertEqual(cramped.maxY, tiny.maxY)

        let fitting = WindowPlacement.centered(CGSize(width: 400, height: 300), in: tiny)
        XCTAssertTrue(tiny.contains(fitting))

        let ultrawide = CGRect(x: -3440, y: 40, width: 3440, height: 1360)
        let wide = WindowPlacement.centered(CGSize(width: 640, height: 673), in: ultrawide)
        XCTAssertTrue(ultrawide.contains(wide))
        XCTAssertEqual(wide.midX, ultrawide.midX, accuracy: 1)
    }

    func testResizedWindowKeepsItsTopEdgeAndStaysInside() {
        let start = CGRect(x: 192, y: 107, width: 640, height: 600)
        let shorter = WindowPlacement.refit(start, to: CGSize(width: 640, height: 500), in: small)
        XCTAssertEqual(shorter.maxY, start.maxY)
        XCTAssertEqual(shorter.minX, start.minX)

        let taller = WindowPlacement.refit(start, to: CGSize(width: 640, height: 660), in: small)
        XCTAssertTrue(small.contains(taller))
        XCTAssertEqual(taller.height, 660)

        let tallest = WindowPlacement.refit(start, to: CGSize(width: 640, height: 900), in: small)
        XCTAssertEqual(tallest.maxY, small.maxY)
    }

    func testPlacementSurvivesNonFiniteValues() {
        let frame = WindowPlacement.inside(CGRect(x: CGFloat.nan, y: 0, width: 640, height: CGFloat.infinity), area: small)
        XCTAssertTrue(frame.minX.isFinite && frame.minY.isFinite && frame.width.isFinite && frame.height.isFinite)
        let nowhere = WindowPlacement.centered(CGSize(width: 640, height: 400), in: CGRect(x: CGFloat.nan, y: 0, width: 10, height: 10))
        XCTAssertTrue(nowhere.minX.isFinite && nowhere.minY.isFinite)
    }

    func testRoomLeavesSpaceForTheTitleBar() {
        XCTAssertEqual(WindowPlacement.contentRoom(in: small, titleBar: 28), 645)
        XCTAssertEqual(WindowPlacement.contentRoom(in: CGRect(x: 0, y: 0, width: 100, height: 20), titleBar: 28), 0)
    }

    // MARK: - The scrolling middle

    @MainActor
    private func stack(maxHeight: CGFloat?) -> some View {
        ScrollingMiddleStack(maxHeight: maxHeight, spacing: 16, minMiddle: 120) {
            Color.red.frame(height: 50)
        } middle: {
            ForEach(0..<4) { _ in Color.blue.frame(height: 60) }
        } bottom: {
            Color.green.frame(height: 40)
        }
        .frame(width: 300)
    }

    /// Top 50, four rows of 60 with 16 between them, bottom 40, and 16 on each side of the middle.
    @MainActor
    func testScrollingMiddleShowsEveryRowWhenThereIsRoom() {
        // 50 + 4 * 60 + 3 * 16 + 40 + 2 * 16
        let whole: CGFloat = 410
        XCTAssertEqual(idealHeight(stack(maxHeight: nil)), whole, accuracy: 0.5)
        XCTAssertEqual(idealHeight(stack(maxHeight: 2000)), 410, accuracy: 0.5)
    }

    @MainActor
    func testScrollingMiddleTakesTheRoomLeftAndNeverCollapses() {
        XCTAssertEqual(idealHeight(stack(maxHeight: 300)), 300, accuracy: 0.5)
        // Less room than the top and bottom need: the middle keeps its smallest height and the stack grows past the room.
        // 50 + 120 + 40 + 2 * 16
        let grown: CGFloat = 242
        XCTAssertEqual(idealHeight(stack(maxHeight: 100)), grown, accuracy: 0.5)
    }

    // MARK: - The setup view

    @MainActor
    func testSetupViewShowsTheHeaderAndAllFourPermissionRows() {
        let fresh = NothingGranted()
        let free = idealHeight(AccessSetup(room: WindowRoom(), permissions: fresh, close: {}))
        let least = idealHeight(AccessSetup(room: WindowRoom(height: 0), permissions: fresh, close: {}))
        // The 56 point icon in the header, four rows of at least a title and a line of detail, and the padding.
        XCTAssertGreaterThanOrEqual(free, 56 + 4 * 34 + 2 * AccessSetup.padding)
        // With no room the middle keeps 120 points; the rest of the full height is the middle's own content,
        // the findings and the four rows, which a collapsed middle would not have.
        XCTAssertGreaterThan(free - least, 4 * 34)
    }

    /// Five findings and four rows are taller than a 768 point display leaves, so the middle scrolls and the
    /// window, buttons included, fits between the menu bar and the Dock.
    @MainActor
    func testFreshInstallSetupFitsASmallDisplay() {
        let fresh = NothingGranted()
        let room = WindowPlacement.contentRoom(in: small, titleBar: titleBar)
        let free = idealHeight(AccessSetup(room: WindowRoom(), permissions: fresh, close: {}))
        let capped = idealHeight(AccessSetup(room: WindowRoom(height: room), permissions: fresh, close: {}))
        XCTAssertGreaterThan(free, room)
        XCTAssertLessThanOrEqual(capped, room)
        XCTAssertGreaterThan(capped, room - 2)
        let outer = NSWindow.frameRect(forContentRect: CGRect(x: 0, y: 0, width: 640, height: capped), styleMask: titledStyle)
        let frame = WindowPlacement.centered(outer.size, in: small)
        XCTAssertTrue(small.contains(frame), "\(frame) outside \(small)")
    }

    // MARK: - The window

    @MainActor
    func testSetupWindowOpensInsideTheMainDisplayAndTakesTheFirstClick() throws {
        let screen = try XCTUnwrap(NSScreen.main)
        let window = TitledWindow.make(title: "Airglide Permissions", on: screen) { room in
            AccessSetup(room: room, permissions: NothingGranted(), close: {})
        }
        defer { window.close() }
        window.place()
        let visible = screen.visibleFrame
        XCTAssertTrue(visible.insetBy(dx: -0.5, dy: -0.5).contains(window.frame), "\(window.frame) outside \(visible)")
        XCTAssertGreaterThanOrEqual(window.frame.width, 640)
        let room = try XCTUnwrap(window.room.height)
        XCTAssertEqual(room, WindowPlacement.contentRoom(in: visible, titleBar: titleBar), accuracy: 0.5)
        XCTAssertLessThanOrEqual(window.contentLayoutRect.height, room + 0.5)
        XCTAssertEqual(window.styleMask, titledStyle)
        XCTAssertTrue(window.canBecomeKey)
        XCTAssertTrue(try XCTUnwrap(window.contentView).acceptsFirstMouse(for: nil))
    }

    @MainActor
    func testHostingViewOfATitledWindowTakesTheFirstClick() {
        XCTAssertTrue(FirstClickHostingView(rootView: Text("Continue")).acceptsFirstMouse(for: nil))
    }
}
