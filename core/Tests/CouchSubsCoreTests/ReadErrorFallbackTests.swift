// SPDX-License-Identifier: AGPL-3.0-only
#if canImport(CoreGraphics)
import CoreGraphics
import XCTest
@testable import CouchSubsCore

/// macOS 27.3.1'de isabetli model yüklenemeyince her okumanın verdiği hata (#1999, CS-RFABSC).
private struct E5rtError: Error, CustomStringConvertible {
    var description: String { "e5rtError(\"… call failed\", 13)" }
}

/// Elle ilerletilen saat: 2, 5, 10 dakikalık aralıklar beklenmeden sınanır.
private final class ManualClock: @unchecked Sendable {
    private let lock = NSLock()
    private var ms = 1_000_000
    var now: Int { lock.withLock { ms } }
    func advance(_ by: Int) { lock.withLock { ms += by } }
}

/// Vision'ın yerine: her düzey ayrı ayrı bozulup düzeltilebilir, hangi düzeyde kaç kez okunduğu sayılır.
private final class LevelReader: TextReader, @unchecked Sendable {
    private let lock = NSLock()
    private var accurateWorks: Bool
    private var fastWorks: Bool
    private var accurate = 0, fast = 0
    /// İsabetli okuma sürerken çağrılır (saat ilerletilir: geç kalan okuma).
    var duringAccurate: (@Sendable () -> Void)?

    init(accurateWorks: Bool = true, fastWorks: Bool = true) {
        self.accurateWorks = accurateWorks
        self.fastWorks = fastWorks
    }

    var accurateReads: Int { lock.withLock { accurate } }
    var fastReads: Int { lock.withLock { fast } }
    func set(accurate: Bool? = nil, fast: Bool? = nil) {
        lock.withLock {
            if let accurate { accurateWorks = accurate }
            if let fast { fastWorks = fast }
        }
    }

    func read(_ image: CGImage) throws -> String {
        if let rescuer = ReadQueue.activeRescuer { return try rescuer.recognize(image, language: "en").text }
        let isFast = VisionReader.readsFast
        let works = lock.withLock {
            if isFast { fast += 1 } else { accurate += 1 }
            return isFast ? fastWorks : accurateWorks
        }
        if !isFast { duringAccurate?() }
        guard works else { throw E5rtError() }
        return isFast ? "hızlı" : "isabetli"
    }
}

private final class LevelRescuer: ReadRescuer, @unchecked Sendable {
    private let lock = NSLock()
    private var works = true
    private var counts = (reads: 0, abandons: 0, standDowns: 0)
    let givesPlaces: Bool
    init(givesPlaces: Bool = true) { self.givesPlaces = givesPlaces }
    var reads: Int { lock.withLock { counts.reads } }
    var abandons: Int { lock.withLock { counts.abandons } }
    var standDowns: Int { lock.withLock { counts.standDowns } }
    func set(works: Bool) { lock.withLock { self.works = works } }
    func recognize(_ image: CGImage, language: String) throws -> Reading {
        let ok = lock.withLock { counts.reads += 1; return works }
        guard ok else { throw OcrFailure() }
        return Reading(text: "yedek")
    }
    func abandon() { lock.withLock { counts.abandons += 1 } }
    func standDown() { lock.withLock { counts.standDowns += 1 } }
    var isFullQuality: Bool { false }
    private struct OcrFailure: Error, CustomStringConvertible { var description: String { "closed" } }
}

private final class Events: @unchecked Sendable {
    private let lock = NSLock()
    private var list: [ReadQueue.Event] = []
    func add(_ event: ReadQueue.Event) { lock.withLock { list.append(event) } }
    var all: [ReadQueue.Event] { lock.withLock { list } }
}

private final class NullSender: SubtitleSending {
    func sendSubtitle(_ text: String, durationMs: Int, box: TextBox?, replaces: Bool) {}
    func clear() {}
}

private final class EchoTranslator: TextTranslator {
    func translate(_ text: String) async throws -> String { "Çeviri: " + text }
}

/// #1999 (CS-RFABSC, macOS 27.3.1): isabetli düzey takılmıyor, her okumada hemen hata veriyordu. Hata takılma
/// sayılmadığından hiçbir yedek devreye girmiyor, altyazı oturum sonuna dek kesiliyordu.
final class ReadErrorFallbackTests: XCTestCase {
    private let error = "e5rtError(\"… call failed\", 13)"

    override func setUp() { VisionReader.useFastLevel = false }
    override func tearDown() { VisionReader.useFastLevel = false }

    private func image() -> CGImage {
        CGContext(data: nil, width: 64, height: 64, bitsPerComponent: 8, bytesPerRow: 0,
                  space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!.makeImage()!
    }

    private func read(_ reader: LevelReader, on queue: ReadQueue, priority: ReadPriority = .subtitle) async throws -> String {
        let image = image()
        return try await queue.run(priority: priority) { try reader.read(image) }
    }

    /// Olaylar sonuç teslim edildikten sonra bildirilir; beklenen gelene kadar bakılır.
    private func expect(_ event: ReadQueue.Event, in events: Events, file: StaticString = #filePath, line: UInt = #line) async throws {
        for _ in 0..<500 where !events.all.contains(event) { try await Task.sleep(for: .milliseconds(2)) }
        XCTAssertTrue(events.all.contains(event), "\(event) yok: \(events.all)", file: file, line: line)
    }

    /// Kullanıcının oturumu: ısınma okuması takılıp bırakılır, okuma 120 sn hızlı düzeyde sürer (altyazı gelir), süre
    /// dolunca isabetli düzey her okumada hata verir. Altyazı bir kare bile kesilmemeli; isabetli düzey yalnız 2, 5, 10,
    /// 10… dakikada bir tek okumayla sınanmalı, düzelince ona dönülmeli.
    @MainActor
    func testSubtitlesContinueWhenAccurateLevelFailsAfterHold() async throws {
        let clock = ManualClock()
        let queue = ReadQueue(label: "test.1999", timeoutMs: 100, degradeAfterStalls: 2, clock: { clock.now })
        let events = Events()
        queue.onEvent = { events.add($0) }
        let hang = DispatchSemaphore(value: 0)
        defer { hang.signal() }
        _ = try? await queue.run(priority: .background) { hang.wait() }
        XCTAssertNotNil(queue.abandonStall(olderThanMs: 0))
        XCTAssertTrue(VisionReader.useFastLevel)
        hang.signal()
        try await expect(.abandonedFinished(stillStuck: 0), in: events)

        let reader = LevelReader(accurateWorks: false)
        let pipeline = SubtitlePipeline(reader: reader, translator: EchoTranslator(), server: NullSender(), readQueue: queue)
        var results: [Error?] = []
        pipeline.onReadResult = { results.append($0) }
        func play(_ frames: Int = 20) async {
            for _ in 0..<frames { await pipeline.process(image(), region: CropRegion()) }
        }

        await play()
        XCTAssertEqual(reader.accurateReads, 0, "süre dolmadan isabetli düzey denenmez")
        var probes = 0
        for (waitMs, nextMs) in [(120_000, 300_000), (300_000, 600_000), (600_000, 600_000)] {
            clock.advance(waitMs - 1)
            await play()
            XCTAssertEqual(reader.accurateReads, probes, "\(waitMs) ms dolmadan sınanmaz")
            clock.advance(1)
            await play()
            probes += 1
            XCTAssertEqual(reader.accurateReads, probes, "tek okumayla sınanır")
            XCTAssertTrue(VisionReader.useFastLevel)
            try await expect(.accurateProbeFailed(error: error, ms: 0, nextInMs: nextMs), in: events)
        }
        XCTAssertEqual(results.count, 140)
        XCTAssertTrue(results.allSatisfy { $0 == nil }, "altyazı okuması hiç kesilmemeli")

        reader.set(accurate: true)
        clock.advance(600_000)
        let fast = reader.fastReads
        await play()
        XCTAssertFalse(VisionReader.useFastLevel, "okuyabilen isabetli düzeye dönülür")
        XCTAssertEqual(reader.fastReads, fast)
        XCTAssertTrue(results.allSatisfy { $0 == nil })
        try await expect(.restored(afterMs: 600_000), in: events)
        XCTAssertFalse(queue.isPrimaryFailing)
    }

    /// Isınma takılmadan, ilk okumadan beri isabetli düzey hata veriyor: her kare yine okunur (aynı kare hızlı düzeyde),
    /// üçüncü hatada hızlı düzeye geçilir.
    func testRepeatedAccurateErrorsSwitchToFastLevelWithoutLosingAFrame() async throws {
        let clock = ManualClock()
        let queue = ReadQueue(label: "test.1999.start", clock: { clock.now })
        let events = Events()
        queue.onEvent = { events.add($0) }
        let reader = LevelReader(accurateWorks: false)
        for n in 1...10 {
            let text = try await read(reader, on: queue)
            XCTAssertEqual(text, "hızlı", "\(n). okuma")
            XCTAssertEqual(VisionReader.useFastLevel, n >= 3, "\(n). okuma")
        }
        XCTAssertEqual(reader.accurateReads, 3)
        XCTAssertEqual(reader.fastReads, 10)
        try await expect(.accurateFailing(errors: 3, error: error, retryInMs: 120_000), in: events)
        XCTAssertEqual(events.all.count, 1, "hata veren her okuma günlüğe yazılmaz")
        XCTAssertFalse(queue.isPrimaryFailing)
    }

    /// Tek tük hata (bozuk kare) düzeyi değiştirmez; araya giren başarılı okuma sayacı sıfırlar.
    func testScatteredErrorsKeepAccurateLevel() async throws {
        let queue = ReadQueue(label: "test.1999.scattered")
        let events = Events()
        queue.onEvent = { events.add($0) }
        let reader = LevelReader()
        for _ in 0..<5 {
            for _ in 0..<2 {
                reader.set(accurate: false)
                let retried = try await read(reader, on: queue)
                XCTAssertEqual(retried, "hızlı")
            }
            reader.set(accurate: true)
            let text = try await read(reader, on: queue)
            XCTAssertEqual(text, "isabetli")
        }
        XCTAssertFalse(VisionReader.useFastLevel)
        XCTAssertEqual(events.all, [])
    }

    /// Bozuk kare iki düzeyde de okunamazsa hatası çağırana gider; düzey ve okuyucu değişmez.
    func testBrokenFrameReportsItsErrorOnce() async throws {
        let queue = ReadQueue(label: "test.1999.frame")
        queue.rescuer = LevelRescuer()
        let reader = LevelReader(accurateWorks: false, fastWorks: false)
        do {
            _ = try await read(reader, on: queue)
            XCTFail("hata beklenirdi")
        } catch { XCTAssertTrue(error is E5rtError) }
        reader.set(accurate: true, fast: true)
        let text = try await read(reader, on: queue)
        XCTAssertEqual(text, "isabetli")
        XCTAssertFalse(queue.isPrimaryFailing)
        XCTAssertFalse(VisionReader.useFastLevel)
    }

    /// Arka planın hiç okunamayan kırpığı (ek alan) altyazının düzeyini ve okuyucusunu değiştirmez; yalnız isabetli düzeyde
    /// hata veren arka plan okuması ise isabetli düzeyin bozulduğunu gösterir (menüde altyazı okunmaz, ekran yazısı okunur).
    func testBackgroundErrorsCountOnlyWhenFastLevelReadsTheSameFrame() async throws {
        let queue = ReadQueue(label: "test.1999.background")
        queue.rescuer = LevelRescuer()
        let reader = LevelReader(accurateWorks: false, fastWorks: false)
        for _ in 0..<10 { _ = try? await read(reader, on: queue, priority: .background) }
        XCTAssertFalse(VisionReader.useFastLevel)
        XCTAssertFalse(queue.isPrimaryFailing)
        reader.set(fast: true)
        for _ in 0..<3 {
            let text = try await read(reader, on: queue, priority: .background)
            XCTAssertEqual(text, "hızlı")
        }
        XCTAssertTrue(VisionReader.useFastLevel)
    }

    /// İptal edilen okuma ve sıranın kendi hataları (`ReadQueueError`) okuyucunun hatası sayılmaz, yeniden denenmez.
    func testCancelledReadsAreNotErrors() async throws {
        let queue = ReadQueue(label: "test.1999.cancel")
        queue.rescuer = LevelRescuer()
        let calls = Events()
        for error in [CancellationError() as Error, ReadQueueError.stuck] {
            for _ in 0..<5 {
                _ = try? await queue.run { () throws -> Int in
                    calls.add(.recovered(ms: 0))
                    throw error
                }
            }
        }
        XCTAssertEqual(calls.all.count, 10)
        XCTAssertFalse(VisionReader.useFastLevel)
        XCTAssertFalse(queue.isPrimaryFailing)
    }

    /// Sınanan isabetli okuma okudu ama süresini aştı (model hâlâ yükleniyor): hızlı düzeyde kalınır, sınama uzar.
    func testLateProbeKeepsFastLevel() async throws {
        let clock = ManualClock()
        let queue = ReadQueue(label: "test.1999.late", clock: { clock.now })
        let events = Events()
        queue.onEvent = { events.add($0) }
        let reader = LevelReader(accurateWorks: false)
        for _ in 0..<3 { _ = try await read(reader, on: queue) }
        reader.set(accurate: true)
        reader.duringAccurate = { clock.advance(ReadQueue.defaultTimeoutMs) }
        clock.advance(120_000)
        let late = try await read(reader, on: queue)
        XCTAssertEqual(late, "isabetli")
        XCTAssertTrue(VisionReader.useFastLevel)
        try await expect(.accurateProbeFailed(error: nil, ms: ReadQueue.defaultTimeoutMs, nextInMs: 300_000), in: events)
        reader.duringAccurate = nil
        clock.advance(300_000)
        let text = try await read(reader, on: queue)
        XCTAssertEqual(text, "isabetli")
        XCTAssertFalse(VisionReader.useFastLevel)
    }

    /// Dönülen isabetli düzey hemen yine bozulursa aralık başa dönmez (5 dk); uzun süre okuyunca başa döner (2 dk).
    func testRetryIntervalResetsOnlyAfterHealthyReads() async throws {
        let clock = ManualClock()
        let queue = ReadQueue(label: "test.1999.interval", clock: { clock.now })
        let reader = LevelReader(accurateWorks: false)
        for _ in 0..<3 { _ = try await read(reader, on: queue) }
        XCTAssertEqual(queue.accurateRetryMs, 120_000)
        for (healthyReads, expected) in [(1, 300_000), (ReadQueue.healthyAccurateReads, 120_000)] {
            reader.set(accurate: true)
            clock.advance(queue.accurateRetryMs)
            for _ in 0..<healthyReads { _ = try await read(reader, on: queue) }
            XCTAssertFalse(VisionReader.useFastLevel)
            reader.set(accurate: false)
            for _ in 0..<3 { _ = try await read(reader, on: queue) }
            XCTAssertTrue(VisionReader.useFastLevel)
            XCTAssertEqual(queue.accurateRetryMs, expected)
        }
    }

    /// Hızlı düzey de hata veriyor: okumalar yedeğe geçer (iPhone'da yalnız kilitlenmede kullanılan yedek de), asıl okuyucu
    /// yarım dakikada bir sınanır; sınamadaki hata altyazıyı bozmaz, düzelince asıl okuyucuya dönülür.
    func testFailingFastLevelMovesReadsToRescueAndReturns() async throws {
        for onlyWhenParked in [false, true] {
            VisionReader.useFastLevel = false
            let clock = ManualClock()
            let queue = ReadQueue(label: "test.1999.rescue", clock: { clock.now })
            let rescuer = LevelRescuer(givesPlaces: !onlyWhenParked)
            queue.rescuer = rescuer
            queue.rescuesOnlyWhenParked = onlyWhenParked
            let events = Events()
            queue.onEvent = { events.add($0) }
            let reader = LevelReader(accurateWorks: false, fastWorks: false)
            for _ in 0..<3 {
                do {
                    _ = try await read(reader, on: queue)
                    XCTFail("hata beklenirdi")
                } catch { XCTAssertTrue(error is E5rtError) }
            }
            XCTAssertTrue(queue.isPrimaryFailing)
            XCTAssertTrue(queue.isRescuing)
            XCTAssertTrue(queue.showsRescueNotice)
            XCTAssertEqual(queue.readsWithoutPlaces, onlyWhenParked, "ayrı süreçteki yardımcı satır yeri verir")
            try await expect(.primaryFailing(errors: 3, error: error, rescued: true), in: events)

            let tried = reader.fastReads
            for _ in 0..<20 {
                let text = try await read(reader, on: queue)
                XCTAssertEqual(text, "yedek")
            }
            XCTAssertEqual(reader.fastReads, tried, "süre dolmadan asıl okuyucu denenmez")

            // Tutmayan sınama: hata çağırana gitmez, bir okumadan sonra yine beklenir.
            clock.advance(ReadQueue.defaultPrimaryRetryMs)
            for _ in 0..<200 where reader.fastReads == tried {
                let text = try await read(reader, on: queue)
                XCTAssertEqual(text, "yedek")
            }
            XCTAssertEqual(reader.fastReads, tried + 1)
            XCTAssertTrue(queue.isPrimaryFailing)

            reader.set(fast: true)
            for _ in 0..<500 where queue.isPrimaryFailing {
                clock.advance(ReadQueue.defaultPrimaryRetryMs)
                _ = try await read(reader, on: queue)
            }
            XCTAssertFalse(queue.isPrimaryFailing)
            XCTAssertFalse(queue.isRescuing)
            try await expect(.recoveredFromErrors(reads: 3), in: events)
            XCTAssertEqual(rescuer.standDowns, 1)
            XCTAssertEqual(rescuer.abandons, 0)
            let text = try await read(reader, on: queue)
            XCTAssertEqual(text, "hızlı")
        }
    }

    /// Yedek yok: okumalar asıl okuyucuda denenmeyi sürdürür, düzelen ilk okumada altyazı geri gelir.
    func testFailingReaderWithoutRescueRecoversOnFirstGoodRead() async throws {
        let queue = ReadQueue(label: "test.1999.norescue")
        let events = Events()
        queue.onEvent = { events.add($0) }
        let reader = LevelReader(accurateWorks: false, fastWorks: false)
        for _ in 0..<10 { _ = try? await read(reader, on: queue) }
        XCTAssertTrue(queue.isPrimaryFailing)
        XCTAssertFalse(queue.isRescuing)
        reader.set(fast: true)
        let text = try await read(reader, on: queue)
        XCTAssertEqual(text, "hızlı")
        try await expect(.recoveredFromErrors(reads: 1), in: events)
        XCTAssertEqual(events.all.count, 2, "yalnız okuyucu değişince yazılır: \(events.all)")
    }

    /// Yedek de hata veriyor: art arda üç hatada bırakılır (zincirde sıradakine geçilir); sınır dolunca okuma asıl
    /// okuyucuda denenir, asıl okuyucu düzelince altyazı geri gelir.
    func testFailingRescueIsAbandonedAndPrimaryIsTriedAgain() async throws {
        let clock = ManualClock()
        let queue = ReadQueue(label: "test.1999.both", clock: { clock.now })
        let rescuer = LevelRescuer()
        rescuer.set(works: false)
        queue.rescuer = rescuer
        let events = Events()
        queue.onEvent = { events.add($0) }
        let reader = LevelReader(accurateWorks: false, fastWorks: false)
        for _ in 0..<500 where queue.isPrimaryFailing == false || queue.isRescuing { _ = try? await read(reader, on: queue) }
        XCTAssertEqual(rescuer.reads, 9)
        XCTAssertEqual(rescuer.abandons, 3)
        for failures in 1...3 { try await expect(.rescueFailing(errors: 3, error: "closed", failures: failures), in: events) }
        reader.set(fast: true)
        let text = try await read(reader, on: queue)
        XCTAssertEqual(text, "hızlı")
        try await expect(.recoveredFromErrors(reads: 1), in: events)
    }

    /// Mac ve iPhone aynı günlük satırlarını yazar.
    func testLogLines() {
        let lines = [
            ReadQueue.Event.accurateFailing(errors: 3, error: error, retryInMs: 120_000),
            .accurateProbeFailed(error: error, ms: 12, nextInMs: 300_000),
            .accurateProbeFailed(error: nil, ms: 10_400, nextInMs: 300_000),
            .restored(afterMs: 120_000),
            .primaryFailing(errors: 3, error: error, rescued: true),
            .recoveredFromErrors(reads: 3),
            .rescueFailing(errors: 3, error: "closed", failures: 1),
        ].map(\.errorLogText)
        XCTAssertEqual(lines, [
            "isabetli düzey art arda 3 okumada hata verdi (\(error)); okuma hızlı düzeyde sürüyor, isabetli düzey 120 sn sonra tek okumayla sınanacak",
            "isabetli düzey sınandı, hata verdi (\(error)); okuma hızlı düzeyde sürüyor, sonraki sınama 300 sn sonra",
            "isabetli düzey sınandı, 10400 ms sürdü; okuma hızlı düzeyde sürüyor, sonraki sınama 300 sn sonra",
            "hızlı düzeyin süresi doldu (120 sn), isabetli düzey sınandı ve okudu; okuma yeniden isabetli düzeyde",
            "asıl okuyucu hızlı düzeyde de art arda 3 okumada hata verdi (\(error)); okumalar yedek okuyucuya geçti, asıl okuyucu aralıklarla sınanacak",
            "asıl okuyucu yeniden okuyor (art arda 3 okuma); asıl okuyucuya dönüldü",
            "yedek okuyucu da art arda 3 okumada hata verdi (1. kez: closed); yeniden açılıyor",
        ])
        XCTAssertNil(ReadQueue.Event.recovered(ms: 1).errorLogText)
    }
}
#endif
