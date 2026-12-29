// SPDX-License-Identifier: AGPL-3.0-only

import CoreGraphics
import Foundation
import XCTest
@testable import CouchSubsCore

/// Oyun penceresinin üstündeki yerinde çeviri katmanı (CS-BZR3ZC): ne zaman her zaman üstte, günlük satırları. Ortak
/// vakalar game-layer.json (Windows GameLayerOrderTests).
final class GameLayerOrderTests: XCTestCase {
    private struct Front: Decodable { let name: String, foreground: GameLayerOrder.Foreground, covers: Bool, previous: Bool, expect: Bool }
    private struct Cover: Decodable { let name: String, game: [CGFloat], other: [CGFloat], expect: Bool }
    private struct State: Decodable {
        let reason: GameLayerState.Reason?, items: Int?, foreground: GameLayerOrder.Foreground?
        let gameFullScreen: Bool?, gameTopmost: Bool?, layerTopmost: Bool?, layerAbove: Bool?
        let frame: [CGFloat]?, window: [CGFloat]?, layer: [CGFloat]?, target: [CGFloat]?

        var value: GameLayerState {
            var state = GameLayerState(reason: reason ?? .none)
            state.items = items ?? 0
            state.foreground = foreground ?? .unknown
            state.gameFullScreen = gameFullScreen ?? false
            state.gameTopmost = gameTopmost ?? false
            state.layerTopmost = layerTopmost ?? false
            state.layerAbove = layerAbove ?? false
            if let frame { state.frame = CGSize(width: frame[0], height: frame[1]) }
            if let window { state.window = CGSize(width: window[0], height: window[1]) }
            state.layer = layer.map(GameLayerOrderTests.rect)
            state.target = target.map(GameLayerOrderTests.rect)
            return state
        }
    }
    private struct Place: Decodable { let name: String, layer: [CGFloat], target: [CGFloat], expect: Bool }
    private struct Line: Decodable { let state: State, line: String }
    private struct Entry: Decodable { let at: Int, state: State, written: Bool }
    private struct Output: Decodable { let output: SubtitleOutput, over: Bool, line: String }
    private struct Fixture: Decodable { let front: [Front], covers: [Cover], place: [Place], lines: [Line], log: [Entry], output: [Output] }

    private func fixture() throws -> Fixture {
        let url = Bundle.module.url(forResource: "Fixtures", withExtension: nil)!.appendingPathComponent("game-layer.json")
        return try JSONDecoder().decode(Fixture.self, from: Data(contentsOf: url))
    }

    private static func rect(_ sides: [CGFloat]) -> CGRect {
        CGRect(x: sides[0], y: sides[1], width: sides[2] - sides[0], height: sides[3] - sides[1])
    }

    func testLayerIsAlwaysOnTopOnlyWhileTheGameIsInFront() throws {
        for item in try fixture().front {
            XCTAssertEqual(GameLayerOrder.front(item.foreground, covers: item.covers, previous: item.previous), item.expect, item.name)
        }
        for item in try fixture().covers {
            XCTAssertEqual(GameLayerOrder.covers(game: Self.rect(item.game), other: Self.rect(item.other)), item.expect, item.name)
        }
    }

    /// Panelin numarası ilk gösterimden önce -1'dir; işaretsiz sayıya çevirmek uygulamayı çökertiyordu (#1989).
    func testLayerThatWasNeverShownHasNoNumberAndIsBroughtForward() {
        XCTAssertNil(GameLayerOrder.windowID(-1))
        XCTAssertNil(GameLayerOrder.windowID(0))
        XCTAssertNil(GameLayerOrder.windowID(Int(UInt32.max) + 1))
        XCTAssertEqual(GameLayerOrder.windowID(5491), 5491)
        for front in [true, false] {
            XCTAssertTrue(GameLayerOrder.needsOrder(front: front, layer: nil, above: []))
            XCTAssertTrue(GameLayerOrder.needsOrder(front: front, layer: nil, above: [7, 8]))
            XCTAssertTrue(GameLayerOrder.needsOrder(front: front, layer: 5, above: [7, 8]))
            XCTAssertFalse(GameLayerOrder.needsOrder(front: front, layer: 8, above: [7, 8]))
        }
        // Oyun ön plandayken katmanla oyun arasında başka pencere olabilir; değilken katman hemen önünde durur.
        XCTAssertFalse(GameLayerOrder.needsOrder(front: true, layer: 7, above: [7, 8]))
        XCTAssertTrue(GameLayerOrder.needsOrder(front: false, layer: 7, above: [7, 8]))
    }

    func testMisplacedLayerIsNoticed() throws {
        for item in try fixture().place {
            XCTAssertEqual(GameLayerOrder.inPlace(layer: Self.rect(item.layer), target: Self.rect(item.target)), item.expect, item.name)
        }
    }

    func testLogSaysWhyTheLayerIsNotVisible() throws {
        for item in try fixture().lines { XCTAssertEqual(item.state.value.line, item.line) }
        var log = GameLayerLog()
        for item in try fixture().log {
            XCTAssertEqual(log.next(item.state.value, now: item.at), item.written ? item.state.value.line : nil, "\(item.at)")
        }
        log.reset()
        XCTAssertNotNil(log.next(GameLayerState(reason: .nothing), now: 40_001))
    }

    func testSessionLineSaysWhereTheSubtitlesAre() throws {
        for item in try fixture().output {
            var settings = UserSettings()
            settings.output = item.output
            settings.inPlaceOverGameWindow = item.over
            XCTAssertEqual(SubtitleLog.outputSummary(settings), item.line)
        }
    }
}
