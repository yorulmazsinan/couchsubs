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
        let frame: [CGFloat]?, window: [CGFloat]?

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
            return state
        }
    }
    private struct Line: Decodable { let state: State, line: String }
    private struct Entry: Decodable { let at: Int, state: State, written: Bool }
    private struct Output: Decodable { let output: SubtitleOutput, over: Bool, line: String }
    private struct Fixture: Decodable { let front: [Front], covers: [Cover], lines: [Line], log: [Entry], output: [Output] }

    private func fixture() throws -> Fixture {
        let url = Bundle.module.url(forResource: "Fixtures", withExtension: nil)!.appendingPathComponent("game-layer.json")
        return try JSONDecoder().decode(Fixture.self, from: Data(contentsOf: url))
    }

    private func rect(_ sides: [CGFloat]) -> CGRect {
        CGRect(x: sides[0], y: sides[1], width: sides[2] - sides[0], height: sides[3] - sides[1])
    }

    func testLayerIsAlwaysOnTopOnlyWhileTheGameIsInFront() throws {
        for item in try fixture().front {
            XCTAssertEqual(GameLayerOrder.front(item.foreground, covers: item.covers, previous: item.previous), item.expect, item.name)
        }
        for item in try fixture().covers {
            XCTAssertEqual(GameLayerOrder.covers(game: rect(item.game), other: rect(item.other)), item.expect, item.name)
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
