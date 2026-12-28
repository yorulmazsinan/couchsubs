// SPDX-License-Identifier: AGPL-3.0-only

import CoreGraphics
import Foundation
import XCTest
@testable import CouchSubsCore

/// Otomatik ekran yazısı alanlarının yeri günlükte (`AutoAreaTrace`; CS-HHF85X). Ortak deneme dosyası
/// Fixtures/auto-area-trace.json; Windows (AutoAreaTraceTests.cs) ve Android (AutoAreaTraceTest.kt) aynı dosyayı okur.
@MainActor
final class AutoAreaTraceTests: XCTestCase {
    private struct Vectors: Decodable {
        struct Area: Decodable { let region: [Double]; let left: Int }
        struct Places: Decodable { let areas: [Area]; let rejected: Int; let text: String }
        struct Line: Decodable { let text: String; let box: [Double] }
        struct Cut: Decodable { let name: String; let region: [Double]; let lines: [Line]; let line: String? }
        struct Reject: Decodable { let region: [Double]; let ages: [Int]; let line: String? }
        struct Left: Decodable { let name: String; let region: [Double]; let rejected: [[Int]]; let count: Int }
        let places: [Places]
        let cuts: [Cut]
        let rejects: [Reject]
        let left: [Left]
    }

    private static func region(_ v: [Double]) -> CropRegion { CropRegion(top: v[1], bottom: v[3], left: v[0], right: v[2]) }

    func testFixture() throws {
        let url = Bundle.module.url(forResource: "Fixtures", withExtension: nil)!.appendingPathComponent("auto-area-trace.json")
        let vectors = try JSONDecoder().decode(Vectors.self, from: Data(contentsOf: url))
        for item in vectors.places {
            let places = item.areas.map { AutoAreaTrace.Place(region: Self.region($0.region), left: $0.left) }
            XCTAssertEqual(AutoAreaTrace.places(places, rejected: item.rejected), item.text)
        }
        for item in vectors.cuts {
            let lines = item.lines.map { TextLine($0.text, box: TextBox(left: $0.box[0], top: $0.box[1], right: $0.box[2], bottom: $0.box[3])) }
            XCTAssertEqual(AutoAreaTrace.cutLine(Self.region(item.region), lines: lines), item.line, item.name)
        }
        for item in vectors.rejects { XCTAssertEqual(AutoAreaTrace.rejectLine(Self.region(item.region), ages: item.ages), item.line) }
        for item in vectors.left {
            XCTAssertEqual(AutoAreaTrace.leftRejected(Self.region(item.region)) { item.rejected.contains([$0, $1]) }, item.count, item.name)
        }
    }

    func testAreaLineIsWrittenAgainOnlyWhenRejectedTilesAppearOnTheLeft() {
        var log = AutoAreaLog()
        let card = CropRegion(top: 0.36, bottom: 0.61, left: 0.59, right: 0.84), moved = CropRegion(top: 0.4, bottom: 0.61, left: 0.59, right: 0.84)
        XCTAssertEqual(log.line(count: 1, menu: false, map: false, now: 0, places: [.init(region: card)]),
                       "otomatik ekran yazısı: 1 alan (x 0,59-0,84 y 0,36-0,61)")
        XCTAssertNil(log.line(count: 1, menu: false, map: false, now: 9_000, places: [.init(region: moved)]))
        XCTAssertEqual(log.line(count: 1, menu: false, map: false, now: 10_000, places: [.init(region: card, left: 3)], rejected: 5),
                       "otomatik ekran yazısı: 1 alan (x 0,59-0,84 y 0,36-0,61, solda 3 ret), reddedilmiş karo 5")
    }

    /// Gerçek karelerle: kart değiştikten 300 ms sonra gelen ret günlüğe yazılıyor.
    func testLateRejectIsLogged() throws {
        let frames = try ["dimez", "casa"].map {
            try XCTUnwrap(RealFrameTests.load(FrameReplayTests.directory.appendingPathComponent("gta6-1717-kart-\($0).jpg")))
        }
        let detector = ScreenTextDetector()
        var log: [String] = []
        detector.onLog = { log.append($0) }
        var card: [String] = []
        for now in stride(from: 0, through: 2_500, by: 100) {
            detector.sample(frames[now <= 1_500 ? 0 : 1], now: now, excluded: [CropRegion(top: 0.72, bottom: 0.97, left: 0.14, right: 0.86)])
            if now == 1_500 { card = detector.areas.filter { $0.region.left > 0.4 && $0.region.right < 0.9 && $0.region.bottom < 0.7 }.map(\.id) }
            if now == 1_800 { card.forEach { detector.reject($0) } }
        }
        XCTAssertFalse(card.isEmpty)
        XCTAssertTrue(log.contains { $0.hasPrefix("otomatik alan x ") && $0.contains("reddedildi, son 1 sn'de değişen karo") }, log.joined(separator: "\n"))
        XCTAssertTrue(log.contains { $0.hasPrefix("otomatik ekran yazısı: ") && $0.contains(" alan (x 0,") }, log.joined(separator: "\n"))
    }
}
