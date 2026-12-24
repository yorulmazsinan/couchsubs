// SPDX-License-Identifier: AGPL-3.0-only

import CoreGraphics
import Foundation
import XCTest
@testable import CouchSubsCore

/// Okunan pencerede oyunun görüntü alanı (`WindowPicture`, CS-BZR3ZC); ortak deneme dosyası window-picture.json (Windows
/// WindowPictureTests.cs). Desenler iki platformda aynı kurala göre üretilir.
final class WindowPictureTests: XCTestCase {
    private struct Step: Decodable {
        let size: [Int], game: [Int], moves: Bool, panel: Int, numbers: [Int]?, samples: Int, expect: [Int]?
    }
    private struct Scenario: Decodable { let name: String; let steps: [Step] }
    private struct Line: Decodable { let text: String; let box: [Double]?; let kept: Bool }
    private struct Area: Decodable { let left: Double, top: Double, right: Double, bottom: Double }
    private struct Inside: Decodable { let picture: [Int]; let area: Area; let lines: [Line] }
    private struct Fixture: Decodable { let scenarios: [Scenario]; let inside: Inside }

    private func fixture() throws -> Fixture {
        let url = Bundle.module.url(forResource: "Fixtures", withExtension: nil)!.appendingPathComponent("window-picture.json")
        return try JSONDecoder().decode(Fixture.self, from: Data(contentsOf: url))
    }

    private let width = WindowPicture.columns * WindowPicture.samples, height = WindowPicture.rows * WindowPicture.samples

    private func holds(_ cells: [Int]?, _ column: Int, _ row: Int) -> Bool {
        guard let cells else { return false }
        return column >= cells[0] && row >= cells[1] && column < cells[2] && row < cells[3]
    }

    private func points(_ step: Step, beat: Int, clock: Int) -> [UInt8] {
        var points = [UInt8](repeating: 0, count: width * height)
        for y in 0..<height {
            for x in 0..<width {
                let column = x / WindowPicture.samples, row = y / WindowPicture.samples
                let value: Int
                if holds(step.game, column, row) {
                    value = (x * 7 + y * 13 + beat * 97) % 200 + 20
                } else if holds(step.numbers, column, row) {
                    value = (x * 11 + y * 5 + clock * 71) % 180 + 30
                } else {
                    value = (x * 5 + y * 3 + step.panel * 60) % 120 + 60
                }
                points[y * width + x] = UInt8(value)
            }
        }
        return points
    }

    private func region(_ cells: [Int]?) -> CropRegion? {
        cells.map {
            CropRegion(top: Double($0[1]) / Double(WindowPicture.rows), bottom: Double($0[3]) / Double(WindowPicture.rows),
                       left: Double($0[0]) / Double(WindowPicture.columns), right: Double($0[2]) / Double(WindowPicture.columns))
        }
    }

    func testSharedScenarios() throws {
        for scenario in try fixture().scenarios {
            let picture = WindowPicture()
            var clock = 0, beat = 0
            for (number, step) in scenario.steps.enumerated() {
                var found: CropRegion?
                for _ in 0..<step.samples {
                    clock += 1
                    if step.moves { beat += 1 }
                    found = picture.observe(points: points(step, beat: beat, clock: clock), width: step.size[0], height: step.size[1],
                                            now: clock * WindowPicture.sampleIntervalMs)
                }
                XCTAssertEqual(found, region(step.expect), "\(scenario.name), adım \(number)")
                XCTAssertEqual(picture.region, found)
            }
        }
    }

    func testLinesOutsideThePictureAreDropped() throws {
        let data = try fixture().inside
        let area = CropRegion(top: data.area.top, bottom: data.area.bottom, left: data.area.left, right: data.area.right)
        let reading = Reading(lines: data.lines.map { line in
            TextLine(line.text, box: line.box.map { TextBox(left: $0[0], top: $0[1], right: $0[2], bottom: $0[3]) })
        })
        let inside = WindowPicture.inside(reading, region: area, picture: region(data.picture))
        XCTAssertEqual(inside.kept.lines.map(\.text), data.lines.filter(\.kept).map(\.text))
        XCTAssertEqual(inside.dropped, data.lines.filter { !$0.kept }.count)
        // Yer bilinmiyorsa okuma olduğu gibi kalır.
        XCTAssertEqual(WindowPicture.inside(reading, region: area, picture: nil).kept.lines.count, reading.lines.count)
        XCTAssertTrue(WindowPicture.outside(nil).isEmpty)
    }

    /// Gerçek kareden örnekleme: pencere paneli ve oynayan görüntü, saniyede 10 kareyle (örnek 250 ms'de bir).
    func testFindsThePictureFromFrames() throws {
        let picture = WindowPicture()
        var log: [String] = []
        picture.onLog = { log.append($0) }
        var found: CropRegion?
        for i in 0..<25 { found = picture.observe(window(i), now: i * 100) }
        let region = try XCTUnwrap(found)
        XCTAssertTrue((0.01...0.05).contains(region.left), "\(region)")
        XCTAssertTrue((0.75...0.79).contains(region.right), "\(region)")
        XCTAssertTrue((0.08...0.12).contains(region.top), "\(region)")
        XCTAssertTrue((0.76...0.80).contains(region.bottom), "\(region)")
        XCTAssertEqual(log.count, 1)
        // Yeni oturum aynı pencerede: ilk karede hatırlanır.
        picture.restart()
        XCTAssertNil(picture.region)
        XCTAssertEqual(picture.observe(window(24), now: 60_000), region)
        XCTAssertEqual(log.count, 2)
    }

    /// 1600x992 pencere: 1186x667 görüntü (40, 100), kalanı sabit panel.
    private func window(_ beat: Int) -> CGImage {
        let width = 1600, height = 992
        var bytes = [UInt8](repeating: 255, count: width * height * 4)
        for y in 0..<height {
            for x in 0..<width {
                let game = x >= 40 && x < 1226 && y >= 100 && y < 767
                let value = UInt8(game ? ((x / 40 + y / 40) * 37 + beat * 45) % 256 : (x / 90 + y / 30) % 2 == 0 ? 40 : 70)
                let p = (y * width + x) * 4
                (bytes[p], bytes[p + 1], bytes[p + 2]) = (value, value, value)
            }
        }
        let provider = CGDataProvider(data: Data(bytes) as CFData)!
        return CGImage(width: width, height: height, bitsPerComponent: 8, bitsPerPixel: 32, bytesPerRow: width * 4,
                       space: CGColorSpace(name: CGColorSpace.sRGB)!,
                       bitmapInfo: CGBitmapInfo(rawValue: CGImageAlphaInfo.premultipliedLast.rawValue | CGBitmapInfo.byteOrder32Big.rawValue),
                       provider: provider, decode: nil, shouldInterpolate: false, intent: .defaultIntent)!
    }
}
