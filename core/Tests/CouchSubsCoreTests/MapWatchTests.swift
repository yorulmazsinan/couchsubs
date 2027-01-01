// SPDX-License-Identifier: AGPL-3.0-only

import CoreGraphics
import Foundation
import XCTest
@testable import CouchSubsCore

/// Harita ekranda durdukça açık sayılır, sonradan açılan görev kartı bütün çevrilir; harita kapanınca altyazı hemen döner
/// (`MapWatch`, `ScreenTextDetector.noteMap`, `ScreenLock.appeared`; CS-37EEVX, CS-M56QGJ). Ortak deneme dosyası Fixtures/map-watch.json; gerçek
/// kareler testdata/frames, okumaları testdata/frames/ocr/screen. Windows (MapWatchTests.cs) ve Android (MapWatchTest.kt) aynı
/// dosyaları okur.
@MainActor
final class MapWatchTests: XCTestCase {
    private struct Vectors: Decodable {
        struct Step: Decodable {
            let at: Int; let ids: [String]; let offered: [String]
            let read: [String]?; let lose: [String]?; let release: [String]?
            let settle: Bool?; let shown: Bool
        }
        struct Life: Decodable { let name: String; let steps: [Step] }
        struct Patch: Decodable { let to: [Int]; let from: [Int] }
        struct Sea: Decodable { let column: Int; let keep: [[Double]] }
        struct Scene: Decodable {
            let name: String; let frame: String; let black: Int; let own: [Double]?; let patch: Patch
            let mapMs: Int; let cardMs: Int; let card: [String]
            let sea: Sea?; let fade: [Int]?; let fadeMs: Int?; let passMs: Int?
        }
        struct Block: Decodable { let key: String; let box: [Double] }
        struct Appearing: Decodable { let name: String; let old: [Block]; let new: [Block]; let expected: Bool }
        struct Edge: Decodable {
            let name: String; let left: Bool; let width: Int; let tiles: [[Int]]; let bright: [[Int]]; let expected: [Double]
        }
        struct LateReject: Decodable {
            let name: String; let frame: String; let black: Int; let patch: Patch; let noted: Bool
            let mapMs: Int; let rejectMs: Int; let card: [[Double]]
        }
        let lives: [Life]
        let appeared: [Appearing]
        let edges: [Edge]
        let scenes: [Scene]
        let lateRejects: [LateReject]
    }

    private struct Recorded: Decodable {
        struct Line: Decodable { let text: String; let box: [Double]?; let confidence: Double? }
        let lines: [Line]
    }

    private func vectors() throws -> Vectors {
        let url = Bundle.module.url(forResource: "Fixtures", withExtension: nil)!.appendingPathComponent("map-watch.json")
        return try JSONDecoder().decode(Vectors.self, from: Data(contentsOf: url))
    }

    func testLives() throws {
        for life in try vectors().lives {
            var watch = MapWatch()
            for step in life.steps {
                let name = "\(life.name) \(step.at)"
                watch.keep(Set(step.ids), offered: Set(step.offered))
                for id in step.read ?? [] { _ = watch.read(id, now: step.at) }
                for id in step.lose ?? [] { watch.lose(id) }
                for id in step.release ?? [] { watch.release(id) }
                XCTAssertEqual(watch.settle(now: step.at), step.settle, name)
                XCTAssertEqual(watch.shown(now: step.at), step.shown, name)
            }
        }
    }

    /// Kilitli düzende boş yerde beliren uzun paragraf ekranı değiştirir (`ScreenLock.appeared`).
    func testAppearedParagraph() throws {
        func blocks(_ list: [Vectors.Block]) -> [ScreenLock.Block] {
            list.map { .init(key: $0.key, box: TextBox(left: $0.box[0], top: $0.box[1], right: $0.box[2], bottom: $0.box[3])) }
        }
        for item in try vectors().appeared {
            XCTAssertEqual(ScreenLock.appeared(blocks(item.old), blocks(item.new)), item.expected, item.name)
        }
    }

    /// Panelin kenarını aşan yazının alanı kenarda kesilmez (`ScreenTextDetector.clipped`, CS-4RTRJH); listenin alanı kesilir.
    func testPanelEdge() throws {
        func tiles(_ runs: [[Int]]) -> [Int] { runs.flatMap { run in (run[1]...run[2]).map { run[0] * ScreenTextDetector.columns + $0 } } }
        for item in try vectors().edges {
            let bright = Set(tiles(item.bright))
            let region = ScreenTextDetector.clipped(CropRegion(top: 0.2, bottom: 0.8, left: 0.1, right: 0.9), tiles: tiles(item.tiles),
                                                    panel: (item.left, item.width)) { !bright.contains($0) }
            XCTAssertEqual(region, CropRegion(top: 0.2, bottom: 0.8, left: item.expected[0], right: item.expected[1]), item.name)
        }
    }

    // MARK: - Gerçek kare: dedektör ve izleyici birlikte

    /// Karenin kayıtlı okuması; alanın kenarında kalan satır gerçek okumadaki gibi kesilir. Okunan alan kırpılmış karenin
    /// boyundan tanınır.
    private final class Reader: TextReader, @unchecked Sendable {
        var lines: [TextLine] = []
        var regions: [String: CropRegion] = [:]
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

    /// Çeviri yerine sıra numarası döner ("satır 3"); kutunun kaynağı `source`'tan okunur.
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

    /// Kare: siyahı `black` kadar yükseltilmiş (yakalama programı) ve `patch` verilirse kartın yerine haritanın başka karoları.
    /// `sea`: sağdaki koyu deniz.
    private static func picture(_ image: CGImage, black: Int, patch: Vectors.Patch?, sea: Vectors.Sea? = nil) -> CGImage {
        let width = image.width, height = image.height
        let context = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: width * 4,
                                space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
        context.draw(image, in: CGRect(x: 0, y: 0, width: width, height: height))
        let source = context.makeImage()!
        if let patch {
            let w = Double(width) / Double(ScreenTextDetector.columns), h = Double(height) / Double(ScreenTextDetector.rows)
            let columns = Double(patch.to[2] - patch.to[0]), rows = Double(patch.to[3] - patch.to[1])
            let part = source.cropping(to: CGRect(x: Double(patch.from[0]) * w, y: Double(patch.from[1]) * h, width: columns * w, height: rows * h))!
            context.draw(part, in: CGRect(x: Double(patch.to[0]) * w, y: Double(height) - Double(patch.to[3]) * h, width: columns * w, height: rows * h))
        }
        if let sea { Self.sea(context.data!.assumingMemoryBound(to: UInt8.self), width: width, height: height, sea, card: patch == nil) }
        if black > 0 {
            let bytes = context.data!.assumingMemoryBound(to: UInt8.self)
            for i in 0..<(width * height) {
                for channel in 0..<3 { bytes[i * 4 + channel] = UInt8(black + Int(bytes[i * 4 + channel]) * (255 - black) / 255) }
            }
        }
        return context.makeImage()!
    }

    /// `column` karosundan sağı GTA 6 haritasının koyu denizi olur (CS-4RTRJH): `keep` dikdörtgenlerinin (ilki görev kartı) açık
    /// yazısı kalır, kartın zemini biraz daha açıktır; kart yokken (`card` false) yeri de denizdir.
    private static func sea(_ bytes: UnsafeMutablePointer<UInt8>, width: Int, height: Int, _ sea: Vectors.Sea, card: Bool) {
        for y in (height * 88 / 1000)..<height {
            for x in (sea.column * width / ScreenTextDetector.columns)..<width {
                let fx = (Double(x) + 0.5) / Double(width), fy = (Double(y) + 0.5) / Double(height)
                let inside = sea.keep.firstIndex { fx > $0[0] && fx < $0[2] && fy > $0[1] && fy < $0[3] }
                let at = (y * width + x) * 4
                let luma = (299 * Int(bytes[at]) + 587 * Int(bytes[at + 1]) + 114 * Int(bytes[at + 2])) / 1000
                if inside == 0 ? card && luma >= 120 : inside != nil && luma >= 150 { continue }
                let color: [UInt8] = inside == 0 && card ? [30, 32, 42] : [22, 26, 56]
                for channel in 0..<3 { bytes[at + channel] = color[channel] }
            }
        }
    }

    /// Kartsız (`from`) ile kartlı kare arası: kart belirirken, yüzde `share`.
    private static func blend(_ from: CGImage, _ to: CGImage, _ share: Int) -> CGImage {
        let width = from.width, height = from.height
        func context(_ image: CGImage) -> CGContext {
            let context = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: width * 4,
                                    space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
            context.draw(image, in: CGRect(x: 0, y: 0, width: width, height: height))
            return context
        }
        let result = context(from), other = context(to)
        let a = result.data!.assumingMemoryBound(to: UInt8.self), b = other.data!.assumingMemoryBound(to: UInt8.self)
        for i in 0..<(width * height * 4) { a[i] = UInt8((Int(a[i]) * (100 - share) + Int(b[i]) * share) / 100) }
        return result.makeImage()!
    }

    private struct Outcome {
        /// Haritanın açılışından sonra (ms) menü durumunun ve altyazı bekletmesinin değiştiği anlar.
        var menu: [(at: Int, on: Bool)] = []
        var held: [(at: Int, on: Bool)] = []
        /// Kart açıkken ve sonunda çizili yazılar.
        var texts: [String] = []
        /// Harita kapandıktan sonra çizili yazılar.
        var left: [String] = []
        /// "harita kapandı" günlük satırları.
        var closed = 0
    }

    /// Karanlık oyun (1 sn), kartsız harita (`mapMs`), (varsa) kartın belirişi (`fade`), kartlı harita (`cardMs`), yeniden oyun
    /// (3 sn). Örnek 100 ms'de bir, tur 500 ms'de (`passMs`) bir. `menus` false: Ayarlar'da "Görev ve İpuçları" seçili.
    private func run(_ scene: Vectors.Scene, menus: Bool) async throws -> Outcome {
        let directory = FrameReplayTests.directory
        let image = try XCTUnwrap(RealFrameTests.load(directory.appendingPathComponent(scene.frame + ".jpg")))
        let recorded = try JSONDecoder().decode(Recorded.self, from: Data(contentsOf: directory.appendingPathComponent("ocr/screen/\(scene.frame).json")))
        let lines = recorded.lines.compactMap { line in
            line.box.map { TextLine(line.text, box: TextBox(left: $0[0], top: $0[1], right: $0[2], bottom: $0[3]), confidence: line.confidence) }
        }
        let to = scene.patch.to.map(Double.init)
        let bare = lines.filter { line in
            let x = (line.box!.left + line.box!.right) / 2 * Double(ScreenTextDetector.columns)
            let y = (line.box!.top + line.box!.bottom) / 2 * Double(ScreenTextDetector.rows)
            return !(x > to[0] && x < to[2] && y > to[1] && y < to[3])
        }
        let game = Self.picture(image, black: 0, patch: nil).dark()
        let map = Self.picture(image, black: scene.black, patch: scene.patch, sea: scene.sea)
        let card = Self.picture(image, black: scene.black, patch: nil, sea: scene.sea)
        var stages: [(image: CGImage, lines: [TextLine], ms: Int)] = [(game, [], 1000), (map, bare, scene.mapMs)]
        for share in scene.fade ?? [] { stages.append((Self.blend(map, card, share), share > 50 ? lines : bare, scene.fadeMs ?? 0)) }
        stages += [(card, lines, scene.cardMs), (game, [], 3000)]
        let reader = Reader(), detector = ScreenTextDetector(), server = Server(), translator = Translator()
        var time = 0
        var outcome = Outcome()
        let watcher = RegionWatcher(reader: reader, translator: translator, server: server, clock: { time })
        watcher.translatesUiCommands = true
        watcher.allows = { menus || ![.menu, .other].contains($0) }
        watcher.onAutoRejected = { detector.reject($0, readAt: $1) }
        watcher.onMap = { detector.noteMap($0, now: time) }
        watcher.onLog = { if $0 == MapWatch.closedLine { outcome.closed += 1 } }
        let subtitle = CropRegion(top: 0.72, bottom: 0.97, left: 0.14, right: 0.70)
        let fixed = scene.own.map { [ExtraArea(id: "own", name: "Telefon", region: CropRegion(top: $0[1], bottom: $0[3], left: $0[0], right: $0[2]))] }
            ?? GameAreaPresets.areas("Grand Theft Auto VI")
        for (index, stage) in stages.enumerated() {
            reader.lines = stage.lines
            for _ in 0..<(stage.ms / ScreenTextDetector.sampleIntervalMs) {
                detector.sample(stage.image, now: time, excluded: [subtitle], owns: scene.own == nil ? [] : fixed.map(\.region))
                if time % (scene.passMs ?? 500) == 0 {
                    let areas = fixed + detector.areas
                    for area in areas { reader.regions[Reader.size(RegionCropper.crop(stage.image, to: area.region))] = area.region }
                    await watcher.pass(stage.image, areas: areas, capturedAt: time)
                }
                let menu = detector.inMenu, held = menu || watcher.mapRecentlyRead
                if menu != outcome.menu.last?.on ?? false { outcome.menu.append((time - 1000, menu)) }
                if held != outcome.held.last?.on ?? false { outcome.held.append((time - 1000, held)) }
                time += ScreenTextDetector.sampleIntervalMs
            }
            if index == stages.count - 2 { outcome.texts = server.shown.values.flatMap { $0.map(translator.source) } }
        }
        outcome.left = server.shown.values.flatMap { $0.map(translator.source) }
        return outcome
    }

    /// Harita açık menüyü sürdürürken okunan konuşma satırı önceliklidir: menü hemen biter (#1240). İzleyici artık bildirmiyorsa
    /// (tur dönmüyor) harita `mapNoteMs` sonra sayılmaz, menü takılı kalmaz.
    func testDialogueAndSilenceEndTheMap() throws {
        let image = try XCTUnwrap(RealFrameTests.load(FrameReplayTests.directory.appendingPathComponent("gta6-harita-kart.jpg")))
        for speaks in [true, false] {
            let detector = ScreenTextDetector()
            var time = 0
            func play(_ ms: Int, noted: Bool) {
                for _ in 0..<(ms / 100) {
                    detector.sample(image, now: time, excluded: [])
                    if noted { detector.noteMap(true, now: time) }
                    time += 100
                }
            }
            play(8000, noted: true)
            XCTAssertTrue(detector.inMenu)
            if speaks {
                detector.noteDialogue(now: time)
                XCTAssertFalse(detector.inMenu)
                play(1000, noted: true)
                XCTAssertFalse(detector.inMenu)
            } else {
                play(ScreenTextDetector.mapNoteMs - 500, noted: false)
                XCTAssertTrue(detector.inMenu)
                play(1000, noted: false)
                XCTAssertFalse(detector.inMenu)
            }
        }
    }

    /// Yavaş okuma sürerken kart açıldı, sonra eski yazının reddi geldi: alan yine kalkar ama okunan kareden sonra değişen
    /// karolar reddedilmez, kart bütün önerilir. Okunan kare kartlıysa (ya da zamanı bilinmiyorsa) ret eskisi gibidir.
    func testLateReject() throws {
        for scene in try vectors().lateRejects {
            let image = try XCTUnwrap(RealFrameTests.load(FrameReplayTests.directory.appendingPathComponent(scene.frame + ".jpg")))
            let map = Self.picture(image, black: scene.black, patch: scene.patch), card = Self.picture(image, black: scene.black, patch: nil)
            func covered(readAt: (_ map: Int) -> Int?) throws -> Bool {
                let detector = ScreenTextDetector()
                var time = 0
                func play(_ frame: CGImage, _ ms: Int) {
                    for _ in 0..<(ms / 100) {
                        if scene.noted, time % 500 == 0 { detector.noteMap(true, now: time) }
                        detector.sample(frame, now: time, excluded: [CropRegion(top: 0.72, bottom: 0.97, left: 0.14, right: 0.70)])
                        time += 100
                    }
                }
                /// Alan kartın satırlarının ne kadarını kaplıyor (0-1).
                func share(_ r: CropRegion) -> Double {
                    scene.card.map { max(0, min($0[2], r.right) - max($0[0], r.left)) * max(0, min($0[3], r.bottom) - max($0[1], r.top)) / (($0[2] - $0[0]) * ($0[3] - $0[1])) }
                        .reduce(0, +) / Double(scene.card.count)
                }
                play(map, scene.mapMs)
                let read = time - 100, ids = Set(detector.areas.map(\.id))
                play(card, scene.rejectMs)
                // Harita okunurken önerilmişti, okuma sürerken kart onun yerinde açıldı.
                let old = try XCTUnwrap(detector.areas.filter { ids.contains($0.id) }.max { share($0.region) < share($1.region) }, scene.name)
                XCTAssertGreaterThan(share(old.region), 0.5, scene.name)
                detector.reject(old.id, readAt: readAt(read))
                XCTAssertFalse(detector.areas.contains { $0.id == old.id }, scene.name)
                play(card, 3000)
                return detector.areas.contains { share($0.region) > 0.95 }
            }
            XCTAssertTrue(try covered { $0 }, scene.name)
            XCTAssertFalse(try covered { $0 + 100 }, scene.name)
            XCTAssertFalse(try covered { _ in nil }, scene.name)
        }
    }

    /// Harita 8 sn hareketsiz durduktan sonra açılan kart bütün ve bir kez çevrilir (menüler kapalıyken de). Altyazı bekletmesi
    /// arada gidip gelmez, harita kapanınca en geç bir tur sonra biter; menü durumu açıldıysa harita kapanana dek sürer.
    func testRealFrames() async throws {
        for scene in try vectors().scenes {
            for menus in [true, false] {
                let name = "\(scene.frame) +\(scene.black) \(scene.name), menüler \(menus)"
                let closes = scene.mapMs + (scene.fade?.count ?? 0) * (scene.fadeMs ?? 0) + scene.cardMs
                let result = try await run(scene, menus: menus)
                XCTAssertEqual(result.held.map(\.on), [true, false], "\(name) \(result.held)")
                XCTAssertLessThanOrEqual(result.held.first?.at ?? .max, 1000, "\(name) \(result.held)")
                XCTAssertGreaterThanOrEqual(result.held.last?.at ?? 0, closes, "\(name) \(result.held)")
                XCTAssertLessThanOrEqual(result.held.last?.at ?? .max, closes + 500, "\(name) \(result.held)")
                XCTAssertTrue(result.menu.isEmpty || result.menu.map(\.on) == [true, false] && result.menu[1].at >= closes, "\(name) \(result.menu)")
                for text in scene.card { XCTAssertEqual(result.texts.filter { $0 == text }.count, 1, "\(name) \(result.texts)") }
                XCTAssertEqual(result.left, [], name)
                XCTAssertEqual(result.closed, 1, name)
            }
        }
    }
}

private extension CGImage {
    /// Aynı boyda karanlık, düz kare (harita kapandı, oyun sürüyor).
    func dark() -> CGImage {
        let context = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: width * 4,
                                space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
        context.setFillColor(CGColor(red: 12 / 255, green: 12 / 255, blue: 12 / 255, alpha: 1))
        context.fill(CGRect(x: 0, y: 0, width: width, height: height))
        return context.makeImage()!
    }
}
