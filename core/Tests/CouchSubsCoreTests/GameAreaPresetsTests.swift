// SPDX-License-Identifier: AGPL-3.0-only

import XCTest
@testable import CouchSubsCore

/// Oyuna göre hazır ek alanlar (Windows: GameAreaPresetsTests.cs, Android: GameAreaPresetsTest.kt).
final class GameAreaPresetsTests: XCTestCase {
    func testTableKnowsGta6ByAnyName() {
        XCTAssertEqual(GameAreaPresets.areas("Grand Theft Auto VI").map(\.id), ["preset-help", "preset-phone"])
        XCTAssertEqual(GameAreaPresets.areas("GTA 6").map(\.id), ["preset-help", "preset-phone"])
        XCTAssertEqual(GameAreaPresets.areas("GTA 6")[0].region, CropRegion(top: 0.02, bottom: 0.28, left: 0.01, right: 0.36))
        XCTAssertEqual(GameAreaPresets.areas("GTA 6")[1].region, CropRegion(top: 0.45, bottom: 0.98, left: 0.72, right: 0.99))
        XCTAssertTrue(GameAreaPresets.areas("Red Dead Redemption 2").isEmpty)
        XCTAssertTrue(GameAreaPresets.areas(nil).isEmpty)
    }

    func testPresetsAreUsedOnlyWithoutOwnAreas() {
        var settings = UserSettings()
        // Varsayılan kapalı: kullanıcı açmadıkça GTA 6'da da hazır alan okunmaz.
        XCTAssertTrue(settings.watchedExtraAreas(game: "GTA 6").isEmpty)
        settings.gameAreaPresets = true
        XCTAssertEqual(settings.watchedExtraAreas(game: "GTA 6").map(\.id), ["preset-help", "preset-phone"])
        // Oyun değişince kalkar.
        XCTAssertTrue(settings.watchedExtraAreas(game: "Red Dead Redemption 2").isEmpty)
        XCTAssertTrue(settings.watchedExtraAreas(game: nil).isEmpty)
        // Telefon açıkken mesaj alanı okunmaz.
        XCTAssertEqual(settings.watchedExtraAreas(game: "GTA 6", phoneOpen: true).map(\.id), ["preset-help"])
        // Kullanıcının kendi alanı varsa yalnız o.
        settings.addExtraArea(.quest, name: "Görev")
        XCTAssertEqual(settings.watchedExtraAreas(game: "GTA 6").map(\.name), ["Görev"])
        // Kapalı kendi alanı sayılmaz.
        settings.updateExtraArea(id: settings.extraAreas[0].id) { $0.enabled = false }
        XCTAssertEqual(settings.watchedExtraAreas(game: "GTA 6").count, 2)
    }

    func testPresetsRespectSettingFullScreenAndProfile() {
        var settings = UserSettings()
        settings.gameAreaPresets = false
        XCTAssertTrue(settings.watchedExtraAreas(game: "GTA 6").isEmpty)
        settings.gameAreaPresets = true
        settings.areaPreset = .full
        XCTAssertTrue(settings.watchedExtraAreas(game: "GTA 6").isEmpty)
        settings.areaPreset = .bottom
        settings.activeAreaProfile = AreaProfiles.key("GTA 6", source: .stream)
        XCTAssertTrue(settings.watchedExtraAreas(game: "GTA 6").isEmpty)
    }

    func testPresetsAreOffByDefaultAndInOldSettings() throws {
        XCTAssertFalse(UserSettings().gameAreaPresets)
        let old = try JSONDecoder().decode(UserSettings.self, from: Data(#"{"showSpeakerNames": false}"#.utf8))
        XCTAssertFalse(old.gameAreaPresets)
        XCTAssertFalse(old.showSpeakerNames)
    }
    /// Gerçek GTA 6 karelerinde sağ alttaki mesaj kartının yeri (günlükteki "bildirim kartı" satırları: #1717 Windows/Xbox,
    /// CS-6KK497 Mac/PS5). Kart mesaj alanının içinde kalır; kart tek yerde, kendi alanında okunur, mesaj alanı o sırada
    /// okunmaz (#1897).
    @MainActor
    func testMessageCardFromRealFramesIsInsideTheMessagesArea() {
        let presets = GameAreaPresets.areas("GTA 6")
        let messages = presets[1].region
        let cards: [(Double, Double, Double, Double)] = [
            (0.79, 0.80, 0.98, 0.92), (0.78, 0.80, 0.98, 0.97), (0.78, 0.83, 0.98, 0.97),
            (0.78, 0.83, 0.98, 0.95), (0.79, 0.86, 0.98, 0.97), (0.79, 0.80, 0.98, 0.94),
        ]
        for (left, top, right, bottom) in cards {
            XCTAssertTrue(left >= messages.left && right <= messages.right && top >= messages.top && bottom <= messages.bottom,
                          "\(left)-\(right) x \(top)-\(bottom)")
            let notice = ExtraArea(id: ScreenNotices.idPrefix + "1", name: "Notice",
                                   region: CropRegion(top: top, bottom: bottom, left: left, right: right), auto: true)
            XCTAssertEqual(RegionWatcher.yieldingPresets(presets + [notice]).map(\.id), ["preset-help", notice.id])
        }
    }

    /// CS-6KK497: kullanıcının kendi "Telefon" alanı mesaj kartını içeriyorsa kenar bildirimi alanı okunmaz (aynı kart iki
    /// yolda çevrilip aynı yere iki ikiz kutu çiziliyordu); kendi alanın dışındaki bildirim okunur.
    @MainActor
    func testNoticeInsideOwnAreaIsLeftToTheOwnArea() {
        let own = ExtraArea(id: "own-1", name: "Telefon", region: CropRegion(top: 0.40, bottom: 1.0, left: 0.70, right: 1.0))
        let card = ExtraArea(id: ScreenNotices.idPrefix + "2", name: "Notice",
                             region: CropRegion(top: 0.80, bottom: 0.97, left: 0.78, right: 0.98), auto: true)
        let left = ExtraArea(id: ScreenNotices.idPrefix + "3", name: "Notice",
                             region: CropRegion(top: 0.30, bottom: 0.40, left: 0.02, right: 0.25), auto: true)
        let screen = ExtraArea(id: "auto-4", name: ScreenTextDetector.areaName,
                               region: CropRegion(top: 0.85, bottom: 0.95, left: 0.80, right: 0.95), auto: true)
        XCTAssertEqual(RegionWatcher.yieldingPresets([own, card, left, screen]).map(\.id), ["own-1", left.id, "auto-4"])
        XCTAssertEqual(RegionWatcher.yieldingPresets([card, left]).map(\.id), [card.id, left.id])
    }

    /// #1717 (beta.124 günlüğü CS-T5EBG4, Windows/Xbox): sağ alttaki mesaj kartı (bildirim kartı x 0,80-0,98, y 0,86-0,97)
    /// mesaj alanının içinde; mesaj alanı o sırada ona taşan başka bir otomatik alana (haritanın görev kartı) yol verince kenar
    /// bildirimi alanı da hazır alana yol verip kartı kimse okumuyordu. Okunmayan hazır alan kimseyi susturmaz.
    @MainActor
    func testNoticeIsReadWhenTheMessagesAreaYields() {
        let presets = GameAreaPresets.areas("GTA 6")
        let card = ExtraArea(id: "auto-1", name: ScreenTextDetector.areaName,
                             region: CropRegion(top: 0.39, bottom: 0.64, left: 0.47, right: 0.81), auto: true)
        let notice = ExtraArea(id: ScreenNotices.idPrefix + "1", name: "Notice",
                               region: CropRegion(top: 0.86, bottom: 0.97, left: 0.80, right: 0.98), auto: true)
        XCTAssertEqual(RegionWatcher.yieldingPresets(presets + [card, notice]).map(\.id), ["preset-help", "auto-1", notice.id])
        XCTAssertEqual(RegionWatcher.yieldingPresets(presets + [notice]).map(\.id), ["preset-help", notice.id])
    }

    /// #1897 (CS-EDU9E4, Android beta.131, GTA 6): Lucia'nın kartı (x 0,79-0,98, y 0,83-0,97) bulununca kenar bildirimi
    /// alanı mesaj alanına yol veriyordu; mesaj alanı menü sanılan sahnede okunmayınca kart kenar bildirimine geçti, okuma
    /// iki kez baştan başladı ve çeviri kart kalkmadan 2,5 sn önce çizildi. Kart artık her durumda kendi alanında okunur;
    /// mesaj alanı o sırada okunmaz, kartın içinde kalan otomatik alan da okunmaz.
    @MainActor
    func testFoundCardIsReadInItsOwnAreaWhateverTheMessagesAreaDoes() {
        let presets = GameAreaPresets.areas("GTA 6")
        let card = ExtraArea(id: ScreenNotices.idPrefix + "1", name: "Notice",
                             region: CropRegion(top: 0.83, bottom: 0.97, left: 0.79, right: 0.98), auto: true)
        let inCard = ExtraArea(id: "auto-2", name: ScreenTextDetector.areaName,
                               region: CropRegion(top: 0.86, bottom: 0.95, left: 0.80, right: 0.96), auto: true)
        let elsewhere = ExtraArea(id: "auto-3", name: ScreenTextDetector.areaName,
                                  region: CropRegion(top: 0.10, bottom: 0.30, left: 0.40, right: 0.60), auto: true)
        var menu = ExtraArea(id: "auto-4", name: ScreenTextDetector.areaName,
                             region: CropRegion(top: 0.20, bottom: 0.60, left: 0.05, right: 0.40), auto: true)
        menu.menu = true
        XCTAssertEqual(RegionWatcher.yieldingPresets(presets + [card, inCard, elsewhere]).map(\.id), ["preset-help", card.id, "auto-3"])
        XCTAssertEqual(RegionWatcher.yieldingPresets(presets + [card, menu]).map(\.id), [card.id, "auto-4"])
        // Kart yokken mesaj alanı eskisi gibi okunur, içindeki otomatik alan ona yol verir.
        XCTAssertEqual(RegionWatcher.yieldingPresets(presets + [inCard, elsewhere]).map(\.id), ["preset-help", "preset-phone", "auto-3"])
    }

    /// #1717 (CS-T5EBG4): haritanın sağ alttaki tuş çubuğu uzatılan mesaj alanının içinde; mesaj alanı onu okuyunca örtüler
    /// 5,6-6,4 boyda (satır aralığı 4,8) çizilip komşu tuşları kapatıyordu. Harita ekrandayken tuş çubuğu otomatik alanda okunur.
    @MainActor
    func testMapButtonBarStaysInItsAutoAreaWhileTheMapIsOpen() {
        let presets = GameAreaPresets.areas("GTA 6")
        let bar = ExtraArea(id: "auto-2", name: ScreenTextDetector.areaName,
                            region: CropRegion(top: 0.69, bottom: 1.0, left: 0.84, right: 1.0), auto: true)
        XCTAssertEqual(RegionWatcher.yieldingPresets(presets + [bar]).map(\.id), ["preset-help", "preset-phone"])
        XCTAssertEqual(RegionWatcher.yieldingPresets(presets + [bar], map: true).map(\.id), ["preset-help", "auto-2"])
    }
}
