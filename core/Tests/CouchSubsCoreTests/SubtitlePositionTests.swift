// SPDX-License-Identifier: AGPL-3.0-only

import CoreGraphics
import XCTest
@testable import CouchSubsCore

/// "Altyazıyı konumlandır" (Mac penceresi) ve "Bu telefonda" ekranındaki parmakla yer ve yazı boyu.
final class SubtitlePositionTests: XCTestCase {
    private let main = OverlayFrameMemory.Display(id: 1, name: "Yerleşik Retina Ekran", frame: CGRect(x: 0, y: 0, width: 1512, height: 982))
    private let second = OverlayFrameMemory.Display(id: 7, name: "DELL U2723QE", frame: CGRect(x: 1512, y: 0, width: 2560, height: 1440))

    func testRemembersTheScreenAndPlaceOnIt() throws {
        let memory = try XCTUnwrap(OverlayFrameMemory(frame: CGRect(x: 1712.4, y: 100, width: 1400, height: 600), baseHeight: 400, displays: [main, second]))
        XCTAssertEqual(memory.screenID, 7)
        XCTAssertEqual(memory.screenName, "DELL U2723QE")
        XCTAssertEqual(memory.x, 200)
        XCTAssertEqual(memory.heightScale, 1.5)
        XCTAssertEqual(memory.frame(baseHeight: 400, displays: [main, second]), CGRect(x: 1712, y: 100, width: 1400, height: 600))
    }

    /// Ekranlar yer değiştirdi ya da kimlik değişti (yeniden başlatma): aynı ekran adıyla bulunur, ona göre yerleşir.
    func testFollowsTheScreenWhenItMovesOrItsIDChanges() throws {
        let memory = try XCTUnwrap(OverlayFrameMemory(frame: CGRect(x: 1712, y: 100, width: 1400, height: 400), baseHeight: 400, displays: [main, second]))
        let moved = OverlayFrameMemory.Display(id: 9, name: "DELL U2723QE", frame: CGRect(x: -2560, y: 0, width: 2560, height: 1440))
        XCTAssertEqual(memory.frame(baseHeight: 400, displays: [main, moved])?.minX, -2360)
        // Yazı boyu büyüdü: oran korunur.
        XCTAssertEqual(memory.frame(baseHeight: 500, displays: [main, moved])?.height, 500)
    }

    func testMissingScreenOrBrokenSaveIsNotUsed() throws {
        let memory = try XCTUnwrap(OverlayFrameMemory(frame: CGRect(x: 1712, y: 100, width: 1400, height: 400), baseHeight: 400, displays: [main, second]))
        XCTAssertNil(memory.frame(baseHeight: 400, displays: [main]))
        var broken = memory
        broken.x = .nan
        XCTAssertNil(broken.frame(baseHeight: 400, displays: [main, second]))
        broken = memory
        broken.x = 5000
        XCTAssertNil(broken.frame(baseHeight: 400, displays: [main, second]))
        XCTAssertNil(OverlayFrameMemory(frame: CGRect(x: 9000, y: 9000, width: 100, height: 100), baseHeight: 400, displays: [main]))
        let decoded = try JSONDecoder().decode(OverlayFrameMemory.self, from: JSONEncoder().encode(memory))
        XCTAssertEqual(decoded, memory)
    }

    func testHeightScaleIsClamped() {
        XCTAssertEqual(OverlayFrameMemory.heightScale(height: 10, baseHeight: 400), OverlayFrameMemory.smallestHeightScale)
        XCTAssertEqual(OverlayFrameMemory.heightScale(height: 99_999, baseHeight: 400), OverlayFrameMemory.largestHeightScale)
        XCTAssertEqual(OverlayFrameMemory.heightScale(height: .nan, baseHeight: 400), 1)
        XCTAssertEqual(OverlayFrameMemory.clampHeightScale(0), 1)
    }

    /// Telefon: sürükleme ekran yüksekliğine oranla kaydırır, iki parmak yazı boyunu çarpar; ikisi de sınırda kalır.
    func testPhoneDragAndPinchStayInBounds() {
        XCTAssertEqual(PhoneSubtitleLayout.offset(from: 0, moved: -200, height: 1000), -0.2, accuracy: 1e-9)
        XCTAssertEqual(PhoneSubtitleLayout.offset(from: -0.3, moved: -500, height: 1000), -PhoneSubtitleLayout.largestOffset)
        XCTAssertEqual(PhoneSubtitleLayout.offset(from: 0.1, moved: 50, height: 0), 0.1)
        XCTAssertEqual(PhoneSubtitleLayout.clampOffset(.nan), 0)
        XCTAssertEqual(PhoneSubtitleLayout.scale(from: 1, magnification: 1.5), 1.5)
        XCTAssertEqual(PhoneSubtitleLayout.scale(from: 1.5, magnification: 4), PhoneSubtitleLayout.largestScale)
        XCTAssertEqual(PhoneSubtitleLayout.scale(from: 1, magnification: 0.1), PhoneSubtitleLayout.smallestScale)
        XCTAssertEqual(PhoneSubtitleLayout.scale(from: 1.2, magnification: .nan), 1.2)
        XCTAssertEqual(PhoneSubtitleLayout.clampScale(-1), 1)
    }

    /// #1903: büyük yazıda uzun çeviri ekrana sığana dek küçülür; yukarı taşınan altyazı ekrandan çıkmaz. Android:
    /// PhoneSubtitleLayoutTest.
    func testPhoneSubtitleFitsAndStaysOnScreen() {
        XCTAssertEqual(PhoneSubtitleLayout.fitScale(area: 800) { 600 * $0 }, 1)
        let fit = PhoneSubtitleLayout.fitScale(area: 800) { 1400 * $0 * $0 }
        XCTAssertLessThan(fit, 1)
        XCTAssertLessThanOrEqual(1400 * fit * fit, 800)
        XCTAssertEqual(PhoneSubtitleLayout.fitScale(area: 800) { _ in 1e9 }, PhoneSubtitleLayout.smallestFit)
        XCTAssertEqual(PhoneSubtitleLayout.shift(-200, top: 350, bottom: 650, area: 1000), -200)
        XCTAssertEqual(PhoneSubtitleLayout.shift(-500, top: 350, bottom: 650, area: 1000), -350)
        XCTAssertEqual(PhoneSubtitleLayout.shift(400, top: 350, bottom: 650, area: 1000), 350)
        XCTAssertEqual(PhoneSubtitleLayout.shift(-150, top: 0, bottom: 1000, area: 1000), 0)
        XCTAssertEqual(PhoneSubtitleLayout.shift(.nan, top: -30, bottom: 1030, area: 1000), 30)
    }

    /// #1926: iPhone'da sınır kaydırmanın uygulandığı çerçeveden ölçülünce kaydırma iki değer arasında gidip geliyordu
    /// (SwiftUI yerleşimi bitmiyor, uygulama donuyordu). Taşınmamış yer yükseklikten bulunur; sonuç kaydırmaya bağlı değil.
    func testPhoneSubtitleShiftDoesNotFeedOnItself() {
        // Eski yol: ölçülen üst kenar önceki kaydırmayı içeriyor (taşınmamış üst 500, alt 800, alan 1000, parmak -320).
        var applied = 0.0
        var seen: [Double] = []
        for _ in 0..<6 {
            applied = PhoneSubtitleLayout.shift(-320, top: 500 + applied, bottom: 800 + applied, area: 1000)
            seen.append(applied)
        }
        XCTAssertNotEqual(seen[4], seen[5], "eski ölçüm gidip geliyor")
        // Yeni yol: yükseklik ve alt boşluk kaydırmadan bağımsız; tek değer.
        XCTAssertEqual(PhoneSubtitleLayout.restingShift(-320, height: 300, bottomInset: 200, area: 1000), -320)
        XCTAssertEqual(PhoneSubtitleLayout.restingShift(-600, height: 300, bottomInset: 200, area: 1000), -500)
        XCTAssertEqual(PhoneSubtitleLayout.restingShift(300, height: 300, bottomInset: 200, area: 1000), 200)
        XCTAssertEqual(PhoneSubtitleLayout.restingShift(-100, height: 1200, bottomInset: 200, area: 1000), 400)
        XCTAssertEqual(PhoneSubtitleLayout.restingShift(-100, height: .nan, bottomInset: 200, area: 0), -100)
    }

    /// #1970: görüntü gelirken düğmeler ve durum yazısı kendiliğinden gizlenir; bağlantı yokken ve ekran okuyucu açıkken kalır.
    func testPhoneSubtitleControlsHideOnlyWhileLive() {
        XCTAssertTrue(PhoneSubtitleLayout.hidesControls(live: true, assisted: false))
        XCTAssertFalse(PhoneSubtitleLayout.hidesControls(live: false, assisted: false))
        XCTAssertFalse(PhoneSubtitleLayout.hidesControls(live: true, assisted: true))
        XCTAssertEqual(PhoneSubtitleLayout.controlsHideAfter, 4)
    }
}
