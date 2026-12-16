import AppKit
import SwiftUI
import XCTest
@testable import Airglide

final class BorderlessHostingTests: XCTestCase {
    @MainActor
    func testHostingViewNeverSizesItsWindowOrReadsSafeArea() {
        let view = BorderlessHosting.view(Text("Airglide").frame(width: 333.3, height: 101.7))
        XCTAssertTrue(view.sizingOptions.isEmpty)
        XCTAssertTrue(view.safeAreaRegions.isEmpty)
    }

    @MainActor
    func testBorderlessPanelKeepsItsFrameWhenContentChangesSize() {
        let panel = NSPanel(contentRect: CGRect(x: 100, y: 100, width: 300, height: 200),
                            styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        panel.contentView = BorderlessHosting.view(Color.clear.frame(width: 961.37, height: 677.9))
        panel.layoutIfNeeded()
        XCTAssertEqual(panel.frame, CGRect(x: 100, y: 100, width: 300, height: 200))
    }

    /// Every hosting view in a borderless panel goes through BorderlessHosting.
    func testNoBareHostingViewsInSources() throws {
        let sources = URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("Sources/Airglide")
        // The movie desk is a titled window and keeps its own hosting view.
        let allowed: Set<String> = ["BorderlessHosting.swift", "MovieStudio.swift"]
        let files = try FileManager.default.contentsOfDirectory(at: sources, includingPropertiesForKeys: nil)
            .filter { $0.pathExtension == "swift" && !allowed.contains($0.lastPathComponent) }
        XCTAssertFalse(files.isEmpty)
        for file in files {
            let text = try String(contentsOf: file, encoding: .utf8)
            XCTAssertFalse(text.contains("NSHostingView("), "\(file.lastPathComponent) builds a bare NSHostingView")
        }
    }

    func testSideDeskFrameIsWholeOnThePixelGrid() {
        let areas = [
            CGRect(x: 0, y: 0, width: 1512, height: 944.5),
            CGRect(x: -1920, y: 23.5, width: 1920, height: 1032.3),
            CGRect(x: 1512, y: -1440, width: 2560, height: 1415),
            CGRect(x: 0, y: 0, width: 1013.7, height: 701.1),
            CGRect(x: 0, y: 0, width: 0, height: 0)
        ]
        for area in areas {
            for scale in [CGFloat(1), 2, 3, 0, .nan] {
                let frame = SideDesk.panelFrame(in: area, scale: scale)
                let pixel = scale.isFinite && scale >= 1 ? scale : 1
                for value in [frame.minX, frame.minY, frame.width, frame.height] {
                    XCTAssertTrue(value.isFinite)
                    XCTAssertEqual((value * pixel).rounded(), value * pixel, accuracy: 0.0001, "\(area) \(scale)")
                }
                XCTAssertLessThanOrEqual(frame.width, 960)
                XCTAssertLessThanOrEqual(frame.height, 680)
                XCTAssertEqual(frame.midX, area.midX, accuracy: 1)
            }
        }
    }

    func testCommandPanelFrameIsWholeOnThePixelGrid() {
        for scale in [CGFloat(1), 2] {
            let frame = PanelPlacement.panelFrame(anchor: CGPoint(x: 756.25, y: 911.5),
                                                  size: CGSize(width: 138.5, height: 131.3), scale: scale)
            for value in [frame.minX, frame.minY, frame.width, frame.height] {
                XCTAssertEqual((value * scale).rounded(), value * scale, accuracy: 0.0001)
            }
            XCTAssertEqual(frame.maxY, 911.5, accuracy: 1)
            XCTAssertEqual(frame.midX, 756.25, accuracy: 1)
        }
        let degenerate = PanelPlacement.panelFrame(anchor: CGPoint(x: CGFloat.nan, y: 0), size: .zero, scale: 2)
        XCTAssertTrue(degenerate.minX.isFinite && degenerate.width >= 1)
    }
}
