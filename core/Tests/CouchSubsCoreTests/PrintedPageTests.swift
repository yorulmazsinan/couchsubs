// SPDX-License-Identifier: AGPL-3.0-only

import CoreGraphics
import Foundation
import ImageIO
import XCTest
@testable import CouchSubsCore

/// #1385 (Android, Xbox, GTA 6 "PASSION B.C." kitabı): elde tutulan kitabın sayfası telefon sanılıyor, sayfanın yazısı
/// okuma panelindeki aynı metinle üst üste çevriliyor, panel kaydırılınca çeviriler geç geliyordu. Gerçek kareler ve
/// beklenenler testdata/frames/ocr/printed-page.json; Windows (PrintedPageTests.cs) ve Android (PrintedPageTest.kt) aynı
/// dosyayı okur.
@MainActor
final class PrintedPageTests: XCTestCase {
    private struct Fixture: Decodable {
        struct Book: Decodable { let file: String; let onPage: [String: [Double]]; let menu: Bool?; let covered: [String: [Double]] }
        struct Faded: Decodable { let screen: String; let area: String?; let lines: [String] }
        struct Buttons: Decodable { let screen: String; let drawn: [String] }
        struct Step: Decodable { let screen: String; let passes: Int; let drawn: [String]; let by: Int; let requests: Int }
        struct Flat: Decodable { let about: String; let aspect: Double; let boxes: [[Double]]; let flat: Bool }
        struct Text: Decodable { let text: String; let expected: Bool }
        struct Pair: Decodable { let a: String; let b: String; let same: Bool }
        struct Block: Decodable { let text: String; let top: Double; let bottom: Double }
        struct Scrolled: Decodable { let about: String; let old: [Block]; let new: [Block]; let scrolled: Bool }
        let subtitle: [Double]
        let samples: Int
        let gammas: [Double]
        let books: [Book]
        struct Phone: Decodable { let transforms: [String]; let shifts: [Double] }
        let phone: Phone
        let noPage: [String]
        let faded: [Faded]
        let passMs: Int
        let buttons: [Buttons]
        let flow: [Step]
        let flat: [Flat]
        let article: [Text]
        let garbled: [Text]
        let sameParagraph: [Pair]
        let scrolled: [Scrolled]
    }

    /// Kayıtlı okumalar (ocr/<kare>.json ve ocr/screen/<kare>.json).
    private struct Recorded: Decodable {
        struct Word: Decodable { let text: String; let box: [Double] }
        struct Line: Decodable { let text: String; let box: [Double]?; let confidence: Double?; let words: [Word]?; let page: Bool? }
        struct Area: Decodable { let id: String; let menu: Bool?; let region: [Double]; let lines: [Line] }
        let region: [Double]?
        let lines: [Line]
        let areas: [Area]?
        let presets: [Area]?
    }

    private static let directory = FrameReplayTests.directory

    private static func fixture() throws -> Fixture {
        try JSONDecoder().decode(Fixture.self, from: Data(contentsOf: directory.appendingPathComponent("ocr/printed-page.json")))
    }

    private static func recorded(_ path: String) throws -> Recorded {
        try JSONDecoder().decode(Recorded.self, from: Data(contentsOf: directory.appendingPathComponent("ocr/\(path).json")))
    }

    private static func box(_ v: [Double]) -> TextBox { TextBox(left: v[0], top: v[1], right: v[2], bottom: v[3]) }

    private static func region(_ v: [Double]) -> CropRegion { CropRegion(top: v[1], bottom: v[3], left: v[0], right: v[2]) }

    private static func reading(_ lines: [Recorded.Line]) -> Reading {
        Reading(lines: lines.map { line in
            TextLine(line.text, box: line.box.map(box), confidence: line.confidence,
                     words: line.words?.map { TextWord($0.text, box: box($0.box)) })
        })
    }

    /// Kare; `gamma` 1 değilse her kanal `255 * (v / 255)^gamma` (koyu akış).
    private static func image(_ file: String, gamma: Double = 1) throws -> CGImage {
        let source = try XCTUnwrap(CGImageSourceCreateWithURL(directory.appendingPathComponent(file) as CFURL, nil), file)
        let image = try XCTUnwrap(CGImageSourceCreateImageAtIndex(source, 0, nil), file)
        guard gamma != 1 else { return image }
        let width = image.width, height = image.height
        var data = [UInt8](repeating: 0, count: width * height * 4)
        let context = try XCTUnwrap(CGContext(data: &data, width: width, height: height, bitsPerComponent: 8, bytesPerRow: width * 4,
                                              space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue))
        context.draw(image, in: CGRect(x: 0, y: 0, width: width, height: height))
        let table = (0...255).map { UInt8((255 * pow(Double($0) / 255, gamma)).rounded()) }
        let pixels = try XCTUnwrap(context.data).bindMemory(to: UInt8.self, capacity: width * height * 4)
        for i in 0..<(width * height * 4) where i % 4 != 3 { pixels[i] = table[Int(pixels[i])] }
        return try XCTUnwrap(context.makeImage())
    }

    private static func detect(_ image: CGImage, _ fixture: Fixture) -> ScreenTextDetector {
        let detector = ScreenTextDetector()
        for step in 0..<fixture.samples {
            detector.sample(image, now: 1_000 + step * ScreenTextDetector.sampleIntervalMs, excluded: [region(fixture.subtitle)])
        }
        return detector
    }

    private static func describe(_ areas: [ExtraArea]) -> String {
        areas.map { String(format: "[%.3f %.3f %.3f %.3f]", $0.region.left, $0.region.top, $0.region.right, $0.region.bottom) }.joined(separator: " ")
    }

    /// Sayfa bulunur, alan olmaz; panel ve tuş çubuğu alan olur; ekran menü ya da kâğıt kartı, sayfa telefon sayılmaz.
    func testBookPageIsFoundAndLeavesOnlyThePanelAndButtons() throws {
        let fixture = try Self.fixture()
        for book in fixture.books {
            for gamma in fixture.gammas {
                let name = "\(book.file) gama \(gamma)"
                let image = try Self.image(book.file, gamma: gamma)
                let detector = Self.detect(image, fixture)
                let areas = detector.areas
                for (text, b) in book.onPage {
                    XCTAssertTrue(detector.onPage(Self.box(b)), "\(name): \"\(text)\" sayfada")
                    let x = (b[0] + b[2]) / 2, y = (b[1] + b[3]) / 2
                    XCTAssertFalse(areas.contains { x > $0.region.left && x < $0.region.right && y > $0.region.top && y < $0.region.bottom },
                                   "\(name): \"\(text)\" bir alanda: " + Self.describe(areas))
                }
                for (text, b) in book.covered {
                    let inside = areas.contains { a in
                        a.region.left <= b[0] + 0.005 && a.region.top <= b[1] + 0.005 && a.region.right >= b[2] - 0.005 && a.region.bottom >= b[3] - 0.005
                    }
                    XCTAssertTrue(inside, "\(name): \"\(text)\" hiçbir alanda değil: " + Self.describe(areas))
                }
                if let menu = book.menu { XCTAssertEqual(detector.inMenu, menu, "\(name): menü") }
                XCTAssertFalse(detector.paperCardSeen, "\(name): kâğıt kartı")
                XCTAssertNil(GamePhoneGeometry.locate(image).flatMap { GamePhoneTracker.plausible($0.bounds, width: image.width, height: image.height) ? $0 : nil },
                             "\(name): telefon")
            }
        }
    }

    /// Elde tutulan kitap karanlıkta ve titrerken de telefon sayılmaz (kenarları ve ortadaki cilt payı kasaya benziyor).
    func testBookIsNeverAPhone() throws {
        let fixture = try Self.fixture()
        for book in fixture.books {
            let name = book.file.replacingOccurrences(of: ".jpg", with: "")
            for transform in fixture.phone.transforms {
                for dx in fixture.phone.shifts {
                    for dy in fixture.phone.shifts {
                        let image = try GamePhoneFirstSightingTests.fresh(name, transform, shift: [dx, dy])
                        XCTAssertNil(GamePhoneGeometry.locate(image), "\(name) \(transform) \(dx) \(dy)")
                    }
                }
            }
        }
    }

    func testOtherFramesHaveNoPage() throws {
        let fixture = try Self.fixture()
        for file in fixture.noPage {
            for gamma in fixture.gammas {
                let detector = Self.detect(try Self.image(file, gamma: gamma), fixture)
                let columns = Double(ScreenTextDetector.columns), rows = Double(ScreenTextDetector.rows)
                let tiles = (0..<ScreenTextDetector.columns * ScreenTextDetector.rows).filter { tile in
                    let x = Double(tile % ScreenTextDetector.columns), y = Double(tile / ScreenTextDetector.columns)
                    return detector.onPage(TextBox(left: x / columns, top: y / rows, right: (x + 1) / columns, bottom: (y + 1) / rows))
                }
                XCTAssertEqual(tiles.count, 0, "\(file) gama \(gamma): sayfa karosu")
            }
        }
    }

    /// Kayıtlı okumalarda sayfanın satırları tam olarak atılanlar; panelin ve tuş çubuğunun satırları kalır.
    func testRecordedPageLinesMatchPixels() throws {
        let fixture = try Self.fixture()
        for book in fixture.books {
            let id = String(book.file.dropLast(4))
            let subtitles = try Self.recorded(id), whole = try Self.recorded("screen/" + id)
            for gamma in fixture.gammas {
                let image = try Self.image(book.file, gamma: gamma)
                let detector = Self.detect(image, fixture)
                func dropped(_ lines: [Recorded.Line], _ place: [Double]) -> [String] {
                    PrintedPage.split(Self.reading(lines), place: Self.box(place), onPage: detector.onPage,
                                      ink: InkTone.pageSampler(RegionCropper.crop(image, to: Self.region(place)))).dropped.map(\.text)
                }
                XCTAssertEqual(dropped(subtitles.lines, try XCTUnwrap(subtitles.region)),
                               subtitles.lines.filter { $0.page == true }.map(\.text), "\(id) gama \(gamma): altyazı alanı")
                XCTAssertEqual(dropped(whole.lines, [0, 0, 1, 1]), whole.lines.filter { $0.page == true }.map(\.text),
                               "\(id) gama \(gamma): bütün kare")
            }
        }
    }

    /// Sayfanın önündeki açık renkli yazı kalır; koyu yazılı satırların arasındaki belirsiz satır da sayfanındır.
    func testLightTextOverThePageStays() {
        let lines = ["koyu bir", "koyu iki", "belirsiz", "açık"].enumerated().map { i, text in
            TextLine(text, box: TextBox(left: 0.1, top: 0.1 * Double(i), right: 0.5, bottom: 0.1 * Double(i) + 0.05))
        }
        func ink(_ box: TextBox) -> Bool? {
            switch Int((box.top * 10).rounded()) {
            case 0, 1: return true
            case 2: return nil
            default: return false
            }
        }
        let place = TextBox(left: 0, top: 0, right: 1, bottom: 1)
        let split = PrintedPage.split(Reading(lines: lines), place: place, onPage: { _ in true }, ink: ink)
        XCTAssertEqual(split.dropped.map(\.text), ["koyu bir", "koyu iki", "belirsiz"])
        XCTAssertEqual(split.kept.lines.map(\.text), ["açık"])
        XCTAssertEqual(PrintedPage.split(Reading(lines: Array(lines.suffix(2))), place: place, onPage: { _ in true }, ink: ink).dropped.count, 0)
        XCTAssertEqual(PrintedPage.split(Reading(lines: lines), place: place, onPage: { _ in false }, ink: ink).dropped.count, 0)
    }

    func testFadedEdgeLines() throws {
        let fixture = try Self.fixture()
        for faded in fixture.faded {
            let screen = try Self.recorded("screen/\(faded.screen)")
            for gamma in fixture.gammas {
                let image = try Self.image(faded.screen + ".jpg", gamma: gamma)
                var found: [String] = []
                for area in screen.areas ?? [] where faded.area == nil || faded.area == area.id {
                    let crop = RegionCropper.crop(image, to: Self.region(area.region))
                    let lines = Self.reading(area.lines).lines
                    found += FadedEdge.lines(lines, aspect: Double(crop.width) / Double(crop.height)) { FadedEdge.sampler(crop) }
                        .sorted().map { lines[$0].text }
                }
                XCTAssertEqual(found, faded.lines, "\(faded.screen) \(faded.area ?? "") gama \(gamma)")
            }
        }
    }

    private final class Reader: TextReader, @unchecked Sendable {
        var queue: [Reading] = []
        func read(_ image: CGImage) throws -> String { try readLines(image, deep: false).text }
        func read(_ image: CGImage, deep: Bool) throws -> String { try readLines(image, deep: deep).text }
        func readLines(_ image: CGImage, deep: Bool) throws -> Reading { queue.isEmpty ? .empty : queue.removeFirst() }
    }

    private final class Translator: TextTranslator {
        var requests: [String] = []
        func translate(_ text: String) async throws -> String {
            requests.append(text)
            return "çeviri \(requests.count)"
        }
    }

    private final class TV: RegionSending {
        var shown: [String: [ScreenTranslation.Item]] = [:]
        func sendRegion(id: String, text: String, box: TextBox?, lineHeight: Double?) {
            sendRegion(id: id, text: text, box: box, lineHeight: lineHeight, icons: nil, blocks: nil)
        }
        func sendRegion(id: String, text: String, box: TextBox?, lineHeight: Double?, icons: [IconPlacement]?, blocks: [ScreenTranslation.Item]?) {
            shown[id] = text.isEmpty ? nil : blocks ?? []
        }
        func clearRegions() { shown.removeAll() }
        var sources: [String] { shown.values.flatMap { $0.map(\.source) }.sorted() }
    }

    /// Hazır alanlar sayfanın kenarını da okur; yalnız tuş çubuğu çizilir.
    func testOnlyTheButtonsAreDrawnBesideThePage() async throws {
        let fixture = try Self.fixture()
        for buttons in fixture.buttons {
            let screen = try Self.recorded("screen/\(buttons.screen)")
            for gamma in fixture.gammas {
                let image = try Self.image(buttons.screen + ".jpg", gamma: gamma)
                let detector = Self.detect(image, fixture)
                let reader = Reader(), tv = TV()
                var clock = 0
                let watcher = RegionWatcher(reader: reader, translator: Translator(), server: tv, intervalMs: fixture.passMs, clock: { clock })
                watcher.rereadsEveryPass = true
                watcher.translatesUiCommands = true
                watcher.onPage = detector.onPage
                let presets = GameAreaPresets.areas("GTA 6")
                XCTAssertEqual(presets.map(\.id), screen.presets?.map(\.id))
                for _ in 0..<4 {
                    reader.queue = (screen.presets ?? []).map { Self.reading($0.lines) }
                    await watcher.pass(image, areas: presets)
                    clock += fixture.passMs
                }
                XCTAssertEqual(tv.sources, buttons.drawn.sorted(), "\(buttons.screen) gama \(gamma)")
            }
        }
    }

    /// Panel açık, kaydırılmış, yeniden başta: her paragraf kendi yerinde; dönülen paragraf motora gitmeden ilk okumada.
    func testPanelParagraphsAreDrawnOnceAndRememberedWhenScrolled() async throws {
        let fixture = try Self.fixture()
        let reader = Reader(), translator = Translator(), tv = TV()
        var clock = 0
        let watcher = RegionWatcher(reader: reader, translator: translator, server: tv, intervalMs: fixture.passMs, clock: { clock })
        watcher.rereadsEveryPass = true
        watcher.translatesUiCommands = true
        for (index, step) in fixture.flow.enumerated() {
            let screen = try Self.recorded("screen/\(step.screen)")
            let image = try Self.image(step.screen + ".jpg")
            let before = translator.requests.count
            var complete: Int?
            for pass in 1...step.passes {
                var areas: [ExtraArea] = []
                for area in screen.areas ?? [] {
                    areas.append(ExtraArea(id: area.id, name: ScreenTextDetector.areaName, region: Self.region(area.region), auto: true))
                    reader.queue.append(Self.reading(area.lines))
                }
                await watcher.pass(image, areas: areas)
                XCTAssertTrue(reader.queue.isEmpty)
                clock += fixture.passMs
                if tv.sources == step.drawn.sorted() { complete = complete ?? pass }
            }
            let name = "\(index + 1). adım (\(step.screen))"
            XCTAssertEqual(tv.sources, step.drawn.sorted(), name)
            XCTAssertLessThanOrEqual(complete ?? .max, step.by, "\(name): kaçıncı turda tamamlandı")
            XCTAssertEqual(translator.requests.count - before, step.requests, "\(name): \(translator.requests.dropFirst(before))")
        }
    }

    func testTextRules() throws {
        let fixture = try Self.fixture()
        for item in fixture.flat {
            let lines = item.boxes.map { TextLine("bir satır yazı", box: Self.box($0)) }
            XCTAssertEqual(RegionWatcher.isFlat(lines, aspect: item.aspect), item.flat, item.about)
        }
        for item in fixture.article {
            let words = item.text.split(separator: " ").map { TextWord(String($0), box: TextBox(left: 0, top: 0, right: 0.1, bottom: 0.1)) }
            XCTAssertEqual(ButtonIcons.isArticle(words), item.expected, item.text)
        }
        for item in fixture.garbled { XCTAssertEqual(ScreenTextNoise.isGarbled(TextLine(item.text)), item.expected, item.text) }
        for item in fixture.sameParagraph { XCTAssertEqual(TextMatch.isSameParagraph(item.a, item.b), item.same, "\(item.a) / \(item.b)") }
        for item in fixture.scrolled {
            func blocks(_ list: [Fixture.Block]) -> [ScreenLock.Block] {
                list.map { ScreenLock.Block(key: TextMatch.normalize($0.text), box: TextBox(left: 0.02, top: $0.top, right: 0.25, bottom: $0.bottom)) }
            }
            XCTAssertEqual(ScreenLock.scrolled(blocks(item.old), blocks(item.new)), item.scrolled, item.about)
        }
    }
}
