// SPDX-License-Identifier: AGPL-3.0-only

#if canImport(CoreGraphics)
import CoreGraphics
#endif
@testable import CouchSubsCore
import Foundation
import XCTest

/// Görev satırı ilk okunuşundan altyazıdan ayrıdır; yarım ve bozuk okunuşları yeni altyazı olmaz (GitHub #1978). Kurallar
/// ortak deneme dosyasından (Fixtures/mission-reads.json; Windows MissionReadsTests.cs ve Android MissionReadsTest.kt aynı
/// dosyayı okur).
final class MissionReadsTests: XCTestCase {
    private struct Vectors: Decodable {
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
            let mission: Bool?
            let requested: [String]
            let steps: [Step]
        }
        struct Box: Decodable {
            let reads: [String]
            let shown: [String]
        }
        struct Opens: Decodable {
            let text: String
            let opens: Bool
        }
        let sequences: [Sequence]
        let box: [Box]
        let opens: [Opens]
    }

    private func vectors() throws -> Vectors {
        let url = Bundle.module.url(forResource: "Fixtures", withExtension: nil)!.appendingPathComponent("mission-reads.json")
        return try JSONDecoder().decode(Vectors.self, from: Data(contentsOf: url))
    }

    func testObjectiveShape() throws {
        for vector in try vectors().opens {
            XCTAssertEqual(MissionLine.opensObjective(vector.text), vector.opens, vector.text)
        }
    }

    func testBoxOnlyMovesToFullerReads() throws {
        for vector in try vectors().box {
            var shown: [String] = []
            for read in vector.reads where read != shown.last {
                if MissionLine.updates(shown: shown.last ?? "", read: read) { shown.append(read) }
            }
            XCTAssertEqual(shown, vector.shown)
        }
    }

    #if canImport(CoreGraphics)
    /// Aynı okumalar görev kutusunun okuyucusundan (`RegionWatcher`) geçer: her okunuş yedi kez okunur (kararlı; benzer yeni görev `holdLimit` tur bekler), satır boyu
    /// oynar (aynı yazı dünya yazısı sayılıp atılmamalı). Yalnız gösterilenler için çeviri istenir.
    @MainActor
    func testBoxThroughTheWatcher() async throws {
        for vector in try vectors().box {
            let reader = StepReader()
            let translator = StepTranslator()
            var time = 0
            let watcher = RegionWatcher(reader: reader, translator: translator, server: StepRegions(), clock: { time })
            let area = ExtraArea(id: MissionLine.areaId, name: "Mission", region: CropRegion(top: 0.93, bottom: 0.98, left: 0.35, right: 0.65),
                                 auto: true)
            for (index, read) in vector.reads.enumerated() {
                let height = index % 2 == 0 ? 0.5 : 0.7
                reader.reading = Reading(lines: [TextLine(read, box: TextBox(left: 0.1, top: 0.2, right: 0.9, bottom: 0.2 + height))])
                for pass in 0..<7 {
                    await watcher.pass(Self.shade(UInt8(40 + (index * 7 + pass) % 5 * 45)), areas: [area])
                    time += 500
                }
            }
            XCTAssertEqual(translator.requested, vector.shown)
        }
    }

    private static func shade(_ value: UInt8) -> CGImage {
        let context = CGContext(data: nil, width: 640, height: 360, bitsPerComponent: 8, bytesPerRow: 0,
                                space: CGColorSpaceCreateDeviceGray(), bitmapInfo: CGImageAlphaInfo.none.rawValue)!
        context.setFillColor(gray: CGFloat(value) / 255, alpha: 1)
        context.fill(CGRect(x: 0, y: 0, width: 640, height: 360))
        return context.makeImage()!
    }

    /// Günlükteki sıralar hattan geçer: her adımdaki satırlar bir sonraki adıma dek 100 ms arayla okunur. Görev altyazının
    /// yankısı da sayılmaz (`SubtitleEcho` görev kutusunun okumasından atardı).
    @MainActor
    func testSequencesThroughThePipeline() async throws {
        let image = CGContext(data: nil, width: 64, height: 64, bitsPerComponent: 8, bytesPerRow: 0,
            space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!.makeImage()!
        for sequence in try vectors().sequences {
            var time = 0
            let reader = StepReader()
            let translator = StepTranslator()
            let pipeline = SubtitlePipeline(reader: reader, translator: translator, server: StepSender(), clock: { time })
            pipeline.packWait = 0
            pipeline.cleanWait = 0
            let echo = SubtitleEcho(clock: { time })
            pipeline.echo = echo
            var regions: [CropRegion?] = []
            pipeline.onMissionChanged = { regions.append($0) }
            let end = sequence.steps.last!.at + 6000
            while time < end {
                let step = sequence.steps.last { $0.at <= time }
                reader.reading = Reading(lines: (step?.lines ?? []).map {
                    TextLine($0.text, box: TextBox(left: $0.box[0], top: $0.box[1], right: $0.box[2], bottom: $0.box[3]))
                })
                await pipeline.process(image, region: CropRegion(top: 0, bottom: 1, left: 0, right: 1))
                await pipeline.waitForTranslations()
                if sequence.mission == true {
                    for line in reader.reading.lines where line.box!.top > 0.94 {
                        XCTAssertFalse(echo.isEcho(line.text), "\(sequence.name): \(line.text)")
                    }
                }
                time += 100
            }
            XCTAssertEqual(translator.requested, sequence.requested, sequence.name)
            if let mission = sequence.mission {
                XCTAssertEqual(regions.contains { $0 != nil }, mission, sequence.name)
                // Görev kalkınca bölgesi de kalkar.
                XCTAssertNil(regions.last ?? nil, sequence.name)
            }
        }
    }
    #endif
}

#if canImport(CoreGraphics)
private final class StepReader: TextReader, @unchecked Sendable {
    var reading = Reading.empty
    func read(_ image: CGImage) throws -> String { reading.text }
    func readLines(_ image: CGImage, deep: Bool) throws -> Reading { reading }
}
private final class StepSender: SubtitleSending {
    func sendSubtitle(_ text: String, durationMs: Int, box: TextBox?, replaces: Bool) {}
    func clear() {}
}
private final class StepRegions: RegionSending {
    func sendRegion(id: String, text: String, box: TextBox?, lineHeight: Double?) {}
    func clearRegions() {}
}
private final class StepTranslator: TextTranslator {
    var requested: [String] = []
    func translate(_ text: String) async throws -> String {
        requested.append(text)
        return "Çeviri \(requested.count) hazır"
    }
}
#endif
