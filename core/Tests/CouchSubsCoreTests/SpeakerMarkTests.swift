// SPDX-License-Identifier: AGPL-3.0-only

@testable import CouchSubsCore
import Foundation
import XCTest

/// Satır başındaki konuşma işaretinin okunuşu ("II Let's go.") atılır, aynı repliğin iki okunuşu (işaretli/işaretsiz,
/// adlı/adsız) birbirinin yerine geçip TV'de sürekli yeniden çizilmez (GitHub #1443, GTA 6). Kurallar ortak deneme
/// dosyasından (Fixtures/speaker-mark.json; Windows SpeakerMarkTests.cs ve Android SpeakerMarkTest.kt aynı dosyayı okur).
final class SpeakerMarkTests: XCTestCase {
    private struct Vectors: Decodable {
        struct Pair: Decodable { let `in`: String; let out: String }
        struct Pool: Decodable { let text: String; let accepts: Bool }
        struct Stabilizer: Decodable { let name: String; let reads: [String]; let actions: [String] }
        let clean: [Pair]
        let joined: [Pair]
        let pool: [Pool]
        let stabilizer: [Stabilizer]
    }

    private func vectors() throws -> Vectors {
        let url = Bundle.module.url(forResource: "Fixtures", withExtension: nil)!.appendingPathComponent("speaker-mark.json")
        return try JSONDecoder().decode(Vectors.self, from: Data(contentsOf: url))
    }

    func testCleanDropsLeadingMark() throws {
        for vector in try vectors().clean { XCTAssertEqual(OcrNoise.clean(vector.in), vector.out, vector.in) }
    }

    func testJoinedRowDropsLeadingMark() throws {
        for vector in try vectors().joined { XCTAssertEqual(OcrNoise.withoutLeadingMark(vector.in), vector.out, vector.in) }
    }

    func testJoiningRowsKeepsMarkOutOfSentence() {
        let reading = Reading(lines: [TextLine("II", box: TextBox(left: 0.10, top: 0.80, right: 0.12, bottom: 0.85)),
                                      TextLine("Let's go.", box: TextBox(left: 0.13, top: 0.80, right: 0.30, bottom: 0.85))])
        XCTAssertEqual(reading.withoutOcrNoise().joiningRows().withoutLeadingMarks().lines.map(\.text), ["Let's go."])
    }

    func testPoolRejectsMarkedLine() throws {
        for vector in try vectors().pool { XCTAssertEqual(LinePool.accepts(vector.text), vector.accepts, vector.text) }
    }

    func testVariantsDoNotReplaceEachOther() throws {
        for vector in try vectors().stabilizer {
            var time = 0
            var stabilizer = SubtitleStabilizer(clock: { time })
            var actions: [String] = []
            for read in vector.reads {
                switch stabilizer.feed(read) {
                case .translate(let text): actions.append("translate: \(text)")
                case .restore(let text): actions.append("restore: \(text)")
                case .clear: actions.append("clear: ")
                case .none: break
                }
                time += 100
            }
            XCTAssertEqual(actions, vector.actions, vector.name)
        }
    }
}
