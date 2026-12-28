// SPDX-License-Identifier: AGPL-3.0-only

#if canImport(CoreGraphics)
import CoreGraphics
#endif
@testable import CouchSubsCore
import Foundation
import XCTest

/// Az önce gösterilen satırın sonuna kırıntı okunmuş hali yeni satır sayılmaz (GitHub #1978). Kurallar ortak deneme
/// dosyasından (Fixtures/reread-crumb.json; Windows RereadCrumbTests.cs ve Android RereadCrumbTest.kt aynı dosyayı okur).
final class RereadCrumbTests: XCTestCase {
    private struct Vectors: Decodable {
        struct Case: Decodable {
            let name: String
            let shown: [String]
            let after: Int
            let read: String
            let crumb: Bool
            let english: Bool?
        }
        struct Line: Decodable {
            let text: String
            let box: [Double]
        }
        struct Step: Decodable {
            let at: Int
            let lines: [Line]
        }
        struct Sequence: Decodable {
            let name: String
            let requested: [String]
            let steps: [Step]
        }
        let cases: [Case]
        let sequences: [Sequence]
    }

    private func vectors() throws -> Vectors {
        let url = Bundle.module.url(forResource: "Fixtures", withExtension: nil)!.appendingPathComponent("reread-crumb.json")
        return try JSONDecoder().decode(Vectors.self, from: Data(contentsOf: url))
    }

    func testSharedCases() throws {
        for vector in try vectors().cases {
            var time = 0
            var stabilizer = SubtitleStabilizer(english: vector.english ?? true, clock: { time })
            for line in vector.shown {
                time += 500
                _ = stabilizer.feed(line)
                _ = stabilizer.feed(line)
            }
            time += vector.after
            XCTAssertEqual(stabilizer.hasRereadCrumb(vector.read), vector.crumb, vector.name)
        }
    }

    func testLastTokenIsDropped() {
        let place = TextBox(left: 0.3, top: 0.8, right: 0.7, bottom: 0.84), below = TextBox(left: 0.4, top: 0.86, right: 0.6, bottom: 0.9)
        XCTAssertEqual(Reading(lines: [TextLine("Get down! 71", box: place)]).withoutLastToken(),
                       Reading(lines: [TextLine("Get down!", box: place)]))
        XCTAssertEqual(Reading(lines: [TextLine("Get down!", box: place), TextLine("71", box: below)]).withoutLastToken(),
                       Reading(lines: [TextLine("Get down!", box: place)]))
        XCTAssertEqual(Reading.empty.withoutLastToken(), .empty)
    }

    #if canImport(CoreGraphics)
    /// Günlükteki sıralar hattan geçer: her adımdaki satırlar bir sonraki adıma dek 100 ms arayla okunur.
    @MainActor
    func testSequencesThroughThePipeline() async throws {
        let image = CGContext(data: nil, width: 64, height: 64, bitsPerComponent: 8, bytesPerRow: 0,
            space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!.makeImage()!
        for sequence in try vectors().sequences {
            for hold in [false, true] {
                var time = 0
                let reader = CrumbReader()
                let translator = CrumbTranslator()
                let pipeline = SubtitlePipeline(reader: reader, translator: translator, server: CrumbSender(), clock: { time })
                pipeline.holdReadings = hold
                while time < sequence.steps.last!.at + 2000 {
                    let step = sequence.steps.last { $0.at <= time }
                    reader.reading = Reading(lines: (step?.lines ?? []).map {
                        TextLine($0.text, box: TextBox(left: $0.box[0], top: $0.box[1], right: $0.box[2], bottom: $0.box[3]))
                    })
                    await pipeline.process(image, region: CropRegion(top: 0, bottom: 1, left: 0, right: 1))
                    await pipeline.waitForTranslations()
                    time += 100
                }
                XCTAssertEqual(translator.requested, sequence.requested, "\(sequence.name), bekletme \(hold)")
            }
        }
    }
    #endif
}

#if canImport(CoreGraphics)
private final class CrumbReader: TextReader, @unchecked Sendable {
    var reading = Reading.empty
    func read(_ image: CGImage) throws -> String { reading.text }
    func readLines(_ image: CGImage, deep: Bool) throws -> Reading { reading }
}
private final class CrumbSender: SubtitleSending {
    func sendSubtitle(_ text: String, durationMs: Int, box: TextBox?, replaces: Bool) {}
    func clear() {}
}
private final class CrumbTranslator: TextTranslator {
    var requested: [String] = []
    func translate(_ text: String) async throws -> String {
        requested.append(text)
        return "TR: " + text
    }
}
#endif
