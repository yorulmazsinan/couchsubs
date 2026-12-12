// SPDX-License-Identifier: AGPL-3.0-only

import XCTest
@testable import CouchSubsCore

/// Bellek koruması (#1488, #1490, #1492, #1494). Android MemoryGuardTest.kt aynı durumları koşar.
final class MemoryGuardTests: XCTestCase {
    func testThresholdIsSixtyPercentOfTheLimit() {
        // iPhone 1.0.14 günlüğü: 1271 MB, boş 826 MB (sınır 2097 MB) → %60,6.
        XCTAssertTrue(MemoryGuard.overLimit(footprintMB: 1271, availableMB: 826))
        // 1.0.13'ün olağan oturumu: 600 MB, boş 1497 MB.
        XCTAssertFalse(MemoryGuard.overLimit(footprintMB: 600, availableMB: 1497))
        XCTAssertTrue(MemoryGuard.overLimit(footprintMB: 600, availableMB: 400))
        XCTAssertFalse(MemoryGuard.overLimit(footprintMB: 599, availableMB: 401))
        // Sınır bilinmiyor (Mac) ya da ölçüm yok: koruma yok.
        XCTAssertFalse(MemoryGuard.overLimit(footprintMB: 4000, availableMB: nil))
        XCTAssertFalse(MemoryGuard.overLimit(footprintMB: 0, availableMB: 0))
        XCTAssertEqual(MemoryGuard.line(memoryMB: 1250), "bellek koruması: 1250 MB, önbellek boşaltıldı")
    }

    func testNormalMemoryChangesNothing() {
        var guardian = MemoryGuard()
        var measured = 0
        for i in 0..<20 {
            let result = guardian.frame(now: i * 100) { measured += 1; return (600, 1497) }
            XCTAssertTrue(result.takes)
            XCTAssertNil(result.flush)
            XCTAssertEqual(guardian.phoneFactor(now: i * 100), 1)
        }
        // Saniyede bir ölçülür.
        XCTAssertEqual(measured, 2)
    }

    func testOverLimitFlushesOnceSparsesAndSkipsEveryOtherFrame() {
        var guardian = MemoryGuard()
        let first = guardian.frame(now: 1000) { (1300, 800) }
        XCTAssertEqual(first.flush, 1300)
        XCTAssertTrue(first.takes)
        XCTAssertEqual(guardian.phoneFactor(now: 1000), MemoryGuard.phoneSlowdown)
        let taken = (1..<10).map { guardian.frame(now: 1000 + $0 * 50) { (1300, 800) }.takes }
        XCTAssertEqual(taken, [false, true, false, true, false, true, false, true, false])
        // Bir saniye sonra yine sınırda: boşaltma ve satır en çok 10 sn'de bir.
        XCTAssertNil(guardian.frame(now: 2000) { (1300, 800) }.flush)
        XCTAssertEqual(guardian.frame(now: 11_000) { (1300, 800) }.flush, 1300)
        // Bellek düşünce 5 sn sonra olağana döner.
        _ = guardian.frame(now: 12_000) { (500, 1600) }
        XCTAssertEqual(guardian.phoneFactor(now: 15_999), MemoryGuard.phoneSlowdown)
        XCTAssertEqual(guardian.phoneFactor(now: 16_000), 1)
        XCTAssertTrue(guardian.frame(now: 16_000) { (500, 1600) }.takes)
        XCTAssertTrue(guardian.frame(now: 16_050) { (500, 1600) }.takes)
    }

    func testWarningSparsesAndFlushesAtMostEveryTenSeconds() {
        var guardian = MemoryGuard()
        XCTAssertTrue(guardian.warned(now: 5000))
        // iOS uyarıları art arda gelir (günlükte aynı saniyede 9 uyarı).
        XCTAssertFalse(guardian.warned(now: 5001))
        XCTAssertFalse(guardian.warned(now: 14_999))
        XCTAssertTrue(guardian.warned(now: 15_000))
        XCTAssertEqual(guardian.phoneFactor(now: 19_999), MemoryGuard.phoneSlowdown)
        XCTAssertEqual(guardian.phoneFactor(now: 20_000), 1)
        guardian.reset()
        XCTAssertEqual(guardian.phoneFactor(now: 15_001), 1)
        XCTAssertTrue(guardian.warned(now: 15_001))
    }

    func testTrackerSlowdownStretchesTheSearchInterval() {
        var looks = 0
        let tracker = GamePhoneTracker(locate: { (_: CGImage) -> GamePhoneGeometry.Pose? in looks += 1; return nil })
        let image = CGContext(data: nil, width: 4, height: 4, bitsPerComponent: 8, bytesPerRow: 0,
                              space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!.makeImage()!
        for t in stride(from: 0, to: 3300, by: 110) { _ = tracker.sample(image, now: t) }
        XCTAssertEqual(looks, 10)
        looks = 0
        tracker.slowdown = MemoryGuard.phoneSlowdown
        for t in stride(from: 3300, to: 6600, by: 110) { _ = tracker.sample(image, now: t) }
        XCTAssertEqual(looks, 3)
    }

    /// Bildirim kartı araması yalnız örnek ağının noktalarını çizer (#1488…#1494: kartın sağ kısmı her okumada karenin kendi
    /// çözünürlüğünde çiziliyor, bellek birikiyordu); ağ noktalarındaki parlaklık karenin kendi noktalarıyla aynıdır.
    func testNoticeGridSamplesTheFramesOwnPoints() throws {
        try checkNoticeGrid(width: 1920, height: 1080)
    }

    /// Xbox karesi (2560×1440) ve 720p ağın tam katı değildir (5,33; 2,67): kart araması yine yalnız ağ boyunda çizer
    /// (iPhone 1.0.15, #1568: Xbox'ta kartın sağ kısmı tam çözünürlükte çiziliyor, bellek 3-5 dakikada sınıra çıkıyordu),
    /// ağ noktasındaki parlaklık karenin o noktasının ya da bitişik noktasının parlaklığıdır (en yakın nokta çizimi).
    func testNoticeGridOnXboxFramesSamplesTheFramesOwnPoints() throws {
        try checkNoticeGrid(width: 2560, height: 1440, exact: false)
        try checkNoticeGrid(width: 1280, height: 720, exact: false)
    }

    private func checkNoticeGrid(width: Int, height: Int, exact: Bool = true) throws {
        var bytes = [UInt8](repeating: 0, count: width * height * 4)
        for y in 0..<height { for x in 0..<width {
            let i = (y * width + x) * 4
            bytes[i] = UInt8((x * 7 + y * 3) & 0xFF); bytes[i + 1] = UInt8((x * 13) & 0xFF); bytes[i + 2] = UInt8((y * 11) & 0xFF)
            bytes[i + 3] = 255
        } }
        let frame = try XCTUnwrap(CGContext(data: &bytes, width: width, height: height, bitsPerComponent: 8, bytesPerRow: width * 4,
                                            space: CGColorSpace(name: CGColorSpace.sRGB)!,
                                            bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)?.makeImage())
        let luma = try XCTUnwrap(NoticeCard.grid(frame))
        let first = Int(Double(NoticeCard.gridWidth) * (NoticeCard.cardLeft - 0.05))
        for gy in stride(from: 0, to: NoticeCard.gridHeight, by: 7) {
            for gx in stride(from: first, to: NoticeCard.gridWidth, by: 5) {
                let x = Int((Double(gx) + 0.5) * Double(width) / Double(NoticeCard.gridWidth))
                let y = Int((Double(gy) + 0.5) * Double(height) / Double(NoticeCard.gridHeight))
                func own(_ x: Int, _ y: Int) -> Int {
                    let i = (min(height - 1, max(0, y)) * width + min(width - 1, max(0, x))) * 4
                    return (299 * Int(bytes[i]) + 587 * Int(bytes[i + 1]) + 114 * Int(bytes[i + 2])) / 1000
                }
                if exact {
                    XCTAssertEqual(luma(x, y), own(x, y), "\(width)x\(height) ağ \(gx),\(gy)")
                } else {
                    let near = (-1...1).flatMap { dy in (-1...1).map { dx in own(x + dx, y + dy) } }
                    XCTAssertTrue(near.contains(luma(x, y)), "\(width)x\(height) ağ \(gx),\(gy): \(luma(x, y)) yakın noktalarda yok \(near)")
                }
            }
        }
    }

    /// CS-ESXRNP: iPhone 13 (sınır ~2,1 GB) 1,7 GB'ı geçince okuma hattı yeniden kurulur, 5 sn sonra önce/sonra yazılır,
    /// 10 dk dolmadan yeniden kurulmaz. Android MemoryGuardTest aynı durumları koşar.
    func testRebuildAboveEightyPercentThenSettlesAndWaitsTenMinutes() {
        var guardian = MemoryGuard()
        // %60'ı geçti ama %80'i geçmedi: yalnız önbellek boşaltma (15:02 dökümü: 1402 MB, boş 695 MB).
        XCTAssertNil(guardian.rebuild(now: 1000) { (1402, 695) })
        XCTAssertFalse(MemoryGuard.overRebuildLimit(footprintMB: 1402, availableMB: 695))
        XCTAssertTrue(MemoryGuard.overRebuildLimit(footprintMB: 1680, availableMB: 417))
        XCTAssertFalse(MemoryGuard.overRebuildLimit(footprintMB: 4000, availableMB: nil))
        // Saniyede bir bakılır.
        XCTAssertNil(guardian.rebuild(now: 1500) { (1700, 400) })
        XCTAssertEqual(guardian.rebuild(now: 2000) { (1700, 400) }, .now(beforeMB: 1700))
        XCTAssertNil(guardian.rebuild(now: 3000) { (1700, 400) })
        XCTAssertEqual(guardian.rebuild(now: 7000) { (1650, 450) }, .settled(beforeMB: 1700, afterMB: 1650))
        XCTAssertNil(guardian.rebuild(now: 8000) { (1700, 400) })
        XCTAssertNil(guardian.rebuild(now: 2000 + MemoryGuard.rebuildMs - 1000) { (1700, 400) })
        XCTAssertEqual(guardian.rebuild(now: 2000 + MemoryGuard.rebuildMs) { (1720, 380) }, .now(beforeMB: 1720))
        XCTAssertEqual(MemoryGuard.rebuildLine(beforeMB: 1720, afterMB: 1690),
                       "bellek koruması: hat yeniden kuruldu (önce 1720 MB, sonra 1690 MB)")
        guardian.reset()
        XCTAssertEqual(guardian.rebuild(now: 2000 + MemoryGuard.rebuildMs + 10) { (1720, 380) }, .now(beforeMB: 1720))
    }
}
