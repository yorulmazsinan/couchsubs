// SPDX-License-Identifier: AGPL-3.0-only

import CoreGraphics
import CoreText
import Foundation
import XCTest
@testable import CouchSubsCore

/// iPhone uzun oturum bellek ölçümü (CS-U6WG2E: PS5 1080p, GTA 6, telefon çevirisi açık, ücretsiz motor; bellek dakikada
/// ~5-8 MB artıp 2 GB'ta kapanıyordu). Uygulamanın kare işi (`PhoneModel.handle`) çekirdekteki parçalarla kurulur: telefon
/// izleyici, `SubtitleServer.observe`, ek alanlar (`RegionWatcher`, GTA 6 hazır alanları + bildirim kartları) ve altyazı
/// hattı. Uzun ölçüm yalnız `COUCHSUBS_MEMORY_PROBE` ile koşar.
final class SessionMemoryProbeTests: XCTestCase {
    final class Echo: TextTranslator, @unchecked Sendable {
        func translate(_ text: String) async throws -> String { "çeviri: " + text }
    }

    /// Okumaya her turda farklı bir satır eklenebilir (oyunda yazı hep yenidir; metne bağlı birikim görünsün).
    final class VaryingReader: TextReader, @unchecked Sendable {
        let vision = VisionReader()
        var vary = false
        private var count = 0
        private let lock = NSLock()
        func read(_ image: CGImage) throws -> String { try readLines(image, deep: false).text }
        func readLines(_ image: CGImage, deep: Bool) throws -> Reading {
            let read = (try? vision.readLines(image, deep: deep)) ?? .empty
            guard vary else { return read }
            lock.lock(); count += 1; let n = count; lock.unlock()
            // Oyundaki gibi: yazı da yeri de her turda başka (metin ya da konum anahtarlı birikim görünsün).
            var rng = SplitMix(seed: UInt64(n))
            let words = ["Lucia", "Jason", "money", "the", "car", "go", "now", "where", "bank", "phone", "call", "store", "drive", "mission"]
            var extra: [TextLine] = []
            for k in 0..<Int(rng.next() % 3 + 1) {
                let text = (0..<Int(rng.next() % 6 + 2)).map { _ in words[Int(rng.next() % UInt64(words.count))] }.joined(separator: " ") + " \(n)-\(k)."
                let left = Double(rng.next() % 60) / 100, top = Double(rng.next() % 90) / 100
                extra.append(TextLine(text, box: TextBox(left: left, top: top, right: left + 0.3, bottom: top + 0.04)))
            }
            return Reading(lines: read.lines + extra)
        }
    }

    struct SplitMix { var state: UInt64; init(seed: UInt64) { state = seed &* 0x9E3779B97F4A7C15 }
        mutating func next() -> UInt64 { state &+= 0x9E3779B97F4A7C15; var z = state; z = (z ^ (z >> 30)) &* 0xBF58476D1CE4E5B9; z = (z ^ (z >> 27)) &* 0x94D049BB133111EB; return z ^ (z >> 31) } }

    /// Karenin üstüne her turda başka yerde başka yazı (gerçek oyundaki gibi görüntü de yazı da hep yeni).
    static func painted(_ image: CGImage, round: Int) -> CGImage? {
        guard let context = CGContext(data: nil, width: image.width, height: image.height, bitsPerComponent: 8, bytesPerRow: 0,
                                      space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.noneSkipFirst.rawValue) else { return nil }
        context.draw(image, in: CGRect(x: 0, y: 0, width: image.width, height: image.height))
        var rng = SplitMix(seed: UInt64(round / 3 + 1))
        let words = ["Lucia", "Jason", "money", "the", "car", "go", "now", "where", "bank", "phone", "call", "store", "drive", "mission", "Leonida", "Vice", "City"]
        for k in 0..<Int(rng.next() % 3 + 1) {
            let text = (0..<Int(rng.next() % 5 + 2)).map { _ in words[Int(rng.next() % UInt64(words.count))] }.joined(separator: " ") + " \(round / 3)\(k)"
            let x = CGFloat(rng.next() % UInt64(image.width / 2)), y = CGFloat(rng.next() % UInt64(image.height - 60))
            context.setFillColor(CGColor(gray: 0, alpha: 0.7))
            context.fill(CGRect(x: x - 10, y: y - 10, width: CGFloat(text.count) * 22 + 20, height: 56))
            let font = CTFontCreateWithName("Helvetica-Bold" as CFString, 36, nil)
            let attributed = NSAttributedString(string: text, attributes: [.init(kCTFontAttributeName as String): font,
                                                                         .init(kCTForegroundColorAttributeName as String): CGColor(gray: 1, alpha: 1)])
            context.textPosition = CGPoint(x: x, y: y)
            CTLineDraw(CTLineCreateWithAttributedString(attributed), context)
        }
        return context.makeImage()
    }

    static func gtaFrames() throws -> [CGImage] {
        let names = try FileManager.default.contentsOfDirectory(atPath: PhoneMemoryProbeTests.frames.path)
            .filter { $0.hasPrefix("gta6-") && $0.hasSuffix(".jpg") }.sorted()
            .map { String($0.dropLast(4)) }
        return try names.map(PhoneMemoryProbeTests.source)
    }

    struct Parts: OptionSet {
        let rawValue: Int
        static let tracker = Parts(rawValue: 1)
        static let observe = Parts(rawValue: 2)
        static let regions = Parts(rawValue: 4)
        static let pipeline = Parts(rawValue: 8)
        static let detector = Parts(rawValue: 16)
        static let all: Parts = [.tracker, .observe, .regions, .pipeline, .detector]
    }

    @MainActor
    static func measureSession(rounds: Int, every: Int = 200, parts: Parts = .all, vary: Bool, apple: Bool = false) async throws -> [Int] {
        let images = try gtaFrames()
        guard let decoder = PhoneMemoryProbeTests.Decoder() else { throw XCTSkip("CVPixelBufferPool kurulamadı") }
        let buffers = images.compactMap { decoder.buffer(from: $0) }
        var now = 1_000_000
        let server = SubtitleServer(port: 0)
        let reader = VaryingReader()
        reader.vary = vary
        // `apple`: ücretsiz motor (Apple çevirisi, önbelleksiz), iPhone'daki gibi.
        let translator: TextTranslator = apple ? Translator(source: "en", target: "tr") : Echo()
        let pipeline = SubtitlePipeline(reader: reader, translator: translator, server: server, clock: { now })
        pipeline.holdReadings = false
        pipeline.findsPhone = true
        pipeline.lightInkGame = true
        pipeline.findsNoticeCards = true
        var noticeAreas: [ExtraArea] = []
        pipeline.onNoticesChanged = { noticeAreas = $0 }
        var missionRegion: CropRegion?
        pipeline.onMissionChanged = { missionRegion = $0 }
        let watchReader = VaryingReader()
        watchReader.vary = vary
        let watcher = RegionWatcher(reader: watchReader, translator: translator, server: server, clock: { now })
        let detector = ScreenTextDetector()
        watcher.onAutoRejected = { detector.reject($0, readAt: $1) }
        watcher.onAutoHud = { detector.markHud($0) }
        let tracker = GamePhoneTracker()
        let region = ProcessInfo.processInfo.environment["COUCHSUBS_MEMORY_FULL"] != nil
            ? CropRegion(top: 0, bottom: 1, left: 0, right: 1) : CropRegion(top: 0.62, bottom: 0.97, left: 0.14, right: 0.86)
        var samples = [SessionHealth.footprintMB()]
        let paint = ProcessInfo.processInfo.environment["COUCHSUBS_MEMORY_PAINT"] != nil
        let census = ProcessInfo.processInfo.environment["COUCHSUBS_MEMORY_CENSUS"] != nil
        var lastCensus: [String: Int]?
        for i in 0..<rounds {
            var frame = autoreleasepool { XboxMemoryProbeTests.XboxDecoder.image(buffers[i % buffers.count]) }
            if paint, let base = frame { frame = autoreleasepool { Self.painted(base, round: i) } }
            guard let frame else { continue }
            if parts.contains(.observe) { server.observe(frame) }
            var pose: GamePhoneGeometry.Pose?
            if parts.contains(.tracker) { pose = autoreleasepool { tracker.sample(frame, now: now).pose } }
            if parts.contains(.regions) {
                var areas = GameAreaPresets.areas("GTA 6").filter { !(pose != nil && $0.id == GameAreaPresets.phoneId) }
                if let missionRegion { areas.append(ExtraArea(id: MissionLine.areaId, name: "Mission", region: missionRegion, auto: true)) }
                areas += ScreenNotices.areasToRead(noticeAreas, phonePresent: pose != nil, phone: pose?.bounds)
                if parts.contains(.detector) {
                    if detector.due(now) { autoreleasepool { _ = detector.sample(frame, now: now, excluded: [region], blocked: pose.map { [ScreenTextDetector.paddedPhone($0.bounds)] } ?? []) } }
                    areas += ScreenTextDetector.outsidePhone(detector.areas, phone: pose?.bounds)
                }
                watcher.offer(frame, areas: areas, phone: pose, capturedAt: now)
                // Uygulamada tur arka planda biter; ölçümde sıradaki kareden önce beklenir.
                while watcher.isBusy { try? await Task.sleep(nanoseconds: 1_000_000) }
            }
            if parts.contains(.pipeline) { await pipeline.process(frame, region: region, capturedAt: now) }
            now += 200
            if (i + 1) % every == 0 {
                samples.append(SessionHealth.footprintMB())
                print("BELLEK oturum \(i + 1): \(samples.last!) MB")
                if census {
                    let now = ObjectCensus.take([("server", server), ("pipeline", pipeline), ("watcher", watcher), ("tracker", tracker), ("detector", detector)])
                    if let previous = lastCensus { ObjectCensus.printGrowth(from: previous, to: now, round: i + 1) }
                    lastCensus = now
                }
            }
        }
        print("BELLEK oturum parçalar \(parts.rawValue) \(vary ? "değişen yazı" : "aynı yazı") (MB, her \(every) turda): \(samples)")
        return samples
    }

    /// Yalnız Vision: her turda yeni yazılı kare (benzersiz sözcükler), malloc kullanımı izlenir.
    func testVisionOnlyProbe() throws {
        guard ProcessInfo.processInfo.environment["COUCHSUBS_VISION_PROBE"] != nil else { throw XCTSkip("Vision ölçümü kapalı") }
        let rounds = Int(ProcessInfo.processInfo.environment["COUCHSUBS_MEMORY_ROUNDS"] ?? "") ?? 2000
        let images = try Self.gtaFrames()
        let full = ProcessInfo.processInfo.environment["COUCHSUBS_MEMORY_FULL"] != nil
        var samples: [String] = []
        for i in 0..<rounds {
            autoreleasepool {
                guard var frame = Self.painted(images[i % images.count], round: i * 3) else { return }
                if !full, let crop = frame.cropping(to: CGRect(x: 0, y: frame.height * 6 / 10, width: frame.width, height: frame.height * 4 / 10)) { frame = crop }
                _ = try? VisionReader.recognize(frame, language: "en-US", fast: false)
            }
            if (i + 1) % 250 == 0 {
                let dump = MemoryBreakdown.measure()
                samples.append("\(i + 1): ayak \(dump.footprintMB) malloc \(dump.mallocMB ?? -1)")
                print("VISION " + samples.last!)
            }
        }
    }

    @MainActor
    func testSessionProbe() async throws {
        guard ProcessInfo.processInfo.environment["COUCHSUBS_MEMORY_PROBE"] != nil else { throw XCTSkip("uzun bellek ölçümü kapalı") }
        let rounds = Int(ProcessInfo.processInfo.environment["COUCHSUBS_MEMORY_ROUNDS"] ?? "") ?? 2000
        let parts = Int(ProcessInfo.processInfo.environment["COUCHSUBS_MEMORY_PARTS"] ?? "").map(Parts.init(rawValue:)) ?? .all
        let vary = ProcessInfo.processInfo.environment["COUCHSUBS_MEMORY_VARY"] != nil
        let apple = ProcessInfo.processInfo.environment["COUCHSUBS_MEMORY_APPLE"] != nil
        let every = Int(ProcessInfo.processInfo.environment["COUCHSUBS_MEMORY_EVERY"] ?? "") ?? 200
        _ = try await Self.measureSession(rounds: rounds, every: every, parts: parts, vary: vary, apple: apple)
    }
}
