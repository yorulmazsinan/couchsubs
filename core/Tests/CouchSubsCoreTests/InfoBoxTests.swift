// SPDX-License-Identifier: AGPL-3.0-only

import CoreGraphics
import Foundation
import ImageIO
import XCTest
@testable import CouchSubsCore

/// GitHub #1897 (Android beta.135, PS5, GTA 6): dükkâna girince solda çıkan koyu bilgi kutusu çevrilmiyordu. Hazır "Help"
/// alanı kutunun üst kenarında bitiyor, kutuyu bulan otomatik bulucu ekranı menü sanıp kutuyu kesik alanlara bölüyordu.
/// Örnekler ortak deneme dosyasından (Fixtures/info-box.json; Windows InfoBoxTests.cs ve Android InfoBoxTest.kt aynı):
/// üç gerçek PS5 karesi (testdata/frames, kayıtlı okuma ocr/screen); öteki bütün gerçek karelerde kutu yok.
@MainActor
final class InfoBoxTests: XCTestCase {
    private struct Fixture: Decodable {
        struct Shown: Decodable { let frame: String; let box: [Double]; let rows: Int; let texts: [String] }
        struct Outside: Decodable {
            struct Line: Decodable { let text: String; let x: Double; let y: Double; let kept: Bool }
            let box: [Double]
            let lines: [Line]
        }
        struct Glyphs: Decodable { let yes: [String]; let no: [String] }
        struct Paragraphs: Decodable { let lines: [String]; let texts: [String] }
        struct Track: Decodable { let note: String; let steps: [[Double?]]; let open: [Double?] }
        let tolerance: Double
        let frames: [Shown]
        let outside: Outside
        let glyphs: Glyphs
        let paragraphs: [Paragraphs]
        let track: [Track]
    }
    private struct Recorded: Decodable {
        struct Word: Decodable { let text: String; let box: [Double] }
        struct Line: Decodable { let text: String; let box: [Double]; let confidence: Double?; let words: [Word]? }
        struct Area: Decodable { let id: String; let region: [Double]; let lines: [Line] }
        let areas: [Area]
    }

    private static func fixture() throws -> Fixture {
        let url = try XCTUnwrap(Bundle.module.url(forResource: "info-box", withExtension: "json", subdirectory: "Fixtures"))
        return try JSONDecoder().decode(Fixture.self, from: Data(contentsOf: url))
    }

    private static func image(_ name: String) throws -> CGImage {
        let url = FrameReplayTests.directory.appendingPathComponent(name + ".jpg")
        let source = try XCTUnwrap(CGImageSourceCreateWithURL(url as CFURL, nil))
        return try XCTUnwrap(CGImageSourceCreateImageAtIndex(source, 0, nil))
    }

    private static func recorded(_ name: String) throws -> [(area: ExtraArea, reading: Reading)] {
        let url = FrameReplayTests.directory.appendingPathComponent("ocr/screen/\(name).json")
        return try JSONDecoder().decode(Recorded.self, from: Data(contentsOf: url)).areas.map { item in
            var area = ExtraArea(id: item.id, name: "Auto", region: region(item.region))
            area.auto = !InfoBox.isBox(item.id)
            return (area, Reading(lines: item.lines.map { line in
                TextLine(line.text, box: box(line.box), confidence: line.confidence, words: line.words?.map { TextWord($0.text, box: box($0.box)) })
            }))
        }
    }

    private static func box(_ v: [Double]) -> TextBox { TextBox(left: v[0], top: v[1], right: v[2], bottom: v[3]) }
    private static func region(_ v: [Double]) -> CropRegion { CropRegion(top: v[1], bottom: v[3], left: v[0], right: v[2]) }

    /// Kutu üç karede yerinde bulunur; öteki bütün gerçek karelerde (konuşma, telefon, harita, menü, görev kartı, eski ipucu,
    /// başka oyunlar) bulunmaz.
    func testBoxIsFoundOnlyWhereItIs() throws {
        let fixture = try Self.fixture()
        let files = try FileManager.default.contentsOfDirectory(atPath: FrameReplayTests.directory.path).filter { $0.hasSuffix(".jpg") }.sorted()
        XCTAssertGreaterThan(files.count, 70)
        for file in files {
            let name = String(file.dropLast(4))
            let found = InfoBox.find(try Self.image(name))
            guard let shown = fixture.frames.first(where: { $0.frame == name }) else {
                XCTAssertNil(found, name)
                continue
            }
            let got = try XCTUnwrap(found, name)
            for (a, b) in zip([got.left, got.top, got.right, got.bottom], shown.box) {
                XCTAssertEqual(a, b, accuracy: fixture.tolerance, "\(name): \(got)")
            }
        }
    }

    /// Kutunun bütün yazısı tek grupta, simgesi harf olmadan, Türkçesi kutunun içinde İngilizcesinin yerine çizilir ("yanına
    /// yaz" açıkken de); türü yardımdır.
    func testWholeParagraphIsCoveredInsideTheBox() throws {
        for shown in try Self.fixture().frames {
            let image = try Self.image(shown.frame)
            let (area, reading) = try XCTUnwrap(try Self.recorded(shown.frame).first { InfoBox.isBox($0.area.id) }, shown.frame)
            XCTAssertEqual(ScreenTextKind.of(area), .help)
            XCTAssertTrue(ScreenTextKind.reads(area) { $0 == .help })
            XCTAssertFalse(ScreenTextKind.reads(area) { $0 != .help })
            for beside in [false, true] {
                let made = RegionWatcher.candidate(reading, in: area.region, frame: RegionCropper.crop(image, to: area.region), styled: true,
                                                   kind: ScreenTextKind.of(area), screen: RegionWatcher.ScreenFrame(image), beside: beside,
                                                   infoBox: true)
                XCTAssertEqual(made.paragraphs, shown.texts, shown.frame)
                let block = try XCTUnwrap(made.blocks?.first, shown.frame)
                XCTAssertEqual(made.blocks?.count, 1, shown.frame)
                XCTAssertEqual(block.rows, shown.rows, shown.frame)
                let paint = try XCTUnwrap(block.paint, shown.frame)
                XCTAssertEqual(paint.mode, .cover, shown.frame)
                XCTAssertGreaterThanOrEqual(paint.cover.left, area.region.left - 0.002, shown.frame)
                XCTAssertGreaterThanOrEqual(paint.cover.top, area.region.top - 0.002, shown.frame)
                XCTAssertLessThanOrEqual(paint.cover.right, area.region.right + 0.002, shown.frame)
                XCTAssertLessThanOrEqual(paint.cover.bottom, area.region.bottom + 0.002, shown.frame)
                XCTAssertEqual(made.icons?.joined().count ?? 0, shown.texts.joined().filter { $0 == ButtonIcons.marker }.count, shown.frame)
            }
        }
    }

    /// Kitap sayfası kuralları (`PrintedPage`, #1385) kutuya dokunmaz: dükkânda basılı sayfa bulunmaz; bulunsa da kutunun açık
    /// yazısı sayfanın koyu yazısı sayılıp atılmaz.
    func testPrintedPageRulesKeepTheBox() throws {
        for shown in try Self.fixture().frames {
            let image = try Self.image(shown.frame)
            let (area, reading) = try XCTUnwrap(try Self.recorded(shown.frame).first { InfoBox.isBox($0.area.id) }, shown.frame)
            let place = TextBox(left: area.region.left, top: area.region.top, right: area.region.right, bottom: area.region.bottom)
            let detector = ScreenTextDetector()
            for step in 0..<12 {
                detector.sample(image, now: 1_000 + step * ScreenTextDetector.sampleIntervalMs, excluded: [])
                XCTAssertFalse(detector.onPage(place), shown.frame)
            }
            let ink = InkTone.pageSampler(RegionCropper.crop(image, to: area.region))
            XCTAssertEqual(PrintedPage.split(reading, place: place, onPage: { _ in true }, ink: ink).dropped.map(\.text), [], shown.frame)
        }
    }

    /// Kutu ekrandayken öteki otomatik alanlardan ne kutunun satırları ne de dükkânın tabelaları çevrilir.
    func testSignsAndRepeatedLinesAreNotTranslated() throws {
        let fixture = try Self.fixture()
        for shown in fixture.frames {
            for (area, reading) in try Self.recorded(shown.frame) where !InfoBox.isBox(area.id) {
                XCTAssertEqual(InfoBox.outside(reading, region: area.region, box: Self.region(shown.box)).lines.map(\.text), [], "\(shown.frame) \(area.id)")
                XCTAssertEqual(InfoBox.outside(reading, region: area.region, box: nil).lines.count, reading.lines.count)
            }
        }
        for line in fixture.outside.lines {
            let whole = CropRegion(top: 0, bottom: 1, left: 0, right: 1)
            let reading = Reading(lines: [TextLine(line.text, box: TextBox(left: line.x - 0.03, top: line.y - 0.01, right: line.x + 0.03, bottom: line.y + 0.01))])
            XCTAssertEqual(!InfoBox.outside(reading, region: whole, box: Self.region(fixture.outside.box)).lines.isEmpty, line.kept, line.text)
        }
    }

    /// Kutu varken onunla kesişen hazır yardım alanı okunmaz, mesaj alanı okunur; kutu kullanıcının alanı sayılmaz.
    func testHelpPresetYieldsToTheBox() throws {
        let box = ExtraArea(id: InfoBox.areaId, name: InfoBox.areaName, region: Self.region(try Self.fixture().outside.box))
        let presets = GameAreaPresets.areas("GTA 6")
        XCTAssertEqual(RegionWatcher.yieldingPresets([box] + presets).map(\.id), [InfoBox.areaId, GameAreaPresets.phoneId])
        XCTAssertEqual(RegionWatcher.yieldingPresets(presets).map(\.id), presets.map(\.id))
        XCTAssertFalse(RegionWatcher.isOwnArea(box))
    }

    /// Dedektör: kutu iki örnekte önerilir; dükkânın tabelaları menü sayılmaz, açık menü kutu belirince kapanır, kutudan sonra
    /// açılan menü menüdür; kutunun karolarından başka alan kurulmaz; kutu kalkınca alan da kalkar.
    func testDetectorOffersTheBoxAndClosesTheMenu() throws {
        let menu = try Self.image("gta6-menu-gorevler")
        for shown in try Self.fixture().frames {
            let image = try Self.image(shown.frame)
            let detector = ScreenTextDetector()
            var lines: [String] = []
            detector.onLog = { lines.append($0) }
            var time = 1_000
            func sample(_ image: CGImage, _ count: Int) {
                for _ in 0..<count {
                    detector.sample(image, now: time, excluded: [CropRegion()])
                    time += ScreenTextDetector.sampleIntervalMs
                }
            }
            sample(menu, 12)
            XCTAssertTrue(detector.inMenu)
            sample(image, 2)
            XCTAssertEqual(detector.areas.first?.id, InfoBox.areaId, shown.frame)
            XCTAssertFalse(detector.inMenu, shown.frame)
            sample(image, 20)
            let areas = detector.areas
            XCTAssertEqual(areas.filter { InfoBox.isBox($0.id) }.count, 1, shown.frame)
            XCTAssertFalse(areas.contains { $0.menu }, shown.frame)
            sample(menu, 9)
            XCTAssertFalse(detector.areas.contains { InfoBox.isBox($0.id) }, shown.frame)
            XCTAssertEqual(lines.filter { $0.hasPrefix("bilgi kutusu") }.count, 2, "\(lines)")
            // Kutu ekrandayken açılan gerçek menü yine menüdür.
            sample(menu, 12)
            XCTAssertTrue(detector.inMenu, shown.frame)
        }
        // Kutunun yeri kullanıcının kendi ek alanının içindeyse kendi alanı olmaz.
        let detector = ScreenTextDetector()
        let own = CropRegion(top: 0.2, bottom: 0.5, left: 0, right: 0.3)
        let image = try Self.image("gta6-1897-ipucu-garaj")
        for step in 0..<6 { detector.sample(image, now: 1_000 + step * ScreenTextDetector.sampleIntervalMs, excluded: [own]) }
        XCTAssertFalse(detector.areas.contains { InfoBox.isBox($0.id) })
    }

    func testTrack() throws {
        for item in try Self.fixture().track {
            var track = InfoBox.Track()
            for (step, open) in zip(item.steps, item.open) {
                let found = step[1].map { TextBox(left: 0.0167, top: 0.2667, right: $0, bottom: step[2]!) }
                XCTAssertEqual(track.next(found, now: Int(step[0]!))?.right, open, "\(item.note) \(step)")
            }
        }
    }

    func testGlyphsAndParagraphs() throws {
        let fixture = try Self.fixture()
        for text in fixture.glyphs.yes { XCTAssertTrue(InfoBox.isGlyph(text), text) }
        for text in fixture.glyphs.no { XCTAssertFalse(InfoBox.isGlyph(text), text) }
        for item in fixture.paragraphs {
            let lines = item.lines.map { text in
                TextLine(text, box: nil, icons: text.filter { $0 == ButtonIcons.marker }.map { _ in IconSlot(box: TextBox(left: 0, top: 0, right: 0.1, bottom: 0.1), text: "") })
            }
            let made = InfoBox.paragraphs(lines)
            XCTAssertEqual(made.texts, item.texts)
            XCTAssertEqual(made.icons.map(\.count), item.texts.map { $0.filter { $0 == ButtonIcons.marker }.count })
        }
    }
}
