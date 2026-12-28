// SPDX-License-Identifier: AGPL-3.0-only
import XCTest
@testable import CouchSubsCore

/// Çevrimiçi motorun yedeği gerekip dil paketi olmadığı görülünce "İndir" kartı çıkar ve paket inene dek kalır (GitHub #1977).
/// Android: FreeModelStateTest.
final class FallbackDownloadTests: XCTestCase {
    /// Yedeğe hiç düşmeyen kullanıcıya uyarı çıkmaz.
    func testUnusedFallbackIsNotAskedFor() {
        var fallback = FallbackDownload()
        XCTAssertEqual(fallback.status(local: .needsDownload, onlineActive: true), .ready)
        fallback.lineResult(nil, onlineActive: true)
        XCTAssertEqual(fallback.status(local: .needsDownload, onlineActive: true), .ready)
        XCTAssertFalse(fallback.needed)
    }

    /// Satır bu yüzden çevrilemediyse uyarı ana ekrana dönünce, motor yeniden çevirince ve uygulama yeniden açılınca da durur.
    func testNeededFallbackStaysUntilItIsDownloaded() {
        var fallback = FallbackDownload()
        fallback.lineResult(.needsDownload, onlineActive: true)
        XCTAssertTrue(fallback.needed)
        XCTAssertEqual(fallback.status(local: .needsDownload, onlineActive: true), .needsDownload)
        fallback.lineResult(nil, onlineActive: true)
        XCTAssertEqual(fallback.status(local: .needsDownload, onlineActive: true), .needsDownload)

        var reopened = FallbackDownload(needed: fallback.needed)
        XCTAssertEqual(reopened.status(local: .needsDownload, onlineActive: true), .needsDownload)
        XCTAssertEqual(reopened.status(local: .ready, onlineActive: true), .ready)
        XCTAssertFalse(reopened.needed)
        // Paket sonradan silinirse yedek yeniden gerekene dek uyarı çıkmaz.
        XCTAssertEqual(reopened.status(local: .needsDownload, onlineActive: true), .ready)
    }

    /// Paketin bu sistemde olmaması indirilerek düzelmez; motorun kendi hatası ayrı uyarıda söylenir (#1322).
    func testUnsupportedFallbackIsNotADownload() {
        var fallback = FallbackDownload()
        fallback.lineResult(.unsupported, onlineActive: true)
        XCTAssertFalse(fallback.needed)
        fallback.lineResult(.needsDownload, onlineActive: true)
        XCTAssertEqual(fallback.status(local: .unsupported, onlineActive: true), .ready)
        XCTAssertFalse(fallback.needed)
    }

    /// Ücretsiz motorda paketin kendi durumu gösterilir; bu satırlar çevrimiçi motorun yedeği sayılmaz.
    func testFreeEngineShowsTheLocalStatus() {
        var fallback = FallbackDownload()
        fallback.lineResult(.needsDownload, onlineActive: false)
        XCTAssertFalse(fallback.needed)
        for local in [TranslatorStatus.ready, .needsDownload, .unsupported] {
            XCTAssertEqual(fallback.status(local: local, onlineActive: false), local)
        }
    }
}
