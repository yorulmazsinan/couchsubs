// SPDX-License-Identifier: AGPL-3.0-only

import CoreGraphics
import Foundation
import XCTest
@testable import CouchSubsCore

/// #1862 (CS-XHEUAW, Android beta.137, karanlık oda): elde duran GTA 6 telefonunun çevirisi birkaç saniyede bir gidip
/// geliyordu; arama telefonu buluyor ama kısa ölçüyor, başka yerdeymiş gibi sayılıp kapatılıyordu. Ortak deneme dosyası
/// Fixtures/phone-measure.json (Windows PhoneMeasureTests.cs, Android PhoneMeasureTest.kt aynı durumları koşar).
final class PhoneMeasureTests: XCTestCase {
    private func vectors() throws -> [String: Any] {
        let url = Bundle.module.url(forResource: "Fixtures", withExtension: nil)!.appendingPathComponent("phone-measure.json")
        return try JSONSerialization.jsonObject(with: Data(contentsOf: url)) as! [String: Any]
    }

    private static func doubles(_ value: Any?) -> [Double] { (value as! [NSNumber]).map(\.doubleValue) }
    private static func pose(_ value: Any?) -> GamePhoneGeometry.Pose? {
        guard let v = value as? [NSNumber] else { return nil }
        return GamePhoneGeometry.Pose(topX: v[0].doubleValue, topY: v[1].doubleValue, bottomX: v[2].doubleValue, bottomY: v[3].doubleValue)
    }
    private static let likenesses: [String: PhoneScene.Likeness] = ["different": .different, "same": .same, "certain": .certain]

    func testShortMeasureIsInsideThePhone() throws {
        for item in try vectors()["within"] as! [[String: Any]] {
            XCTAssertEqual(GamePhoneGeometry.within(Self.pose(item["inner"])!, Self.pose(item["outer"])!), item["within"] as! Bool,
                           item["name"] as! String)
        }
    }

    func testSceneLikeness() throws {
        let vectors = try vectors()
        let scenes = (vectors["scenes"] as! [String: Any]).mapValues { Self.doubles($0) }
        for item in vectors["likeness"] as! [[String: Any]] {
            let name = item["name"] as! String
            let recorded = scenes[item["recorded"] as! String]!, current = scenes[item["current"] as! String]!
            XCTAssertEqual(PhoneScene.likeness(recorded, current), Self.likenesses[item["likeness"] as! String], name)
            XCTAssertEqual(PhoneScene.same(recorded, current), item["likeness"] as! String != "different", name)
            XCTAssertEqual(PhoneScene.correlation(recorded, current), (item["correlation"] as! NSNumber).doubleValue, accuracy: 0.001, name)
        }
    }

    /// İzleyici: kısa ölçü telefonu kapatmaz ve yerini bozmaz, telefon indirilince her zamanki sürede kapanır.
    func testShortMeasureNeverClosesAPhoneStandingStill() throws {
        for sequence in try vectors()["sequences"] as! [[String: Any]] {
            let name = sequence["name"] as! String
            var next: (pose: GamePhoneGeometry.Pose, strict: Bool)?
            let tracker = GamePhoneTracker(sight: { _ in next }, scenes: true)
            var log: [String] = []
            tracker.onLog = { log.append($0) }
            var opened: Int?, closed: Int?, reopened: Int?, gone: Bool?
            var last: GamePhoneGeometry.Pose?
            for (index, sample) in (sequence["samples"] as! [[String: Any]]).enumerated() {
                let frame = try GamePhoneFirstSightingTests.load(sample["frame"] as! String, "none",
                                                                 cover: (sample["cover"] as? [NSNumber])?.map(\.doubleValue))
                next = Self.pose(sample["pose"]).map { ($0, sample["strict"] as? Bool ?? true) }
                last = tracker.sample(frame, now: (sample["t"] as! NSNumber).intValue).pose
                if last != nil {
                    if opened == nil { opened = index } else if closed != nil, reopened == nil { reopened = index }
                } else if opened != nil, closed == nil {
                    closed = index
                    gone = tracker.gone
                }
            }
            XCTAssertEqual(opened, (sequence["opensAt"] as? NSNumber)?.intValue, "\(name): açılış \(log)")
            XCTAssertEqual(closed, (sequence["closesAt"] as? NSNumber)?.intValue, "\(name): kapanış \(log)")
            XCTAssertEqual(reopened, (sequence["reopensAt"] as? NSNumber)?.intValue, "\(name): yeniden açılış \(log)")
            if let expected = sequence["gone"] as? Bool { XCTAssertEqual(gone, expected, "\(name): gone") }
            XCTAssertEqual(last, Self.pose(sequence["pose"]), "\(name): gösterilen yer")
            for part in sequence["log"] as? [String] ?? [] {
                XCTAssertTrue(log.contains { $0.contains(part) }, "\(name): günlükte yok: \(part) \(log)")
            }
            for part in sequence["noLog"] as? [String] ?? [] {
                XCTAssertFalse(log.contains { $0.contains(part) }, "\(name): günlükte var: \(part) \(log)")
            }
        }
    }

    /// Altyazı hattının kendi takibi izleyiciyle aynı karara bağlı: telefonun satırları altyazıya sızmaz.
    @MainActor
    func testSubtitlePipelineKeepsThePhoneByItsScene() throws {
        let vectors = try vectors()
        let scenes = (vectors["scenes"] as! [String: Any]).mapValues { Self.doubles($0) }
        for sequence in vectors["keeper"] as! [[String: Any]] {
            let name = sequence["name"] as! String
            var keeper = PhoneSceneKeeper()
            var shown: ScreenPhoneCard.Handset?
            var misses = 0, t = 0, step = 0
            for item in sequence["steps"] as! [[String: Any]] {
                let found = Self.pose(item["found"]).map { ScreenPhoneCard.Handset(pose: $0, aspect: 16.0 / 9) }
                for _ in 0..<((item["repeat"] as? NSNumber)?.intValue ?? 1) {
                    let scene = keeper.observe(found: found?.pose, shown: shown?.pose, now: t, measure: { _ in scenes[item["scene"] as! String] })
                    shown = SubtitlePipeline.heldPhone(scene.misread ? shown : found, shown: shown, misses: &misses, glowing: scene.holds)
                    step += 1
                    XCTAssertEqual(shown != nil, item["open"] as! Bool, "\(name): \(step). arama")
                    XCTAssertEqual(shown?.pose, Self.pose(item["pose"]), "\(name): \(step). arama, yer")
                    t += GamePhoneTracker.intervalMs
                }
            }
        }
    }

    func testUnchangedPictureWaitsLongerBeforeAnEmptyReadingClearsIt() throws {
        for item in try vectors()["empties"] as! [[String: Any]] {
            XCTAssertEqual(PhoneSteady.emptyTurns((item["likeness"] as? String).flatMap { Self.likenesses[$0] }),
                           (item["turns"] as! NSNumber).intValue)
        }
    }

    func testCloseAndReopenLinesSayWhy() throws {
        let vectors = try vectors()
        func number(_ item: [String: Any], _ key: String) -> Double { (item[key] as! NSNumber).doubleValue }
        for item in vectors["closed"] as! [[String: Any]] {
            XCTAssertEqual(PhoneTrace.closed(afterMs: Int(number(item, "ms")), misses: Int(number(item, "misses")),
                                             strays: Int(number(item, "strays")), shift: number(item, "shift"),
                                             scene: (item["scene"] as? NSNumber)?.doubleValue), item["text"] as! String)
        }
        for item in vectors["reopened"] as! [[String: Any]] {
            XCTAssertEqual(PhoneTrace.reopened(afterMs: Int(number(item, "ms")), count: Int(number(item, "count"))), item["text"] as! String)
        }
        for item in vectors["misread"] as! [[String: Any]] {
            XCTAssertEqual(PhoneTrace.misread(number(item, "share")), item["text"] as! String)
        }
    }
}
