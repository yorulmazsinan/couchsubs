// SPDX-License-Identifier: AGPL-3.0-only
import XCTest
@testable import CouchSubsCore

final class ScreenAwakeTests: XCTestCase {
    /// Çeviri sürerken TV'ye kurulum bitince ekran zamanlayıcısı açılıyor, telefon kilitlenip çeviri duruyordu.
    func testInstallEndingDoesNotReleaseTheScreenWhileTranslating() {
        var awake = ScreenAwake()
        XCTAssertFalse(awake.isOn)
        awake.translation(true)
        awake.installStarted()
        awake.installEnded()
        XCTAssertTrue(awake.isOn)
        awake.translation(false)
        XCTAssertFalse(awake.isOn)
    }

    func testStoppingTranslationDoesNotReleaseTheScreenDuringAnInstall() {
        var awake = ScreenAwake()
        awake.translation(true)
        awake.installStarted()
        awake.translation(false)
        XCTAssertTrue(awake.isOn)
        awake.installEnded()
        XCTAssertFalse(awake.isOn)
        awake.installEnded()
        awake.installStarted()
        XCTAssertTrue(awake.isOn)
    }
}
