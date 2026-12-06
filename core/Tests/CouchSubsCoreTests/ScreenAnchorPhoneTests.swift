// SPDX-License-Identifier: AGPL-3.0-only

@testable import CouchSubsCore
import Foundation
import XCTest

/// Telefona yapışık çeviri (`PhoneAnchorSession`, `AnchorPose`; önce Mac'te). OCR'sız: yapay kareler
/// (`ScreenAnchorTests.render`) ve dönüşüm hesabı.
final class ScreenAnchorPhoneTests: XCTestCase {
    private let width = 320, height = 180
    private let rect = ScreenAnchor.Rect(x: 110, y: 30, width: 80, height: 120)

    private var region: CropRegion {
        CropRegion(top: rect.y / Double(height), bottom: (rect.y + rect.height) / Double(height),
                   left: rect.x / Double(width), right: (rect.x + rect.width) / Double(width))
    }

    private func frame(_ motion: ScreenAnchor.Motion, k: Int = 0, content: [Double]? = nil) -> ScreenAnchor.Gray {
        ScreenAnchorTests.render(width: width, height: height, rect: rect, motion: motion, frame: k, gain: 1, content: content)
    }

    func testPoseMapsAndUnmapsInFrameUnits() {
        let pose = AnchorPose(generation: 1, reference: CropRegion(top: 0.2, bottom: 0.8, left: 0.55, right: 0.85),
                              motion: ScreenAnchor.Motion(a: 1.05, b: 0.02, c: -0.03, d: 0.98, dx: 0.012, dy: -0.02,
                                                          g: 0.05, h: -0.04))
        for (x, y) in [(0.55, 0.2), (0.7, 0.5), (0.85, 0.8), (0.6, 0.31)] {
            let p = pose.map(x, y)
            let back = pose.unmap(p.x, p.y)!
            XCTAssertEqual(back.x, x, accuracy: 1e-9)
            XCTAssertEqual(back.y, y, accuracy: 1e-9)
            // TV'ye giden 3×3 matris aynı yeri verir.
            let m = pose.matrix
            let w = m[6] * x + m[7] * y + m[8]
            XCTAssertEqual((m[0] * x + m[1] * y + m[2]) / w, p.x, accuracy: 1e-9)
            XCTAssertEqual((m[3] * x + m[4] * y + m[5]) / w, p.y, accuracy: 1e-9)
        }
        // Öteleme ve ölçekte kutu gidip gelince aynı kalır.
        let shift = AnchorPose(generation: 1, reference: pose.reference,
                               motion: ScreenAnchor.Motion(a: 1.1, d: 1.1, dx: 0.03, dy: -0.01))
        let box = TextBox(left: 0.6, top: 0.3, right: 0.75, bottom: 0.36)
        let there = shift.fromReference(box), back = shift.toReference(there)
        XCTAssertEqual(back.left, box.left, accuracy: 1e-9)
        XCTAssertEqual(back.bottom, box.bottom, accuracy: 1e-9)
        XCTAssertEqual(there.right - there.left, (box.right - box.left) * 1.1, accuracy: 1e-9)
    }

    /// İzleme karesinin pikselindeki dönüşüm kareye oranla aynı noktayı taşır (en ve boy farklı ölçekte).
    func testNormalizedMotionMatchesPixelMotion() {
        let px = ScreenAnchor.Motion(a: 1.02, b: 0.04, c: -0.05, d: 0.97, dx: 6, dy: -4, g: 0.0004, h: -0.0003)
        let norm = AnchorPose.normalized(px, width: width, height: height)
        let x = 130.0, y = 70.0
        let p = px.map(x, y, cx: rect.centerX, cy: rect.centerY)
        let q = norm.map(x / Double(width), y / Double(height), cx: rect.centerX / Double(width),
                         cy: rect.centerY / Double(height))
        XCTAssertEqual(q.x * Double(width), p.x, accuracy: 1e-9)
        XCTAssertEqual(q.y * Double(height), p.y, accuracy: 1e-9)
    }

    func testSessionFollowsPhoneAndReportsChanges() {
        let session = PhoneAnchorSession(clock: { 0 })
        var changes: [PhoneAnchorSession.Change] = []
        var lines: [String] = []
        session.onChange = { changes.append($0) }
        session.onLog = { lines.append($0) }
        XCTAssertNil(session.pose(at: 0))

        let first = session.place(gray: frame(.identity), region: region, at: 0)
        XCTAssertEqual(first.generation, 1)
        XCTAssertEqual(first.motion, .identity)
        XCTAssertTrue(session.isActive)
        XCTAssertTrue(lines.contains { $0.hasPrefix("çapa kuruldu (kuşak 1") })

        // Telefon 2,5 piksel sağa, 1,5 piksel yukarı kaydı: çapa izler, çeviri onunla gider.
        session.feed(gray: frame(ScreenAnchor.Motion(dx: 2.5, dy: -1.5), k: 1), at: 33)
        let moved = session.pose(at: 33)!
        XCTAssertEqual(moved.generation, 1)
        XCTAssertEqual(moved.motion.dx * Double(width), 2.5, accuracy: 0.2)
        XCTAssertEqual(moved.motion.dy * Double(height), -1.5, accuracy: 0.2)
        XCTAssertEqual(changes.count, 2)

        // Aynı kuşakta okuma: çapa yeniden kurulmaz, o karenin yeri döner.
        let movedRegion = moved.fromReference(region)
        let again = session.place(gray: frame(ScreenAnchor.Motion(dx: 2.5, dy: -1.5), k: 1), region: movedRegion, at: 33)
        XCTAssertEqual(again, moved)

        // Telefon indirildi (ekran başka sahne): çapa kaybolur, kuşak bildirilir.
        let blank = ScreenAnchor.Gray(width: width, height: height, pixels: [UInt8](repeating: 40, count: width * height))
        session.feed(gray: blank, at: 66)
        XCTAssertFalse(session.isActive)
        XCTAssertNil(session.pose)
        guard case .lost(let generation, _) = changes.last else { return XCTFail("kayıp bildirilmedi") }
        XCTAssertEqual(generation, 1)
        XCTAssertTrue(lines.contains { $0.hasPrefix("çapa kayboldu (kuşak 1") })

        // Sonraki okuma yeni kuşak kurar.
        XCTAssertEqual(session.place(gray: frame(.identity, k: 3), region: region, at: 99).generation, 2)
        session.reset()
        XCTAssertFalse(session.isActive)
    }

    /// Okumadaki telefon çapanın yerinden uzaksa (izleyici yanlış yere yapıştı ya da telefon başka yerde açıldı) çapa o
    /// okumayla yeniden kurulur.
    func testFarReadingRebasesAnchor() {
        let session = PhoneAnchorSession(clock: { 0 })
        _ = session.place(gray: frame(.identity), region: region, at: 0)
        var far = region
        far.left -= 0.3
        far.right -= 0.3
        let rebased = session.place(gray: frame(.identity), region: far, at: 10)
        XCTAssertEqual(rebased.generation, 2)
        XCTAssertEqual(rebased.reference, far)
    }

    /// Uyum uzun süre düşük kalınca (yayının sıkıştırması, ışık; şablon hiç güncellenmez) sonraki okuma çapayı o kareyle
    /// tazeler: yeni kuşak kurulur, kayıp bildirilmez (TV balonları gizlemez).
    func testWeakFitRefreshesAnchorWithoutLosingIt() {
        let session = PhoneAnchorSession(clock: { 0 })
        var changes: [PhoneAnchorSession.Change] = []
        var lines: [String] = []
        session.onChange = { changes.append($0) }
        session.onLog = { lines.append($0) }
        _ = session.place(gray: frame(.identity), region: region, at: 0)
        for k in 1...PhoneAnchorSession.refreshFrames {
            var pixels = frame(.identity, k: k).pixels
            // Telefonun ekranının sol üçte biri başka görünüyor: izleme sürer ama uyumu düşük.
            for y in Int(rect.y)..<Int(rect.y + rect.height) {
                for x in Int(rect.x)..<Int(rect.x + rect.width * 0.3) { pixels[y * width + x] = 128 }
            }
            session.feed(gray: ScreenAnchor.Gray(width: width, height: height, pixels: pixels), at: k * 33)
        }
        XCTAssertTrue(session.isActive, lines.joined(separator: "\n"))
        let refreshed = session.place(gray: frame(.identity, k: 99), region: region, at: 600)
        XCTAssertEqual(refreshed.generation, 2)
        XCTAssertFalse(changes.contains { if case .lost = $0 { return true } else { return false } })
        XCTAssertTrue(lines.contains { $0.hasPrefix("çapa tazelendi (kuşak 1") }, lines.joined(separator: "\n"))
        // Tazelenen çapa iyi uyumla izler; sonraki okuma aynı kuşakta kalır.
        session.feed(gray: frame(.identity, k: 100), at: 633)
        XCTAssertEqual(session.place(gray: frame(.identity, k: 100), region: region, at: 633).generation, 2)
    }

    /// Okuma okuma balonun eğik yeri bir iki piksel oynarsa eskisi kalır (TV'de balon büyüyüp küçülmez); belirgin
    /// değişimde yeni şekil geçer.
    func testBubbleQuadStaysWhileReadingJitters() {
        var before = ScreenTranslation.Item(source: "Good luck", translation: "Bol şans.", box: TextBox(left: 0.5, top: 0.4,
                                                                                                        right: 0.55, bottom: 0.43),
                                            lineHeight: 0.02)
        before.quad = [0, 0, 1, 0.3, 1, 1.1, 0, 0.8]
        var jitter = before
        jitter.quad = [0.02, 0.01, 0.98, 0.32, 1.03, 1.08, 0.01, 0.79]
        XCTAssertEqual(PhoneRegionSession.stableBlocks([jitter], previous: [before]).first?.quad, before.quad)
        var reshaped = before
        reshaped.quad = [0, 0, 1, -0.2, 1, 0.6, 0, 1.0]
        XCTAssertEqual(PhoneRegionSession.stableBlocks([reshaped], previous: [before]).first?.quad, reshaped.quad)
    }

    /// Kuruldu/kayboldu satırları dakikada sınırlı; özet 10 sn'de bir.
    func testLogIsBounded() {
        var now = 0
        let session = PhoneAnchorSession(clock: { now })
        var lines: [String] = []
        session.onLog = { lines.append($0) }
        for k in 0..<40 {
            _ = session.place(gray: frame(.identity), region: region, at: k)
            session.reset()
        }
        XCTAssertEqual(lines.count, PhoneAnchorSession.eventLinesPerMinute)
        lines = []
        _ = session.place(gray: frame(.identity), region: region, at: 0)
        for k in 1...4 {
            now = k * 4000
            session.feed(gray: frame(ScreenAnchor.Motion(dx: Double(k) * 0.5), k: k), at: now)
        }
        XCTAssertTrue(lines.contains { $0.hasPrefix("çapa: kuşak") && $0.contains("uyum ort") && $0.contains("kare başı ort") },
                      lines.joined(separator: "\n"))
    }

    func testAnchorEventJson() {
        let pose = AnchorPose(generation: 4, reference: region, motion: ScreenAnchor.Motion(dx: 0.0123456789))
        let moved = SubtitleServer.json(.moved(pose))
        XCTAssertEqual(moved["gen"] as? Int, 4)
        let m = moved["m"] as! [Decimal]
        XCTAssertEqual(m.count, 8)
        XCTAssertEqual(m[4], Decimal(string: "0.012346"))
        let lost = SubtitleServer.json(.lost(generation: 4, reason: "x"))
        XCTAssertEqual(lost["lost"] as? Bool, true)
        XCTAssertEqual(lost["gen"] as? Int, 4)
    }

    /// Eğik telefonda balonun yeri perspektifli bir dörtgendir (`PhoneRegionSession.quad`): düz ekrandaki yazı kutusunun
    /// köşeleri telefonun duruşuyla kareye, çapanın tersiyle başvuruya taşınır ve başvurudaki kutuya oranlanır; TV'ye
    /// yalnız telefon bloğunda ve sonlu değerlerle gider.
    func testBubbleQuadFollowsPhoneTilt() throws {
        let handset = ScreenPhoneCard.Handset(pose: .init(topX: 0.62, topY: 0.18, bottomX: 0.70, bottomY: 0.86), aspect: 16.0 / 9)
        let placement = AnchorPose(generation: 2, reference: CropRegion(top: 0.15, bottom: 0.9, left: 0.5, right: 0.85),
                                   motion: ScreenAnchor.Motion(a: 1.02, b: 0.03, c: -0.02, d: 0.99, dx: 0.01, dy: -0.005,
                                                               g: 0.03, h: -0.02))
        let spot = TextBox(left: 0.12, top: 0.30, right: 0.82, bottom: 0.38)
        let box = placement.toReference(handset.frameBox(spot))
        let quad = try XCTUnwrap(PhoneRegionSession.quad(spot, handset: handset, placement: placement, box: box))
        XCTAssertEqual(quad.count, 8)
        let corners = [(spot.left, spot.top), (spot.right, spot.top), (spot.right, spot.bottom), (spot.left, spot.bottom)]
        for (index, corner) in corners.enumerated() {
            let frame = handset.point(corner.0, corner.1)
            let reference = try XCTUnwrap(placement.unmap(frame.x, frame.y))
            XCTAssertEqual(box.left + quad[index * 2] * (box.right - box.left), reference.x, accuracy: 1e-9)
            XCTAssertEqual(box.top + quad[index * 2 + 1] * (box.bottom - box.top), reference.y, accuracy: 1e-9)
            XCTAssertTrue((-0.01...1.01).contains(quad[index * 2]) && (-0.01...1.01).contains(quad[index * 2 + 1]), "\(quad)")
        }
        // Eğik: üst kenar yatay değil, kutu dikdörtgen değil.
        XCTAssertGreaterThan(abs(quad[1] - quad[3]), 0.05)
        var item = ScreenTranslation.Item(source: "Hey", translation: "Selam", box: box, lineHeight: 0.02)
        item.quad = quad
        XCTAssertEqual((SubtitleServer.json(item, phone: true)["quad"] as? [Decimal])?.count, 8)
        XCTAssertNil(SubtitleServer.json(item)["quad"])
        item.quad = [0, 0, 1, 0, 1, .nan, 0, 1]
        XCTAssertNil(SubtitleServer.json(item, phone: true)["quad"])
        XCTAssertNil(PhoneRegionSession.quad(spot, handset: handset, placement: placement,
                                             box: TextBox(left: 0.5, top: 0.5, right: 0.5, bottom: 0.6)))
    }

    /// Balonun kendisi ve zemin rengi düz ekrandan (`GamePhoneSurface`): yazının zemin rengi sürdükçe balonun içi; renk
    /// yazının dışındaki iç boşluktan (harfler karışmaz). Yazı rengi zemine göre okunur seçilir.
    func testBubbleBoundsAndColorComeFromTheFlatScreen() {
        let width = 100, height = 100
        var rgba = Data(count: width * height * 4)
        func fill(_ x0: Int, _ y0: Int, _ x1: Int, _ y1: Int, _ color: (UInt8, UInt8, UInt8)) {
            for y in y0..<y1 { for x in x0..<x1 {
                let i = (y * width + x) * 4
                rgba[i] = color.0; rgba[i + 1] = color.1; rgba[i + 2] = color.2; rgba[i + 3] = 255
            } }
        }
        fill(0, 0, width, height, (40, 40, 48))          // sohbetin koyu zemini
        fill(20, 30, 80, 50, (220, 220, 228))            // açık renk balon
        for x in stride(from: 30, to: 70, by: 4) { fill(x, 36, x + 2, 44, (10, 10, 10)) }   // harfler
        let surface = GamePhoneSurface(rgba: rgba, width: width, height: height)
        let text = TextBox(left: 0.30, top: 0.36, right: 0.70, bottom: 0.44)
        let bubble = surface.bubble(around: text, lineHeight: 0.08)
        XCTAssertEqual(bubble.left, 0.20, accuracy: 0.02)
        XCTAssertEqual(bubble.right, 0.80, accuracy: 0.02)
        XCTAssertEqual(bubble.top, 0.30, accuracy: 0.02)
        XCTAssertEqual(bubble.bottom, 0.50, accuracy: 0.02)
        XCTAssertEqual(surface.background(bubble, text: text), "#DCDCE4")
        XCTAssertEqual(PhoneRegionSession.ink(on: "#DCDCE4"), "#000000")
        XCTAssertEqual(PhoneRegionSession.ink(on: "#2060C0"), "#FFFFFF")
        XCTAssertEqual(PhoneRegionSession.ink(on: "bad"), "#FFFFFF")
    }

    /// NaN ya da sonsuz dönüşüm uygulamayı çökertmez (eskiden `Int(...)` çöküyordu; yalnız deneysel "yerinde çizim").
    func testAnchorEventJsonSurvivesNonFiniteValues() {
        let pose = AnchorPose(generation: 5, reference: region,
                              motion: ScreenAnchor.Motion(a: .nan, b: .infinity, c: -.infinity, dx: 1e300, dy: -1e300))
        let m = SubtitleServer.json(.moved(pose))["m"] as! [Decimal]
        XCTAssertEqual(Array(m.prefix(6)), [0, 0, 0, 1, 1_000_000, -1_000_000])
        XCTAssertFalse(SubtitleServer.isFinite(pose.motion))
        XCTAssertTrue(SubtitleServer.isFinite(.identity))
        XCTAssertEqual(SubtitleServer.unitNumber(.nan), 0)
        XCTAssertEqual(SubtitleServer.unitNumber(.infinity), 1)
        XCTAssertEqual(SubtitleServer.unitNumber(-.infinity), 0)
        XCTAssertEqual(SubtitleServer.json(TextBox(left: .nan, top: 0.25, right: .infinity, bottom: 0.5))["left"], 0)
    }

    /// Türkçe ikiz: düz zeminde yazının harfleri silinip yerine çeviri çizilir; yazı kutusunun dışı saydam kalır (oyunun
    /// görüntüsü, simgeler örtülmez), kutunun içi opak.
    func testTwinErasesOnlyTextBoxes() throws {
        let w = 400, h = 300
        var bytes = [UInt8](repeating: 0, count: w * h * 4)
        for y in 0..<h {
            for x in 0..<w {
                let o = (y * w + x) * 4
                // Telefon ekranı (x 150–250, y 50–250) açık gri; dışı koyu mavi. Yazı: koyu dikey çizgiler (y 100–112).
                let phone = x >= 150 && x < 250 && y >= 50 && y < 250
                let ink = phone && y >= 100 && y < 112 && x >= 165 && x < 225 && x % 4 < 2
                let c: (UInt8, UInt8, UInt8) = ink ? (20, 20, 20) : phone ? (220, 220, 220) : (10, 30, 90)
                bytes[o] = c.0; bytes[o + 1] = c.1; bytes[o + 2] = c.2; bytes[o + 3] = 255
            }
        }
        let frame = try XCTUnwrap(TextErase.Image(width: w, height: h, bytes: bytes).cgImage())
        let reference = CropRegion(top: 50.0 / 300, bottom: 250.0 / 300, left: 150.0 / 400, right: 250.0 / 400)
        let pose = AnchorPose(generation: 3, reference: reference)
        var item = ScreenTranslation.Item(source: "Hello there", translation: "Merhaba",
                                          box: TextBox(left: 162.0 / 400, top: 98.0 / 300, right: 228.0 / 400, bottom: 114.0 / 300),
                                          lineHeight: 12.0 / 300)
        item.style = PhoneTextStyle(background: "#DCDCDC", foreground: "#141414")
        let layer = try XCTUnwrap(PhoneTwin.build(frame: frame, pose: pose, items: [item]))
        XCTAssertEqual(layer.generation, 3)
        XCTAssertEqual(layer.image.width, 100)
        XCTAssertEqual(layer.notes.count, 1)
        XCTAssertTrue(layer.notes[0].contains("silindi"), layer.notes[0])
        let out = try XCTUnwrap(TextErase.Image(layer.image))
        func alpha(_ x: Int, _ y: Int) -> UInt8 { out.bytes[(y * out.width + x) * 4 + 3] }
        XCTAssertEqual(alpha(5, 5), 0)       // telefonun boş yeri: saydam
        XCTAssertEqual(alpha(50, 150), 0)
        XCTAssertEqual(alpha(40, 56), 255)   // yazının kutusu: opak
        // Çeviri aynı adla gelirse (ad, sayı) dokunulmaz.
        var same = item
        same.translation = same.source
        XCTAssertNil(PhoneTwin.build(frame: frame, pose: pose, items: [same]))
    }
}
