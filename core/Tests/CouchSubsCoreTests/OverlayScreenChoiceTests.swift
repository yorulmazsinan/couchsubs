// SPDX-License-Identifier: AGPL-3.0-only

import CoreGraphics
@testable import CouchSubsCore
import XCTest

/// Kayıtlı yer yokken altyazı penceresi okunan oyun penceresinin ekranında açılır (#1909). Ortak vakalar
/// Fixtures/overlay-screen.json (Windows: OverlayPlacementTests.SharedOverlayScreenCases).
final class OverlayScreenChoiceTests: XCTestCase {
    private struct Fixture: Decodable {
        struct Display: Decodable {
            let id: UInt32
            let area: [CGFloat]
        }
        struct Step: Decodable {
            let saved: Bool
            let reads: Bool
            let window: [CGFloat]?
            let displays: [Display]?
            let reason: String
            let display: UInt32?
        }
        struct Sequence: Decodable {
            let name: String
            let displays: [Display]
            let steps: [Step]
        }
        struct Place: Decodable {
            let work: [CGFloat]
            let height: CGFloat
            let left: CGFloat
            let width: CGFloat
            let gap: CGFloat
        }
        struct Line: Decodable {
            let number: Int
            let size: [CGFloat]
            let reason: String
            let line: String
        }
        let sequences: [Sequence]
        let defaultPlaces: [Place]
        let log: [Line]
    }

    private func fixture() throws -> Fixture {
        let url = URL(fileURLWithPath: #filePath).deletingLastPathComponent().appendingPathComponent("Fixtures/overlay-screen.json")
        return try JSONDecoder().decode(Fixture.self, from: Data(contentsOf: url))
    }

    private func rect(_ values: [CGFloat]) -> CGRect {
        CGRect(x: values[0], y: values[1], width: values[2], height: values[3])
    }

    private func displays(_ items: [Fixture.Display]) -> [OverlayFrameMemory.Display] {
        items.map { OverlayFrameMemory.Display(id: $0.id, name: "Ekran \($0.id)", frame: rect($0.area)) }
    }

    private func reason(_ name: String) throws -> OverlayScreenChoice.Reason {
        switch name {
        case "primary": .primary
        case "gameWindow": .gameWindow
        case "saved": .saved
        default: throw XCTSkip("bilinmeyen neden: \(name)")
        }
    }

    func testSharedOverlayScreenCases() throws {
        let sequences = try fixture().sequences
        XCTAssertFalse(sequences.isEmpty)
        for sequence in sequences {
            var choice = OverlayScreenChoice.primary
            for (index, step) in sequence.steps.enumerated() {
                choice = OverlayScreenChoice.choose(saved: step.saved, readsWindow: step.reads, window: step.window.map(rect),
                                                    displays: displays(step.displays ?? sequence.displays), previous: choice)
                XCTAssertEqual(choice, OverlayScreenChoice(reason: try reason(step.reason), display: step.display),
                               "\(sequence.name), adım \(index)")
            }
        }
    }

    /// Fixture'da y aşağı doğru artar; macOS'ta yukarı. Alttan boşluk iki platformda aynıdır.
    func testSharedDefaultPlaces() throws {
        for item in try fixture().defaultPlaces {
            let work = rect(item.work)
            let frame = OverlayScreenChoice.defaultFrame(workArea: work, height: item.height)
            XCTAssertEqual(frame.minX, item.left, accuracy: 0.001)
            XCTAssertEqual(frame.width, item.width, accuracy: 0.001)
            XCTAssertEqual(frame.minY - work.minY, item.gap, accuracy: 0.001)
            XCTAssertEqual(frame.height, item.height)
        }
    }

    func testSharedLogLines() throws {
        for item in try fixture().log {
            XCTAssertEqual(OverlayScreenChoice.log(number: item.number, size: CGSize(width: item.size[0], height: item.size[1]),
                                                   reason: try reason(item.reason)), item.line)
        }
    }
}
