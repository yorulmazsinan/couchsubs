// SPDX-License-Identifier: AGPL-3.0-only

import XCTest
@testable import CouchSubsCore

final class ResumeReconnectTests: XCTestCase {
    /// #1920 CS-K9DAPN: Bildirim Merkezi açılıp kapanınca uygulama 1-2 sn arka planda kaldı; sağlam PS5 oturumu
    /// kapatılıp açılınca PS5 "already in use" dedi. Kısa geçişte canlı oturum yeniden kurulmaz.
    func testShortBackgroundKeepsLiveSession() {
        XCTAssertFalse(ResumeReconnect.needed(backgroundSeconds: 1, live: true))
        XCTAssertFalse(ResumeReconnect.needed(backgroundSeconds: 2, live: true))
        XCTAssertFalse(ResumeReconnect.needed(backgroundSeconds: 9.9, live: true))
    }

    func testLongBackgroundReconnects() {
        XCTAssertTrue(ResumeReconnect.needed(backgroundSeconds: 10, live: true))
        XCTAssertTrue(ResumeReconnect.needed(backgroundSeconds: 129, live: true))
    }

    func testDroppedSessionAlwaysReconnects() {
        XCTAssertTrue(ResumeReconnect.needed(backgroundSeconds: 1, live: false))
        XCTAssertTrue(ResumeReconnect.needed(backgroundSeconds: nil, live: false))
    }

    func testUnknownDurationReconnects() {
        XCTAssertTrue(ResumeReconnect.needed(backgroundSeconds: nil, live: true))
    }
}
