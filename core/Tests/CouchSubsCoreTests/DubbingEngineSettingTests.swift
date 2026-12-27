// SPDX-License-Identifier: AGPL-3.0-only

import Foundation
import XCTest
@testable import CouchSubsCore

/// "Ses: Doğal / Hızlı" (Windows DubbingEngine ile aynı): eski kayıtlar doğal sesle açılır, seçim kalıcıdır.
final class DubbingEngineSettingTests: XCTestCase {
    func testOldSettingsUseNaturalVoicesAndFastSurvivesSaving() throws {
        let old = try JSONDecoder().decode(DubbingSettings.self, from: Data(#"{"enabled":true,"output":"tv"}"#.utf8))
        XCTAssertEqual(old.engine, .natural)
        var settings = DubbingSettings()
        settings.engine = .fast
        let saved = try JSONDecoder().decode(DubbingSettings.self, from: JSONEncoder().encode(settings))
        XCTAssertEqual(saved.engine, .fast)
    }

    /// Sistem sesi duygu etiketini okumaz; hangi sesin hangi tonla konuşacağı: SystemVoicesTests.
    func testSystemVoiceTextHasNoEmotionTag() {
        XCTAssertEqual(SystemSpeech.utterance("Geri çekil!", voice: .male2).utterance.speechString, "geri çekil!")
    }
}
