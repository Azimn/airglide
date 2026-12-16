import XCTest
@testable import Airglide

final class Actions: XCTestCase {
    func testNativeButtonLabels() {
        let attributed = NSAttributedString(string: "  Continue ")
        XCTAssertEqual(NativeControl.controlName(title: nil, description: nil, attributed: attributed,
                                                 calculatorID: nil), "Continue")
        XCTAssertEqual(NativeControl.controlName(title: nil, description: nil, attributed: nil,
                                                 calculatorID: "Seven"), "7")
        XCTAssertNil(NativeControl.controlName(title: nil, description: nil, attributed: nil,
                                               calculatorID: "SevenPercent"))
        XCTAssertEqual(NativeControl.digit("seven"), NativeControl.digit("7"))
        XCTAssertNil(NativeControl.digit("17"))
    }

    func testNativeControlReferences() throws {
        let click = try XCTUnwrap(NamedClick("Click the Save button in TextEdit."))
        XCTAssertEqual(click.label, "Save")
        XCTAssertEqual(click.app, "TextEdit")
        XCTAssertEqual(NamedClick("click on 7")?.label, "7")
        XCTAssertNil(NamedClick("Please explain how to click Save"))
        let step = try Action(action: .click, control: 1).validated()
        XCTAssertThrowsError(try NativeControl.target(for: step, in: [], display: .zero))
        XCTAssertThrowsError(try Action(action: .click, control: 0).validated())
        XCTAssertThrowsError(try Action(action: .click, x: 0.2, y: 0.1, control: 2).validated())
        XCTAssertThrowsError(try Action(action: .type, text: "hello", control: 1).validated())
    }

    func testTypedTextLeadInTakesTheCommaSpeechWrites() {
        XCTAssertEqual(FocusedEdit("could you type the following: x = 1")?.text, "x = 1")
        XCTAssertEqual(FocusedEdit("Type the following, x = 1")?.text, "x = 1")
        XCTAssertEqual(FocusedEdit("type the following , “Hello 世界”")?.text, "Hello 世界")
        // Without a colon or comma the words are part of the text.
        XCTAssertEqual(FocusedEdit("type the following day works")?.text, "the following day works")
        XCTAssertEqual(FocusedEdit("type the following,")?.text, "the following,")
    }

    func testBoundaries() throws {
        let size = CGSize(width: 1400, height: 900)
        let click = try Action(action: .click, x: 1, y: 0.5).validated()
        XCTAssertEqual(click.position(in: size), CGPoint(x: 1399, y: 450))
        XCTAssertThrowsError(try Action(action: .click, x: 0.1).validated())
        XCTAssertThrowsError(try Action(action: .point, x: -0.1, y: 0.2).validated())
        XCTAssertThrowsError(try Action(action: .highlight, x: 0.5, y: 0, width: 0.7, height: 0.1).validated())
        XCTAssertThrowsError(try Action(action: .scroll, x: 0.2, y: 0.2, pixels: Int.min).validated())
        XCTAssertThrowsError(try Action(action: .type, text: "hi\n").validated())
        XCTAssertThrowsError(try Action(action: .key, text: "command").validated())
        XCTAssertTrue(try Action(action: .type, text: "苹果").validated().needsInput)
        XCTAssertFalse(try Action(action: .point, x: 0.2, y: 0.1).validated().needsInput)
    }
}
