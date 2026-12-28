// SPDX-License-Identifier: AGPL-3.0-only

import CoreGraphics
import Foundation
import XCTest
@testable import CouchSubsCore

/// Kendi ek alanın kenarını aşan yazı bütün olarak bir kez okunur (`OwnAreas`; CS-HHF85X, CS-226Y95). Ortak deneme dosyası
/// Fixtures/own-areas.json; gerçek kareler testdata/frames, okumaları testdata/frames/ocr/screen. Windows (OwnAreaTests.cs)
/// ve Android (OwnAreaTest.kt) aynı dosyaları okur.
@MainActor
final class OwnAreaTests: XCTestCase {
    private struct Vectors: Decodable {
        struct Split: Decodable {
            let name: String; let owns: [[Double]]; let held: Bool?; let clipped: [Int]?; let lines: [[Double]]
            let cut: [Int]; let inside: [Int]
        }
        struct Step: Decodable {
            let at: Int; let read: [[Double]]?; let rendered: [[Double]]?; let reject: Bool?; let gone: Bool?
            /// Kendi alanın bıraktığı kutular: çevirisi çizilenler ve çizilmesi beklenenler.
            let drawn: Int; let waiting: Int
        }
        struct Life: Decodable { let name: String; let own: [Double]; let steps: [Step] }
        struct Frame: Decodable {
            let name: String; let frame: String; let own: [Double]; let whole: [String]; let ownKeeps: [String]
            /// Öteki alanlarda yerinde kalan yazılar.
            let others: [String]?
        }
        struct Summary: Decodable { let areas: [Named]; let line: String? }
        struct Named: Decodable { let id: String; let name: String; let region: [Double] }
        let splits: [Split]
        let lives: [Life]
        let frames: [Frame]
        let summaries: [Summary]
    }

    private struct Recorded: Decodable {
        struct Line: Decodable { let text: String; let box: [Double]?; let confidence: Double? }
        let lines: [Line]
    }

    private static func box(_ v: [Double]) -> TextBox { TextBox(left: v[0], top: v[1], right: v[2], bottom: v[3]) }
    private static func region(_ v: [Double]) -> CropRegion { CropRegion(top: v[1], bottom: v[3], left: v[0], right: v[2]) }

    private func vectors() throws -> Vectors {
        let url = Bundle.module.url(forResource: "Fixtures", withExtension: nil)!.appendingPathComponent("own-areas.json")
        return try JSONDecoder().decode(Vectors.self, from: Data(contentsOf: url))
    }

    func testSplit() throws {
        for item in try vectors().splits {
            let split = OwnAreas.split(item.lines.map { $0.isEmpty ? nil : Self.box($0) }, owns: item.owns.map(Self.region),
                                       clipped: Set(item.clipped ?? []), held: item.held ?? false)
            XCTAssertEqual(split.cut, item.cut, item.name)
            XCTAssertEqual(split.inside, item.inside, item.name)
        }
    }

    func testLife() throws {
        for life in try vectors().lives {
            var yield = OwnAreaYield()
            for step in life.steps {
                if step.gone != true {
                    if let read = step.read { yield.read("auto-1", boxes: read.map(Self.box), now: step.at) }
                    if step.reject == true { yield.reject("auto-1", now: step.at) }
                    yield.offered("auto-1", rendered: (step.rendered ?? []).map(Self.box), now: step.at)
                }
                yield.expire(now: step.at)
                let taken = yield.taken(in: Self.region(life.own), now: step.at)
                XCTAssertEqual(taken.drawn.count, step.drawn, "\(life.name) \(step.at)")
                XCTAssertEqual(taken.waiting.count, step.waiting, "\(life.name) \(step.at)")
            }
        }
    }

    func testSummary() throws {
        for item in try vectors().summaries {
            XCTAssertEqual(OwnAreas.summary(item.areas.map { ExtraArea(id: $0.id, name: $0.name, region: Self.region($0.region)) }), item.line)
        }
    }

    // MARK: - Gerçek kare: dedektör ve izleyici birlikte

    /// Karenin kayıtlı okuması; alanın kenarında kalan satır gerçek okumadaki gibi kesilir (yatayda sığan harfleri kalır,
    /// dikeyde yarısından azı görünen satır okunmaz). Okunan alan kırpılmış karenin boyundan tanınır.
    private final class Reader: TextReader, @unchecked Sendable {
        let lines: [TextLine]
        var regions: [String: CropRegion] = [:]
        init(_ lines: [TextLine]) { self.lines = lines }
        static func size(_ image: CGImage) -> String { "\(image.width)x\(image.height)" }
        func read(_ image: CGImage) throws -> String { "" }
        func readLines(_ image: CGImage, deep: Bool) throws -> Reading {
            guard let r = regions[Self.size(image)] else { return Reading(lines: []) }
            let width = r.right - r.left, height = r.bottom - r.top
            return Reading(lines: lines.compactMap { line in
                let b = line.box!
                let left = max(b.left, r.left), right = min(b.right, r.right), top = max(b.top, r.top), bottom = min(b.bottom, r.bottom)
                guard right > left, bottom - top >= 0.5 * (b.bottom - b.top) else { return nil }
                let count = Double(line.text.count)
                let from = Int((count * (left - b.left) / (b.right - b.left)).rounded())
                let to = Int((count * (right - b.left) / (b.right - b.left)).rounded())
                let text = String(line.text.dropFirst(from).prefix(to - from)).trimmingCharacters(in: .whitespaces)
                guard !text.isEmpty else { return nil }
                return TextLine(text, box: TextBox(left: (left - r.left) / width, top: (top - r.top) / height,
                                                   right: (right - r.left) / width, bottom: (bottom - r.top) / height),
                                confidence: line.confidence)
            })
        }
    }

    /// Çeviri yerine sıra numarası döner ("satır 3"); kutunun kaynağı `sources`'tan okunur.
    private final class Translator: TextTranslator {
        var sources: [String] = []
        func translate(_ text: String) async throws -> String {
            sources.append(text)
            return "satır \(sources.count - 1)"
        }
        func source(_ item: ScreenTranslation.Item) -> String {
            let words = item.translation.split(whereSeparator: \.isWhitespace)
            var out: [String] = []
            for (i, word) in words.enumerated() where word.lowercased() == "satır" || word == "SATIR" { out.append(sources[Int(words[i + 1])!]) }
            return out.isEmpty ? item.translation : out.joined(separator: " ")
        }
    }

    private final class Server: RegionSending {
        /// Alanların ekrandaki kutuları.
        var shown: [String: [ScreenTranslation.Item]] = [:]
        func sendRegion(id: String, text: String, box: TextBox?, lineHeight: Double?) {
            sendRegion(id: id, text: text, box: box, lineHeight: lineHeight, icons: nil, blocks: nil)
        }
        func sendRegion(id: String, text: String, box: TextBox?, lineHeight: Double?, icons: [IconPlacement]?,
                        blocks: [ScreenTranslation.Item]?) {
            shown[id] = text.isEmpty ? nil : blocks
        }
        func clearRegions() { shown.removeAll() }
    }

    private struct Outcome {
        var shown: [String: [ScreenTranslation.Item]]
        var log: [String]
        var areas: [ExtraArea]
        /// Kutuların kaynak yazıları (alan kimliğiyle).
        var texts: [String: [String]]
        /// Kendi alanın kutusu bir başka alanın kutusunun üstünde.
        var overlaps: Bool {
            let others = shown.filter { $0.key != "own" }.flatMap { $0.value.map(\.box) }
            return (shown["own"] ?? []).contains { OwnAreas.covers(others, $0.box) }
        }
    }

    /// Kare `samples` kez (100 ms arayla) gelir; izleyici her 500 ms'de bir tur atar. `wired` false: eski davranış; kendi alan
    /// dedektörde yalnız dışlanır ve otomatik alanlarla birbirinden habersiz okunur (iki ayrı izleyici).
    private func run(_ name: String, own: CropRegion?, wired: Bool = true, samples: Int = 60,
                     allows: @escaping (ScreenTextKind) -> Bool = { _ in true }) async throws -> Outcome {
        let directory = FrameReplayTests.directory
        let image = try XCTUnwrap(RealFrameTests.load(directory.appendingPathComponent(name + ".jpg")))
        let recorded = try JSONDecoder().decode(Recorded.self, from: Data(contentsOf: directory.appendingPathComponent("ocr/screen/\(name).json")))
        let reader = Reader(recorded.lines.compactMap { line in line.box.map { TextLine(line.text, box: Self.box($0), confidence: line.confidence) } })
        let detector = ScreenTextDetector(), server = Server(), translator = Translator()
        var time = 0
        var log: [String] = []
        let watchers = (0..<(wired ? 1 : 2)).map { _ in
            let watcher = RegionWatcher(reader: reader, translator: translator, server: server, clock: { time })
            watcher.translatesUiCommands = true
            watcher.allows = allows
            watcher.onAutoRejected = { detector.reject($0, readAt: $1) }
            watcher.onLog = { log.append("\(time) \($0)") }
            return watcher
        }
        let subtitle = CropRegion(top: 0.72, bottom: 0.97, left: 0.14, right: 0.86)
        let mine = own.map { [ExtraArea(id: "own", name: "Bildirim", region: $0)] } ?? []
        for step in 0..<samples {
            time = step * ScreenTextDetector.sampleIntervalMs
            detector.sample(image, now: time, excluded: [subtitle] + (wired ? [] : mine.map(\.region)), owns: wired ? mine.map(\.region) : [])
            guard step % 5 == 0 else { continue }
            let areas = mine + detector.areas
            for area in areas { reader.regions[Reader.size(RegionCropper.crop(image, to: area.region))] = area.region }
            if wired {
                await watchers[0].pass(image, areas: areas)
            } else {
                await watchers[0].pass(image, areas: mine)
                await watchers[1].pass(image, areas: detector.areas)
            }
        }
        return Outcome(shown: server.shown, log: log, areas: detector.areas,
                       texts: server.shown.mapValues { $0.map(translator.source) })
    }

    private static let broken = "eski davranış: yazı kesik ya da iki kutu"

    /// Kartı kesen kendi alanla yazı bütün ve bir kez çizilir; yazı alanın tamamen içindeyse yalnız kendi alan okur. Eski
    /// davranışla (`run`, `wired: false`) aynı karelerde yazı kesiliyor ya da iki kutu üst üste çiziliyordu.
    func testRealFrames() async throws {
        for item in try vectors().frames {
            let name = "\(item.frame): \(item.name)"
            let own = Self.region(item.own)
            let now = try await run(item.frame, own: own)
            XCTAssertFalse(now.overlaps, "\(name) \(now.texts)")
            let others = now.texts.filter { $0.key != "own" }.flatMap(\.value)
            for text in item.whole {
                XCTAssertEqual(others.filter { $0 == text }.count, 1, "\(name) \(now.texts)")
            }
            for text in item.ownKeeps {
                XCTAssertEqual(now.texts["own"]?.filter { $0 == text }.count, 1, "\(name) \(now.texts)")
                XCTAssertFalse(others.contains(text), name)
            }
            for text in item.others ?? [] { XCTAssertTrue(others.contains(text), "\(name) \(now.texts)") }
            XCTAssertEqual(now.log.filter { $0.hasSuffix(OwnAreas.yieldLine("Bildirim")) }.count, item.whole.isEmpty ? 0 : 1, "\(name) \(now.log)")
            XCTAssertFalse(now.log.contains { $0.hasSuffix(OwnAreas.backLine("Bildirim")) }, name)
            guard !item.whole.isEmpty else { continue }
            let before = try await run(item.frame, own: own, wired: false)
            let cut = item.whole.contains { text in !before.texts.contains { $0.key != "own" && $0.value.contains(text) } }
            XCTAssertTrue(cut || before.overlaps, "\(Self.broken) \(name) \(before.texts)")
        }
    }

    /// Ayarlar'da kapalı tür: otomatik alan yazıyı çizmez, kendi alan eskisi gibi okur.
    func testClosedKindsLeaveTheOwnAreaAlone() async throws {
        let own = CropRegion(top: 0.44, bottom: 0.70, left: 0.65, right: 0.90)
        let closed = try await run("gta6-1717-kart-casa", own: own, allows: { $0 == .phone })
        let before = try await run("gta6-1717-kart-casa", own: own, wired: false, allows: { $0 == .phone })
        XCTAssertEqual(closed.texts, before.texts)
        XCTAssertEqual(closed.texts["own"]?.count, 2, "\(closed.texts)")
        XCTAssertFalse(closed.log.contains { $0.hasSuffix(OwnAreas.yieldLine("Bildirim")) })
    }

    // MARK: - İzleyici tek başına

    private struct Failure: Error {}

    /// Bir kare, kendi alan ve yazıyı bütün okuyan otomatik alan.
    private struct Scene {
        var frame = "gta6-1717-kart-casa"
        var own = CropRegion(top: 0.44, bottom: 0.70, left: 0.65, right: 0.90)
        var auto = CropRegion(top: 0.306, bottom: 0.639, left: 0.5, right: 0.8125)
        var menu = false
        var allows: (ScreenTextKind) -> Bool = { _ in true }
    }

    /// Casa kartı (`scene` verilmezse), kartın sağ yarısında kendi alan; `offered`: otomatik alan bu turda önerildi mi (500
    /// ms'de bir tur).
    private func passes(_ count: Int, failsWhole: Bool = false, whole: String = "auto-1", scene: Scene = Scene(),
                        offered: (Int) -> Bool) async throws -> (server: Server, log: [String], own: [[String]]) {
        final class Failing: TextTranslator {
            let inner = Translator()
            var fails = false
            func translate(_ text: String) async throws -> String {
                if fails, text.hasPrefix("Yasmani") { throw Failure() }
                return try await inner.translate(text)
            }
        }
        let directory = FrameReplayTests.directory
        let image = try XCTUnwrap(RealFrameTests.load(directory.appendingPathComponent(scene.frame + ".jpg")))
        let recorded = try JSONDecoder().decode(Recorded.self, from: Data(contentsOf: directory.appendingPathComponent("ocr/screen/\(scene.frame).json")))
        let reader = Reader(recorded.lines.compactMap { line in line.box.map { TextLine(line.text, box: Self.box($0), confidence: line.confidence) } })
        let translator = Failing(), server = Server()
        translator.fails = failsWhole
        let own = ExtraArea(id: "own", name: "Bildirim", region: scene.own)
        var auto = ExtraArea(id: whole, name: ScreenTextDetector.areaName, region: scene.auto, auto: true)
        auto.menu = scene.menu
        for area in [own, auto] { reader.regions[Reader.size(RegionCropper.crop(image, to: area.region))] = area.region }
        var time = 0
        var log: [String] = [], shown: [[String]] = []
        let watcher = RegionWatcher(reader: reader, translator: translator, server: server, clock: { time })
        watcher.translatesUiCommands = scene.menu
        watcher.allows = scene.allows
        watcher.onLog = { log.append($0) }
        for turn in 0..<count {
            time = turn * 500
            await watcher.pass(image, areas: offered(turn) ? [own, auto] : [own])
            shown.append(server.shown["own"]?.map(translator.inner.source) ?? [])
        }
        return (server, log, shown)
    }

    /// Bütün yazıyı okuyan alan kalkınca kendi alan 1 sn sonra yeniden okur; arada gidip gelmez.
    func testOwnAreaReadsAgainOnceTheWholeTextIsGone() async throws {
        let (server, log, own) = try await passes(12) { $0 < 5 }
        XCTAssertTrue(own[..<7].allSatisfy(\.isEmpty), "\(own)")
        XCTAssertTrue(own[11].contains("a buffalo skull chain a safe here."), "\(own)")
        XCTAssertNil(server.shown["auto-1"])
        XCTAssertEqual(log.filter { $0 == OwnAreas.yieldLine("Bildirim") }.count, 1)
        XCTAssertEqual(log.filter { $0 == OwnAreas.backLine("Bildirim") }.count, 1)
    }

    /// Görev satırının alanı (`MissionLine.areaId`, #1978) kendi alanın kenarını aşsa da kendi alan yol vermez, okumayı sürdürür.
    func testOwnAreaDoesNotYieldToTheMissionLine() async throws {
        let (_, log, own) = try await passes(8, whole: MissionLine.areaId) { _ in true }
        let alone = try await passes(8) { _ in false }.own
        XCTAssertFalse(alone[7].isEmpty)
        XCTAssertEqual(own, alone)
        XCTAssertFalse(log.contains(OwnAreas.yieldLine("Bildirim")), "\(log)")
    }

    /// Haritanın tuş çubuğunu ortadan kesen kendi alan, dedektör menü durumunda (CS-M56QGJ): otomatik alan çubuğu bütün çizdiği
    /// sürece kendi alan yol verir. Türü seçen ayar iki yolda aynı olmalı: menüler kapalıyken çubuk yardım, açıkken menüdür.
    func testOwnAreaYieldsToTheMapButtonBarInMenuState() async throws {
        for (menus, help) in [(false, true), (true, false)] {
            let scene = Scene(frame: "gta6-harita-kart", own: CropRegion(top: 0.70, bottom: 0.97, left: 0.80, right: 0.90),
                              auto: CropRegion(top: 0.68, bottom: 0.98, left: 0.82, right: 0.99), menu: true,
                              allows: { $0 == .menu ? menus : $0 == .help ? help : $0 != .other })
            let (server, log, own) = try await passes(8, scene: scene) { _ in true }
            XCTAssertNotNil(server.shown["auto-1"], "menüler \(menus) \(log)")
            XCTAssertTrue(own[7].isEmpty, "menüler \(menus): \(own)")
            XCTAssertEqual(log.filter { $0 == OwnAreas.yieldLine("Bildirim") }.count, 1, "menüler \(menus) \(log)")
        }
        // İkisi de kapalı: otomatik alan çizmez, kendi alan okumayı sürdürür.
        let closed = Scene(frame: "gta6-harita-kart", own: CropRegion(top: 0.70, bottom: 0.97, left: 0.80, right: 0.90),
                           auto: CropRegion(top: 0.68, bottom: 0.98, left: 0.82, right: 0.99), menu: true,
                           allows: { ![.menu, .help, .other].contains($0) })
        let (server, log, own) = try await passes(8, scene: closed) { _ in true }
        XCTAssertNil(server.shown["auto-1"])
        XCTAssertFalse(own[7].isEmpty, "\(own)")
        XCTAssertFalse(log.contains(OwnAreas.yieldLine("Bildirim")), "\(log)")
    }

    /// Bütün yazı sonradan bulunuyor: kesik kutu bütün yazı çizilene dek yerinde kalır, çizilince aynı turda kalkar.
    func testTheCutBoxGivesWayWhenTheWholeTextIsDrawn() async throws {
        let (server, _, own) = try await passes(8) { $0 >= 3 }
        XCTAssertFalse(own[3].isEmpty, "\(own)")
        XCTAssertTrue(own[4].isEmpty, "\(own)")
        XCTAssertTrue(own[7].isEmpty, "\(own)")
        XCTAssertNotNil(server.shown["auto-1"])
    }

    /// Bütün yazı okundu ama çevrilemedi: kendi alan 2 sn'den çok beklemez (yazıyı kimsenin okumadığı durum olmaz).
    func testOwnAreaDoesNotWaitForATextThatIsNeverDrawn() async throws {
        let (_, _, own) = try await passes(12, failsWhole: true) { _ in true }
        XCTAssertTrue(own[1].isEmpty, "\(own)")
        XCTAssertTrue(own[11].contains("a buffalo skull chain a safe here."), "\(own)")
    }
}
