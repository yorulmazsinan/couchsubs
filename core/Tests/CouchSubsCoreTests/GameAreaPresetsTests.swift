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
    /// CS-6KK497 Mac/PS5). Kart mesaj alanının içinde kalır; kenar bildirimi alanı hazır alana yol verir, kart tek yerde okunur.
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
            XCTAssertEqual(RegionWatcher.yieldingPresets(presets + [notice]).map(\.id), ["preset-help", "preset-phone"])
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
}
